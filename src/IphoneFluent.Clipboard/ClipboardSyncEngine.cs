using System.Collections.ObjectModel;
using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;

namespace IphoneFluent.Clipboard;

public enum ClipboardContentKind
{
    Text,
    Image,
    File
}

public sealed record ClipboardHistoryEntry(
    Guid Id,
    ClipboardOrigin Origin,
    ClipboardContentKind Kind,
    string Title,
    string Subtitle,
    byte[] RawPayload,
    string? LocalFilePath,
    string? Uti,
    DateTimeOffset TimestampUtc);

public enum ClipboardTransferDirection
{
    UploadToIphone,
    DownloadFromIphone
}

public sealed record ClipboardTransferProgress(
    bool IsActive,
    ClipboardTransferDirection Direction,
    string FileName,
    long BytesTransferred,
    long TotalBytes);

/// <summary>
/// Full bi-directional Windows <-> iOS clipboard synchronization engine.
/// Uses dedicated AUTONOTIFY push and RESOLVE/SET RPC XPC streams to guarantee zero contention,
/// plus SHA-256 LoopGuard echo suppression.
/// </summary>
public sealed class ClipboardSyncEngine : IAsyncDisposable
{
    public const long ProgressOverlayThresholdBytes = 1024 * 1024;
    private const int InlineThresholdBytes = 256 * 1024;
    private const int MaxHistoryItems = 50;
    private static readonly TimeSpan KeepaliveInterval = TimeSpan.FromSeconds(25);

    private readonly WindowsClipboardBridge _pcBridge;
    private readonly ClipboardInboxWriter _inbox;
    private readonly LoopGuard _loopGuard = new(TimeSpan.FromSeconds(5));
    private readonly SemaphoreSlim _rpcLock = new(1, 1);
    private readonly SemaphoreSlim _localSyncLock = new(1, 1);
    private readonly SemaphoreSlim _clientSwapLock = new(1, 1);
    private readonly SemaphoreSlim _snapshotLock = new(1, 1);
    private readonly object _ctsLock = new();
    private readonly object _stateLock = new();

    private IphoneSession? _session;
    private PasteboardServiceClient? _pushClient;
    private PasteboardServiceClient? _rpcClient;
    private CancellationTokenSource? _sessionCts;
    private CancellationTokenSource? _localUploadCts;
    private Task? _iphoneListenTask;
    private Task? _keepaliveTask;
    private long? _lastSeenChangeCount;
    private long? _lastSelfSetChangeCount;
    private string? _lastPushedLocalHash;
    private string? _lastSyncedFromIphoneHash;
    private long _localChangeGeneration;

    public ClipboardSyncEngine(WindowsClipboardBridge pcBridge, ClipboardInboxWriter? inbox = null)
    {
        _pcBridge = pcBridge;
        _inbox = inbox ?? new ClipboardInboxWriter();
        _pcBridge.LocalClipboardChanged += OnLocalClipboardChanged;
    }

    public ObservableCollection<ClipboardHistoryEntry> History { get; } = new();
    public event Action<ClipboardHistoryEntry>? ItemSynced;
    public event Action<string>? SyncWarning;
    public event Action<ClipboardTransferProgress>? TransferProgressChanged;

    internal long? LastSeenChangeCount { get { lock (_stateLock) return _lastSeenChangeCount; } }
    internal string? LastSyncedFromIphoneHash { get { lock (_stateLock) return _lastSyncedFromIphoneHash; } }

    private void ResetSyncState()
    {
        lock (_stateLock)
        {
            _lastSeenChangeCount = null;
            _lastSelfSetChangeCount = null;
            _lastPushedLocalHash = null;
            _lastSyncedFromIphoneHash = null;
        }
    }

    private void SetSyncedFromIphoneHash(string hash)
    {
        lock (_stateLock)
        {
            _lastSyncedFromIphoneHash = hash;
        }
    }

    public async Task AttachAsync(IphoneSession session, CancellationToken ct = default)
    {
        await DetachAsync().ConfigureAwait(false);
        _inbox.PruneOlderThan(TimeSpan.FromHours(12));

        _session = session;
        ResetSyncState();

        CancellationToken sessionToken;
        lock (_ctsLock)
        {
            _sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            sessionToken = _sessionCts.Token;
        }

        try
        {
            var (pushClient, rpcClient) = await CreateClientPairAsync(session, sessionToken).ConfigureAwait(false);
            _pushClient = pushClient;
            _rpcClient = rpcClient;

            await _pcBridge.StartWatchingAsync().ConfigureAwait(false);
        }
        catch
        {
            if (_pushClient is not null) { try { await _pushClient.DisposeAsync().ConfigureAwait(false); } catch { } _pushClient = null; }
            if (_rpcClient is not null) { try { await _rpcClient.DisposeAsync().ConfigureAwait(false); } catch { } _rpcClient = null; }
            lock (_ctsLock)
            {
                try { _sessionCts?.Cancel(); } catch { }
                try { _sessionCts?.Dispose(); } catch { }
                _sessionCts = null;
            }
            _session = null;
            throw;
        }

        _iphoneListenTask = Task.Run(() => ListenIphonePushLoopAsync(sessionToken));
        _keepaliveTask = Task.Run(() => KeepaliveLoopAsync(sessionToken));

        // Sync any pasteboard content already copied on iPhone right before session attached.
        _ = Task.Run(() => SyncMissedIphoneClipboardAsync(sessionToken), sessionToken);
    }

    private static async Task<(PasteboardServiceClient Push, PasteboardServiceClient Rpc)> CreateClientPairAsync(
        IphoneSession session,
        CancellationToken ct)
    {
        var pushStream = await session.OpenServiceStreamAsync(PasteboardServiceClient.RsdServiceName, ct).ConfigureAwait(false);
        PasteboardServiceClient? pushClient = null;
        PasteboardServiceClient? rpcClient = null;
        try
        {
            pushClient = await PasteboardServiceClient.CreateAsync(pushStream, ct).ConfigureAwait(false);
            var rpcStream = await session.OpenServiceStreamAsync(PasteboardServiceClient.RsdServiceName, ct).ConfigureAwait(false);
            rpcClient = await PasteboardServiceClient.CreateAsync(rpcStream, ct).ConfigureAwait(false);
            await pushClient.SetAutoNotifyAsync(true, PasteboardDataPolicy.Threshold(InlineThresholdBytes), ct: ct)
                .ConfigureAwait(false);
            var result = (pushClient, rpcClient);
            pushClient = null;
            rpcClient = null;
            return result;
        }
        finally
        {
            if (pushClient is not null) await pushClient.DisposeAsync().ConfigureAwait(false);
            if (rpcClient is not null) await rpcClient.DisposeAsync().ConfigureAwait(false);
        }
    }

    public async Task DetachAsync(bool allowUiDispatch = true)
    {
        if (allowUiDispatch)
        {
            try
            {
                await _pcBridge.StopWatchingAsync().WaitAsync(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
            }
            catch
            {
                _pcBridge.StopWatchingImmediateNoDispatch();
            }
        }
        else
        {
            _pcBridge.StopWatchingImmediateNoDispatch();
        }

        _session = null;
        CancellationTokenSource? ctsToDispose;
        CancellationTokenSource? uploadCtsToDispose;
        lock (_ctsLock)
        {
            ctsToDispose = _sessionCts;
            _sessionCts = null;
            uploadCtsToDispose = _localUploadCts;
            _localUploadCts = null;
        }
        try { uploadCtsToDispose?.Cancel(); } catch { }
        try { ctsToDispose?.Cancel(); } catch { }
        EmitTransferInactive();

        bool swapLockTaken = false;
        try
        {
            swapLockTaken = await _clientSwapLock.WaitAsync(TimeSpan.FromMilliseconds(1500)).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
        }
        if (swapLockTaken)
        {
            try
            {
                if (_pushClient is not null)
                {
                    try { await _pushClient.DisposeAsync().ConfigureAwait(false); } catch { }
                    _pushClient = null;
                }
                if (_rpcClient is not null)
                {
                    try { await _rpcClient.DisposeAsync().ConfigureAwait(false); } catch { }
                    _rpcClient = null;
                }
            }
            finally
            {
                try { _clientSwapLock.Release(); } catch (ObjectDisposedException) { }
            }
        }
        else
        {
            // Swap lock held by a hung reconnect: still drop references so AttachAsync never
            // overwrites an undisposed client and the old transport is cleaned up best-effort.
            var stalePush = Interlocked.Exchange(ref _pushClient, null);
            var staleRpc = Interlocked.Exchange(ref _rpcClient, null);
            if (stalePush is not null) { _ = DisposeQuietlyAsync(stalePush); }
            if (staleRpc is not null) { _ = DisposeQuietlyAsync(staleRpc); }
        }
        if (_iphoneListenTask is not null)
        {
            var listenTask = _iphoneListenTask;
            _iphoneListenTask = null;
            await ObserveOrphanedTaskAsync(listenTask, 250).ConfigureAwait(false);
        }
        if (_keepaliveTask is not null)
        {
            var keepaliveTask = _keepaliveTask;
            _keepaliveTask = null;
            await ObserveOrphanedTaskAsync(keepaliveTask, 200).ConfigureAwait(false);
        }
        // uploadCtsToDispose is disposed by its owning Task.Run finally block so active linked tokens never hit ODE.
        try { ctsToDispose?.Dispose(); } catch { }
    }

    private static async Task DisposeQuietlyAsync(PasteboardServiceClient client)
    {
        try { await client.DisposeAsync().ConfigureAwait(false); } catch { }
    }

    // Waits briefly for a cancelled loop to finish; if it is still running, keeps observing it
    // so a late exception is never unobserved and the task is not left dangling.
    private static async Task ObserveOrphanedTaskAsync(Task task, int waitMs)
    {
        try
        {
            await Task.WhenAny(task, Task.Delay(waitMs)).ConfigureAwait(false);
            if (task.IsCompleted)
            {
                await task.ConfigureAwait(false);
            }
        }
        catch
        {
        }
        if (!task.IsCompleted)
        {
            _ = task.ContinueWith(
                static t => _ = t.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    /// <summary>
    /// Detaches any active sync session and clears cached clipboard history and inbox files.
    /// </summary>
    public async Task ResetStateAsync(bool allowUiDispatch = true)
    {
        await DetachAsync(allowUiDispatch).ConfigureAwait(false);
        ResetSyncState();
        _inbox.ClearInbox();
        lock (History)
        {
            History.Clear();
        }
    }

    public async Task PushCurrentPcClipboardToIphoneAsync(CancellationToken ct = default)
    {
        if (_rpcClient is null || _session is null) return;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, GetSessionTokenSnapshot());
        var token = linkedCts.Token;

        await _localSyncLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_rpcClient is null || _session is null) return;
            var payload = await _pcBridge.CaptureCurrentAsync().ConfigureAwait(false);
            if (payload is null || token.IsCancellationRequested) return;

            // Avoid re-uploading multi-MB files on Ctrl+V if:
            // (a) WM_CLIPBOARDUPDATE already synced this exact item from PC and iPhone pasteboard hasn't changed, OR
            // (b) this exact item is already the latest item received from iPhone.
            string? hash = ComputePayloadHash(payload);
            if (hash is not null && ShouldSkipDuplicatePush(hash))
            {
                return;
            }

            await SendPcPayloadToIphoneAsync(payload, forcePush: true, ct: token).ConfigureAwait(false);
        }
        finally
        {
            try { _localSyncLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    internal bool ShouldSkipDuplicatePush(string hash)
    {
        lock (_stateLock)
        {
            bool alreadyPushedFromPc =
                string.Equals(hash, _lastPushedLocalHash, StringComparison.Ordinal) &&
                _lastSelfSetChangeCount.HasValue &&
                (_lastSeenChangeCount is null || _lastSeenChangeCount == _lastSelfSetChangeCount);
            bool alreadyOnIphoneFromPull =
                string.Equals(hash, _lastSyncedFromIphoneHash, StringComparison.Ordinal);
            return alreadyPushedFromPc || alreadyOnIphoneFromPull;
        }
    }

    private static string? ComputePayloadHash(PcClipboardPayload payload) => payload switch
    {
        PcClipboardPayload.Text t => LoopGuard.ComputePayloadHash(Encoding.UTF8.GetBytes(t.Value), "text"),
        PcClipboardPayload.Image img => LoopGuard.ComputePayloadHash(img.PngBytes, "image"),
        PcClipboardPayload.SingleFile f => LoopGuard.ComputePayloadHash(f.Bytes, "file"),
        _ => null
    };

    /// <summary>
    /// Sends one PNG image to both the iPhone pasteboard and the Windows clipboard.
    /// Used by the screenshot button so the shot lands on both devices at once.
    /// The loop guard stops the PC watcher from echoing the same image back.
    /// </summary>
    public async Task PushImagePngToBothAsync(byte[] pngBytes, string? fileName = null)
    {
        if (pngBytes is null || pngBytes.Length == 0) return;
        string hash = LoopGuard.ComputePayloadHash(pngBytes, "image");
        await _pcBridge.SetBitmapAsync(pngBytes).ConfigureAwait(false);
        _loopGuard.RecordSync(hash, ClipboardOrigin.IPhone, DateTimeOffset.UtcNow);

        string label = string.IsNullOrWhiteSpace(fileName) ? "Screenshot" : fileName;
        if (_rpcClient is null || _session is null) return;
        byte[]? jpgTwin = null;
        if (string.IsNullOrWhiteSpace(fileName))
        {
            jpgTwin = await ImageTranscoder.TryTranscodeToJpegAsync(pngBytes).ConfigureAwait(false);
        }

        var sessionCt = GetSessionTokenSnapshot();
        var onProgress = CreateThrottledProgressReporter(ClipboardTransferDirection.UploadToIphone, label, pngBytes.Length);
        int maxAttempts = pngBytes.Length >= ProgressOverlayThresholdBytes ? 2 : 3;
        try
        {
            long? newCc = await ExecuteRpcWithAutoHealAsync(async (rpc, token) =>
            {
                if (!string.IsNullOrWhiteSpace(fileName))
                {
                    return await rpc.SetImageFileAsync(pngBytes, PasteboardUtis.Png, fileName, ct: token, onProgress: onProgress).ConfigureAwait(false);
                }
                var variants = new List<(string Uti, byte[] Bytes)> { (PasteboardUtis.Png, pngBytes) };
                if (jpgTwin is { Length: > 0 })
                {
                    variants.Add((PasteboardUtis.Jpeg, jpgTwin));
                }
                return await rpc.SetImagesAsync(variants, ct: token, onProgress: onProgress).ConfigureAwait(false);
            }, sessionCt, maxAttempts).ConfigureAwait(false);
            RecordSelfSetChangeCount(newCc, hash);
            AddHistory(new ClipboardHistoryEntry(
                Guid.NewGuid(),
                ClipboardOrigin.Pc,
                ClipboardContentKind.Image,
                label,
                FormatSize(pngBytes.Length),
                pngBytes,
                null,
                PasteboardUtis.Png,
                DateTimeOffset.UtcNow));
        }
        finally
        {
            if (onProgress is not null) EmitTransferInactive();
        }
    }

    public async Task ReCopyEntryToBothAsync(ClipboardHistoryEntry entry)
    {
        // Payload was trimmed out of history (large item) and there is no file on disk to re-read.
        if (entry.RawPayload.Length == 0 &&
            (string.IsNullOrEmpty(entry.LocalFilePath) || !File.Exists(entry.LocalFilePath)))
        {
            SyncWarning?.Invoke("This clipboard item was too large to keep in history; copy it again from the source.");
            return;
        }

        var sessionCt = GetSessionTokenSnapshot();
        switch (entry.Kind)
        {
            case ClipboardContentKind.Text:
                string text = Encoding.UTF8.GetString(entry.RawPayload);
                string tHash = LoopGuard.ComputePayloadHash(entry.RawPayload, "text");
                await _pcBridge.SetTextAsync(text).ConfigureAwait(false);
                _loopGuard.RecordSync(tHash, ClipboardOrigin.IPhone, DateTimeOffset.UtcNow);
                if (_rpcClient is not null && _session is not null)
                {
                    RecordSelfSetChangeCount(await ExecuteRpcWithAutoHealAsync(
                        (rpc, token) => rpc.SetTextAsync(text, ct: token),
                        sessionCt).ConfigureAwait(false));
                }
                break;

            case ClipboardContentKind.Image:
                byte[] imageBytes = entry.RawPayload;
                bool hasLocalImageFile = !string.IsNullOrEmpty(entry.LocalFilePath) && File.Exists(entry.LocalFilePath);
                if (imageBytes.Length == 0 && hasLocalImageFile)
                {
                    imageBytes = await File.ReadAllBytesAsync(entry.LocalFilePath!, sessionCt).ConfigureAwait(false);
                }
                if (hasLocalImageFile)
                {
                    await _pcBridge.SetFileAsync(entry.LocalFilePath!, entry.RawPayload is { Length: > 0 } ? entry.RawPayload : null).ConfigureAwait(false);
                }
                else if (imageBytes.Length > 0)
                {
                    await _pcBridge.SetBitmapAsync(imageBytes).ConfigureAwait(false);
                }
                _loopGuard.RecordSync(LoopGuard.ComputePayloadHash(imageBytes, "image"), ClipboardOrigin.IPhone, DateTimeOffset.UtcNow);
                _loopGuard.RecordSync(LoopGuard.ComputePayloadHash(imageBytes, "file"), ClipboardOrigin.IPhone, DateTimeOffset.UtcNow);
                if (imageBytes.Length > 0 && _rpcClient is not null && _session is not null)
                {
                    string imgFileName = !string.IsNullOrWhiteSpace(entry.Title)
                        ? Path.GetFileName(entry.Title)
                        : "clipboard-image.png";
                    var onProgress = CreateThrottledProgressReporter(ClipboardTransferDirection.UploadToIphone, imgFileName, imageBytes.Length);
                    try
                    {
                        RecordSelfSetChangeCount(await ExecuteRpcWithAutoHealAsync(
                            (rpc, token) => rpc.SetImageFileAsync(imageBytes, PasteboardUtis.Png, imgFileName, ct: token, onProgress: onProgress),
                            sessionCt).ConfigureAwait(false));
                    }
                    finally
                    {
                        if (onProgress is not null) EmitTransferInactive();
                    }
                }
                break;

            case ClipboardContentKind.File:
                if (!string.IsNullOrEmpty(entry.LocalFilePath) && File.Exists(entry.LocalFilePath))
                {
                    await _pcBridge.SetFileAsync(entry.LocalFilePath, entry.RawPayload is { Length: > 0 } ? entry.RawPayload : null)
                        .ConfigureAwait(false);
                    if (_rpcClient is not null && _session is not null)
                    {
                        byte[] bytes = await File.ReadAllBytesAsync(entry.LocalFilePath, sessionCt).ConfigureAwait(false);
                        string rawUti = entry.Uti ?? PasteboardUtis.UtiForExtension(Path.GetExtension(entry.LocalFilePath));
                        string uti = rawUti;
                        string fName = Path.GetFileName(entry.LocalFilePath);
                        if (string.Equals(rawUti, PasteboardUtis.PlainData, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(Path.GetExtension(fName), ".zip", StringComparison.OrdinalIgnoreCase) &&
                            bytes.Length > 0)
                        {
                            bytes = ZipSingleFile(fName, bytes);
                            uti = PasteboardUtis.Zip;
                            fName = Path.GetFileNameWithoutExtension(fName) + ".zip";
                        }
                        var onProgress = CreateThrottledProgressReporter(ClipboardTransferDirection.UploadToIphone, fName, bytes.Length);
                        try
                        {
                            RecordSelfSetChangeCount(await ExecuteRpcWithAutoHealAsync(
                                (rpc, token) => PasteboardUtis.IsImageUti(uti)
                                    ? rpc.SetImageFileAsync(bytes, uti, fName, ct: token, onProgress: onProgress)
                                    : rpc.SetFileAsync(bytes, uti, fName, ct: token, onProgress: onProgress),
                                sessionCt).ConfigureAwait(false));
                        }
                        finally
                        {
                            if (onProgress is not null) EmitTransferInactive();
                        }
                    }
                }
                break;
        }
    }

    private CancellationToken GetSessionTokenSnapshot()
    {
        lock (_ctsLock)
        {
            if (_sessionCts is null) return new CancellationToken(true);
            try { return _sessionCts.Token; }
            catch (ObjectDisposedException) { return new CancellationToken(true); }
        }
    }

    private void OnLocalClipboardChanged()
    {
        if (_rpcClient is null || _session is null) return;
        long gen = Interlocked.Increment(ref _localChangeGeneration);

        CancellationTokenSource localCts;
        CancellationToken uploadToken;
        CancellationTokenSource? prevUploadCts;
        lock (_ctsLock)
        {
            if (_sessionCts is null) return;
            prevUploadCts = _localUploadCts;
            try
            {
                localCts = CancellationTokenSource.CreateLinkedTokenSource(_sessionCts.Token);
                _localUploadCts = localCts;
                uploadToken = localCts.Token;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
        }
        try { prevUploadCts?.Cancel(); } catch { }

        _ = Task.Run(async () =>
        {
            bool lockTaken = false;
            try
            {
                if (uploadToken.IsCancellationRequested) return;
                await _localSyncLock.WaitAsync(uploadToken).ConfigureAwait(false);
                lockTaken = true;
                await Task.Delay(55, uploadToken).ConfigureAwait(false);
                // Coalesce burst WinRT/Win32 notifications emitted for the same copy operation.
                if (gen != Volatile.Read(ref _localChangeGeneration))
                {
                    return;
                }
                var captured = await _pcBridge.CaptureCurrentAsync().ConfigureAwait(false);
                if (captured is not null && gen == Volatile.Read(ref _localChangeGeneration) && !uploadToken.IsCancellationRequested)
                {
                    await SendPcPayloadToIphoneAsync(captured, forcePush: false, uploadToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                string detail = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : $"{ex.GetType().Name}: {ex.Message}";
                SyncWarning?.Invoke($"PC->iPhone clipboard sync skipped: {detail}");
            }
            finally
            {
                if (lockTaken)
                {
                    try { _localSyncLock.Release(); } catch (ObjectDisposedException) { }
                }
                lock (_ctsLock)
                {
                    if (ReferenceEquals(_localUploadCts, localCts))
                    {
                        _localUploadCts = null;
                    }
                }
                try { localCts.Dispose(); } catch { }
            }
        });
    }

    private async Task SendPcPayloadToIphoneAsync(
        PcClipboardPayload payload,
        bool forcePush = false,
        CancellationToken ct = default)
    {
        if (_rpcClient is null || _session is null) return;
        var now = DateTimeOffset.UtcNow;

        switch (payload)
        {
            case PcClipboardPayload.Skipped skipped:
                SyncWarning?.Invoke(skipped.Reason);
                break;

            case PcClipboardPayload.Text text:
                byte[] utf8 = Encoding.UTF8.GetBytes(text.Value);
                string textHash = LoopGuard.ComputePayloadHash(utf8, "text");
                if (!forcePush && _loopGuard.ShouldSuppressEcho(textHash, ClipboardOrigin.Pc, now)) return;

                long? textCc = await ExecuteRpcWithAutoHealAsync(
                    (rpc, token) => text.IsWebLink
                        ? rpc.SetWebLinkAsync(text.Value, ct: token)
                        : rpc.SetTextAsync(text.Value, ct: token),
                    ct).ConfigureAwait(false);
                _loopGuard.RecordSync(textHash, ClipboardOrigin.Pc, now);
                RecordSelfSetChangeCount(textCc, textHash);
                AddHistory(new ClipboardHistoryEntry(
                    Guid.NewGuid(), ClipboardOrigin.Pc, ClipboardContentKind.Text,
                    TruncatePreview(text.Value), $"{utf8.Length} B", utf8, null,
                    text.IsWebLink ? PasteboardUtis.Url : PasteboardUtis.Utf8PlainText, now));
                break;

            case PcClipboardPayload.Image img:
                string imgHash = LoopGuard.ComputePayloadHash(img.PngBytes, "image");
                string imgFileHash = LoopGuard.ComputePayloadHash(img.PngBytes, "file");
                if (!forcePush &&
                    (_loopGuard.ShouldSuppressEcho(imgHash, ClipboardOrigin.Pc, now) ||
                     _loopGuard.ShouldSuppressEcho(imgFileHash, ClipboardOrigin.Pc, now)))
                {
                    return;
                }

                string label = string.IsNullOrWhiteSpace(img.SuggestedName)
                    ? $"clipboard-image-{now.ToLocalTime():yyyyMMdd-HHmmss}.png"
                    : img.SuggestedName;
                var imgProgress = CreateThrottledProgressReporter(ClipboardTransferDirection.UploadToIphone, label, img.PngBytes.Length);
                int imgAttempts = img.PngBytes.Length >= ProgressOverlayThresholdBytes ? 2 : 3;
                long? imgCc;
                try
                {
                    imgCc = await ExecuteRpcWithAutoHealAsync(
                        (rpc, token) => rpc.SetImageFileAsync(img.PngBytes, PasteboardUtis.Png, label, fallbackPngTwin: null, ct: token, onProgress: imgProgress),
                        ct,
                        imgAttempts).ConfigureAwait(false);
                }
                finally
                {
                    if (imgProgress is not null) EmitTransferInactive();
                }
                RecordSelfSetChangeCount(imgCc, imgHash);
                _loopGuard.RecordSync(imgHash, ClipboardOrigin.Pc, now);
                _loopGuard.RecordSync(imgFileHash, ClipboardOrigin.Pc, now);
                AddHistory(new ClipboardHistoryEntry(
                    Guid.NewGuid(), ClipboardOrigin.Pc, ClipboardContentKind.Image,
                    label, FormatSize(img.PngBytes.Length), img.PngBytes, null, PasteboardUtis.Png, now));
                break;

            case PcClipboardPayload.SingleFile file:
                // Files iOS has no UTI mapping for are zipped so the device can paste them into
                // Files / apps as a regular archive instead of an unopenable public.data blob.
                byte[] uploadBytes = file.Bytes;
                string uploadUti = file.Uti;
                string uploadName = file.FileName;
                byte[]? uploadPreview = file.PreviewPngBytes;
                if (string.Equals(file.Uti, PasteboardUtis.PlainData, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(Path.GetExtension(file.FileName), ".zip", StringComparison.OrdinalIgnoreCase) &&
                    file.Bytes.Length > 0)
                {
                    uploadBytes = ZipSingleFile(file.FileName, file.Bytes);
                    uploadUti = PasteboardUtis.Zip;
                    uploadName = Path.GetFileNameWithoutExtension(file.FileName) + ".zip";
                }

                string fileHash = LoopGuard.ComputePayloadHash(uploadBytes, "file");
                if (!forcePush && _loopGuard.ShouldSuppressEcho(fileHash, ClipboardOrigin.Pc, now)) return;

                var fileProgress = CreateThrottledProgressReporter(ClipboardTransferDirection.UploadToIphone, uploadName, uploadBytes.Length);
                int fileAttempts = uploadBytes.Length >= ProgressOverlayThresholdBytes ? 2 : 3;
                long? fileCc;
                try
                {
                    fileCc = await ExecuteRpcWithAutoHealAsync((rpc, token) =>
                    {
                        if (PasteboardUtis.IsImageUti(uploadUti))
                        {
                            return rpc.SetImageFileAsync(uploadBytes, uploadUti, uploadName, file.TiffTwin, ct: token, onProgress: fileProgress);
                        }
                        return rpc.SetFileAsync(uploadBytes, uploadUti, uploadName, ct: token, onProgress: fileProgress);
                    }, ct, fileAttempts).ConfigureAwait(false);
                }
                finally
                {
                    if (fileProgress is not null) EmitTransferInactive();
                }
                RecordSelfSetChangeCount(fileCc, fileHash);
                _loopGuard.RecordSync(fileHash, ClipboardOrigin.Pc, now);
                AddHistory(new ClipboardHistoryEntry(
                    Guid.NewGuid(), ClipboardOrigin.Pc, ClipboardContentKind.File,
                    uploadName, FormatSize(uploadBytes.Length), uploadPreview ?? [], file.SourceFilePath, uploadUti, now));
                break;
        }
    }

    /// <summary>Wraps one file in a minimal DEFLATE .zip archive (STORE fallback on compression error).</summary>
    internal static byte[] ZipSingleFile(string entryName, byte[] content)
    {
        using var ms = new MemoryStream(content.Length + 256);
        using (var archive = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry(entryName, System.IO.Compression.CompressionLevel.Optimal);
            using var es = entry.Open();
            es.Write(content, 0, content.Length);
        }
        return ms.ToArray();
    }

    private void RecordSelfSetChangeCount(long? newChangeCount, string? localHash = null)
    {
        lock (_stateLock)
        {
            if (newChangeCount.HasValue)
            {
                _lastSelfSetChangeCount = newChangeCount.Value;
            }
            if (!string.IsNullOrEmpty(localHash))
            {
                _lastPushedLocalHash = localHash;
                _lastSyncedFromIphoneHash = null;
            }
        }
    }

    private async Task<T> ExecuteRpcWithAutoHealAsync<T>(
        Func<PasteboardServiceClient, CancellationToken, Task<T>> operation,
        CancellationToken ct,
        int maxAttempts = 3)
    {
        await _rpcLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var session = _session;
            var rpc = _rpcClient;
            if (rpc is null && session is not null)
            {
                await ReopenClientsLockedAsync(reopenPush: false, reopenRpc: true, ct: ct).ConfigureAwait(false);
                rpc = _rpcClient;
            }
            if (rpc is null)
            {
                throw new IOException("Pasteboard RPC client is not attached.");
            }

            try
            {
                return await operation(rpc, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (maxAttempts >= 2 && session is not null && !ct.IsCancellationRequested &&
                                       (rpc.IsFaulted || IsTransientTransportError(ex)))
            {
                bool refreshImmediately = maxAttempts == 2;
                await ReopenClientsLockedAsync(
                        reopenPush: false,
                        reopenRpc: true,
                        expectedRpc: rpc,
                        forceRsdRefresh: refreshImmediately,
                        ct: ct)
                    .ConfigureAwait(false);
                var fresh = _rpcClient ?? throw new IOException("Pasteboard RPC reconnect failed.", ex);
                try
                {
                    return await operation(fresh, ct).ConfigureAwait(false);
                }
                catch (Exception retryEx) when (maxAttempts >= 3 && !ct.IsCancellationRequested &&
                                                (fresh.IsFaulted || IsTransientTransportError(retryEx)) &&
                                                _session is { } activeSession)
                {
                    await activeSession.RefreshRsdAsync(ct).ConfigureAwait(false);
                    await ReopenClientsLockedAsync(reopenPush: false, reopenRpc: true, expectedRpc: fresh, forceRsdRefresh: true, ct: ct)
                        .ConfigureAwait(false);
                    var refreshed = _rpcClient ?? throw new IOException("Pasteboard RPC reconnect failed after RSD refresh.", retryEx);
                    return await operation(refreshed, ct).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            try { _rpcLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private static bool IsTransientTransportError(Exception ex) =>
        ex is IOException or EndOfStreamException or ObjectDisposedException or TimeoutException or
            System.Net.Sockets.SocketException or KeyNotFoundException;

    private async Task ReopenClientsLockedAsync(
        bool reopenPush,
        bool reopenRpc,
        PasteboardServiceClient? expectedPush = null,
        PasteboardServiceClient? expectedRpc = null,
        bool forceRsdRefresh = false,
        CancellationToken ct = default)
    {
        var session = _session;
        if (session is null || ct.IsCancellationRequested)
        {
            return;
        }

        await _clientSwapLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            session = _session;
            if (session is null || ct.IsCancellationRequested)
            {
                return;
            }

            if (forceRsdRefresh)
            {
                await session.RefreshRsdAsync(ct).ConfigureAwait(false);
            }

            if (reopenPush && (expectedPush is null || ReferenceEquals(_pushClient, expectedPush)))
            {
                var oldPush = _pushClient;
                var stream = await session.OpenServiceStreamAsync(PasteboardServiceClient.RsdServiceName, ct).ConfigureAwait(false);
                var freshPush = await PasteboardServiceClient.CreateAsync(stream, ct).ConfigureAwait(false);
                try
                {
                    await freshPush.SetAutoNotifyAsync(true, PasteboardDataPolicy.Threshold(InlineThresholdBytes), ct: ct)
                        .ConfigureAwait(false);
                }
                catch
                {
                    try { await freshPush.DisposeAsync().ConfigureAwait(false); } catch { }
                    throw;
                }
                if (_session is null || ct.IsCancellationRequested)
                {
                    try { await freshPush.DisposeAsync().ConfigureAwait(false); } catch { }
                    return;
                }
                _pushClient = freshPush;
                if (oldPush is not null)
                {
                    try { await oldPush.DisposeAsync().ConfigureAwait(false); } catch { }
                }
            }

            if (reopenRpc && _session is not null && (expectedRpc is null || ReferenceEquals(_rpcClient, expectedRpc)))
            {
                var oldRpc = _rpcClient;
                var stream = await session.OpenServiceStreamAsync(PasteboardServiceClient.RsdServiceName, ct).ConfigureAwait(false);
                var freshRpc = await PasteboardServiceClient.CreateAsync(stream, ct).ConfigureAwait(false);
                if (_session is null || ct.IsCancellationRequested)
                {
                    try { await freshRpc.DisposeAsync().ConfigureAwait(false); } catch { }
                    return;
                }
                _rpcClient = freshRpc;
                if (oldRpc is not null)
                {
                    try { await oldRpc.DisposeAsync().ConfigureAwait(false); } catch { }
                }
            }
        }
        finally
        {
            try { _clientSwapLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private async Task KeepaliveLoopAsync(CancellationToken ct)
    {
        int beat = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(KeepaliveInterval, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || _session is null) break;
                beat++;

                // 1. Non-blocking XPC PULL every 25s keeps _rpcClient alive & catches any missed change.
                //    If _rpcLock is busy (e.g. an 80 MB upload/resolve is in flight), skip cleanly instead of blocking.
                PasteboardSnapshot? pulledSnapshot = null;
                if (await _rpcLock.WaitAsync(0, ct).ConfigureAwait(false))
                {
                    try
                    {
                        var rpc = _rpcClient;
                        if (rpc is null || rpc.IsFaulted)
                        {
                            await ReopenClientsLockedAsync(reopenPush: false, reopenRpc: true, expectedRpc: rpc, ct: ct)
                                .ConfigureAwait(false);
                        }
                        else
                        {
                            pulledSnapshot = await rpc.PullAsync(
                                    PasteboardDataPolicy.Threshold(InlineThresholdBytes),
                                    ct: ct,
                                    timeout: TimeSpan.FromSeconds(6))
                                .ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        break;
                    }
                    catch
                    {
                        var staleRpc = _rpcClient;
                        try
                        {
                            await ReopenClientsLockedAsync(reopenPush: false, reopenRpc: true, expectedRpc: staleRpc, ct: ct)
                                .ConfigureAwait(false);
                        }
                        catch
                        {
                        }
                    }
                    finally
                    {
                        try { _rpcLock.Release(); } catch (ObjectDisposedException) { }
                    }
                }
                if (pulledSnapshot is not null)
                {
                    try
                    {
                        await ProcessIncomingIphoneSnapshotAsync(pulledSnapshot, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        break;
                    }
                    catch
                    {
                    }
                }

                // 2. XPC-level AUTONOTIFY refresh every 50s keeps _pushClient active without tearing down TCP.
                if (beat % 2 == 0 && _session is not null && !ct.IsCancellationRequested)
                {
                    var push = _pushClient;
                    try
                    {
                        if (push is null || push.IsFaulted)
                        {
                            await ReopenClientsLockedAsync(reopenPush: true, reopenRpc: false, expectedPush: push, ct: ct)
                                .ConfigureAwait(false);
                        }
                        else
                        {
                            await push.SetAutoNotifyAsync(true, PasteboardDataPolicy.Threshold(InlineThresholdBytes), ct: ct)
                                .ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        break;
                    }
                    catch
                    {
                        try
                        {
                            await ReopenClientsLockedAsync(reopenPush: true, reopenRpc: false, expectedPush: push, ct: ct)
                                .ConfigureAwait(false);
                        }
                        catch
                        {
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task SyncMissedIphoneClipboardAsync(CancellationToken ct)
    {
        if (_session is null || ct.IsCancellationRequested) return;
        try
        {
            var snap = await ExecuteRpcWithAutoHealAsync(
                (rpc, token) => rpc.PullAsync(PasteboardDataPolicy.Threshold(InlineThresholdBytes), ct: token),
                ct).ConfigureAwait(false);
            await ProcessIncomingIphoneSnapshotAsync(snap, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch
        {
        }
    }

    internal async Task ProcessIncomingIphoneSnapshotAsync(PasteboardSnapshot snapshot, CancellationToken ct)
    {
        await _snapshotLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_stateLock)
            {
                if (snapshot.ChangeCount.HasValue && _lastSeenChangeCount.HasValue &&
                    snapshot.ChangeCount.Value < _lastSeenChangeCount.Value)
                {
                    // Out-of-order stale pull/push: never let an older snapshot overwrite newer state or dedup hashes.
                    return;
                }
                if (snapshot.ChangeCount.HasValue &&
                    (_lastSeenChangeCount == snapshot.ChangeCount.Value ||
                     _lastSelfSetChangeCount == snapshot.ChangeCount.Value))
                {
                    _lastSeenChangeCount = snapshot.ChangeCount;
                    return;
                }
            }
            bool handled = await HandleIphoneSnapshotAsync(snapshot, ct).ConfigureAwait(false);
            if (handled)
            {
                lock (_stateLock)
                {
                    _lastSeenChangeCount = snapshot.ChangeCount;
                }
            }
        }
        finally
        {
            _snapshotLock.Release();
        }
    }

    private async Task ListenIphonePushLoopAsync(CancellationToken ct)
    {
        int consecutiveDrops = 0;
        bool warnedDrop = false;
        while (!ct.IsCancellationRequested)
        {
            PasteboardServiceClient? currentPush = _pushClient;
            try
            {
                if (currentPush is null)
                {
                    if (_session is null) break;
                    await ReopenClientsLockedAsync(reopenPush: true, reopenRpc: false, ct: ct).ConfigureAwait(false);
                    currentPush = _pushClient;
                    if (currentPush is null)
                    {
                        await Task.Delay(1000, ct).ConfigureAwait(false);
                        continue;
                    }
                }

                var snapshot = await currentPush.ReceivePushAsync(ct).ConfigureAwait(false);
                consecutiveDrops = 0;
                if (warnedDrop)
                {
                    warnedDrop = false;
                    SyncWarning?.Invoke("iPhone clipboard listener reconnected.");
                }

                try
                {
                    await ProcessIncomingIphoneSnapshotAsync(snapshot, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception itemEx)
                {
                    // Item-level failure (e.g. disk/inbox error) must not tear down the push
                    // listener; if the transport itself broke, the next ReceivePush reconnects.
                    SyncWarning?.Invoke($"iPhone clipboard item skipped: {itemEx.Message}");
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (_session is null || ct.IsCancellationRequested)
                {
                    break;
                }

                // If KeepaliveLoopAsync proactively swapped _pushClient before iOS idle RST,
                // seamlessly transition to the already-active fresh listener without error or warning.
                if (currentPush is not null && !ReferenceEquals(_pushClient, currentPush))
                {
                    consecutiveDrops = 0;
                    continue;
                }

                consecutiveDrops++;
                if (consecutiveDrops >= 3 && !warnedDrop)
                {
                    warnedDrop = true;
                    SyncWarning?.Invoke($"iPhone clipboard connection interrupted ({ex.Message}); reconnecting...");
                }
                int delayMs = consecutiveDrops switch
                {
                    1 => 200,
                    2 => 600,
                    3 => 1200,
                    4 => 2500,
                    _ => 5000
                };
                try
                {
                    await Task.Delay(delayMs, ct).ConfigureAwait(false);
                    await ReopenClientsLockedAsync(
                        reopenPush: true,
                        reopenRpc: false,
                        expectedPush: currentPush,
                        forceRsdRefresh: consecutiveDrops >= 2,
                        ct: ct).ConfigureAwait(false);
                    consecutiveDrops = 0;
                    if (warnedDrop)
                    {
                        warnedDrop = false;
                        SyncWarning?.Invoke("iPhone clipboard listener reconnected.");
                    }
                    _ = Task.Run(() => SyncMissedIphoneClipboardAsync(ct), ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // Stay alive with bounded backoff as long as the parent session remains open.
                }
            }
        }
    }

    private async Task<bool> HandleIphoneSnapshotAsync(PasteboardSnapshot snapshot, CancellationToken ct)
    {
        if (snapshot.Items.Count == 0) return true;
        if (_rpcClient is null || _session is null) return false;
        var primary = snapshot.Items[0];
        var now = DateTimeOffset.UtcNow;

        string? fileName = await ResolveFilenameAsync(primary, ct).ConfigureAwait(false);
        string? primaryFileUti = FindPrimaryFileUti(primary, hasExplicitFilename: !string.IsNullOrWhiteSpace(fileName));

        // 1. Named file (e.g. from Files app) or explicit non-image/non-text document/archive/media UTI -> Atomic inbox + CF_HDROP
        if (primaryFileUti is not null && (!string.IsNullOrEmpty(fileName) || !PasteboardUtis.IsImageUti(primaryFileUti)))
        {
            string resolvedUti = primaryFileUti;
            byte[]? fileBytes = await TryResolveNonBookmarkBytesAsync(primary, primaryFileUti, fileName ?? primaryFileUti, ct).ConfigureAwait(false);
            if (fileBytes is null)
            {
                int fallbackAttempts = 0;
                foreach (string altUti in primary.Types)
                {
                    if (fallbackAttempts >= 2) break;
                    if (string.Equals(altUti, primaryFileUti, StringComparison.OrdinalIgnoreCase) ||
                        PasteboardUtis.IsInternalReferenceUti(altUti) ||
                        PasteboardUtis.TextUtis.Contains(altUti, StringComparer.OrdinalIgnoreCase) ||
                        PasteboardUtis.RichTextUtis.Contains(altUti, StringComparer.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    bool isKnownOrGeneric = PasteboardUtis.IsGenericDataUti(altUti) ||
                                            !string.Equals(PasteboardUtis.ExtensionForUti(altUti), ".bin", StringComparison.OrdinalIgnoreCase);
                    if (!isKnownOrGeneric)
                    {
                        continue;
                    }
                    fallbackAttempts++;
                    fileBytes = await TryResolveNonBookmarkBytesAsync(primary, altUti, fileName ?? altUti, ct).ConfigureAwait(false);
                    if (fileBytes is not null)
                    {
                        if (!PasteboardUtis.IsGenericDataUti(altUti))
                        {
                            resolvedUti = altUti;
                        }
                        break;
                    }
                }
            }

            if (fileBytes is { Length: > 0 })
            {
                string fileHash = LoopGuard.ComputePayloadHash(fileBytes, "file");
                if (_loopGuard.ShouldSuppressEcho(fileHash, ClipboardOrigin.IPhone, DateTimeOffset.UtcNow)) return true;

                string finalPath = await _inbox.WriteAtomicAsync(fileBytes, resolvedUti, fileName, ct).ConfigureAwait(false);
                byte[]? previewPng = null;
                if (PasteboardUtis.IsImageUti(resolvedUti) ||
                    PasteboardUtis.IsImageUti(PasteboardUtis.UtiForExtension(Path.GetExtension(finalPath))))
                {
                    previewPng = await ImageTranscoder.TryTranscodeToPngAsync(fileBytes).ConfigureAwait(false);
                }

                SetSyncedFromIphoneHash(fileHash);
                await _pcBridge.SetFileAsync(finalPath, previewPng).ConfigureAwait(false);
                _loopGuard.RecordSync(fileHash, ClipboardOrigin.IPhone, DateTimeOffset.UtcNow);
                if (previewPng is { Length: > 0 })
                {
                    _loopGuard.RecordSync(LoopGuard.ComputePayloadHash(previewPng, "image"), ClipboardOrigin.IPhone, DateTimeOffset.UtcNow);
                }

                AddHistory(new ClipboardHistoryEntry(
                    Guid.NewGuid(), ClipboardOrigin.IPhone, ClipboardContentKind.File,
                    Path.GetFileName(finalPath), FormatSize(fileBytes.Length), previewPng ?? [], finalPath, resolvedUti, DateTimeOffset.UtcNow));
                return true;
            }
        }

        // 2. Inline or promised image (e.g. Photos app) -> Atomic inbox file + Windows CF_HDROP + PNG Bitmap preview
        string? imageUti = FindBestImageUti(primary);
        if (imageUti is not null)
        {
            byte[]? rawImg = await FetchEntryBytesAsync(primary, imageUti, ct, fileName ?? "iPhone image").ConfigureAwait(false);
            if (rawImg is null || rawImg.Length == 0) return false;

            byte[]? pngBytes = string.Equals(imageUti, PasteboardUtis.Png, StringComparison.OrdinalIgnoreCase)
                ? rawImg
                : await ImageTranscoder.TryTranscodeToPngAsync(rawImg).ConfigureAwait(false);

            string rawHash = LoopGuard.ComputePayloadHash(rawImg, "file");
            string? pngHash = pngBytes is { Length: > 0 } ? LoopGuard.ComputePayloadHash(pngBytes, "image") : null;
            if (_loopGuard.ShouldSuppressEcho(rawHash, ClipboardOrigin.IPhone, DateTimeOffset.UtcNow) ||
                (pngHash is not null && _loopGuard.ShouldSuppressEcho(pngHash, ClipboardOrigin.IPhone, DateTimeOffset.UtcNow)))
            {
                return true;
            }

            string defaultExt = PasteboardUtis.ExtensionForUti(imageUti);
            if (string.Equals(defaultExt, ".bin", StringComparison.OrdinalIgnoreCase)) defaultExt = ".png";
            string rawOrFallbackName = !string.IsNullOrWhiteSpace(fileName)
                ? Path.GetFileName(fileName)
                : $"iPhone-image-{now.ToLocalTime():yyyyMMdd-HHmmss}{defaultExt}";

            string finalPath = await _inbox.WriteAtomicAsync(rawImg, imageUti, rawOrFallbackName, ct).ConfigureAwait(false);
            SetSyncedFromIphoneHash(rawHash);

            await _pcBridge.SetFileAsync(finalPath, pngBytes).ConfigureAwait(false);
            _loopGuard.RecordSync(rawHash, ClipboardOrigin.IPhone, DateTimeOffset.UtcNow);
            if (pngHash is not null)
            {
                _loopGuard.RecordSync(pngHash, ClipboardOrigin.IPhone, DateTimeOffset.UtcNow);
            }

            AddHistory(new ClipboardHistoryEntry(
                Guid.NewGuid(),
                ClipboardOrigin.IPhone,
                ClipboardContentKind.Image,
                Path.GetFileName(finalPath),
                FormatSize(rawImg.Length),
                pngBytes ?? [],
                finalPath,
                imageUti,
                DateTimeOffset.UtcNow));
            return true;
        }

        // 3. Text / URL / Rich text -> Windows Text
        string? text = snapshot.TryExtractText() ?? await ResolvePromisedTextAsync(primary, ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(text))
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(text);
            string textHash = LoopGuard.ComputePayloadHash(utf8, "text");
            if (_loopGuard.ShouldSuppressEcho(textHash, ClipboardOrigin.IPhone, DateTimeOffset.UtcNow)) return true;

            SetSyncedFromIphoneHash(textHash);
            await _pcBridge.SetTextAsync(text).ConfigureAwait(false);
            _loopGuard.RecordSync(textHash, ClipboardOrigin.IPhone, DateTimeOffset.UtcNow);

            AddHistory(new ClipboardHistoryEntry(
                Guid.NewGuid(), ClipboardOrigin.IPhone, ClipboardContentKind.Text,
                TruncatePreview(text), $"{utf8.Length} B", utf8, null, PasteboardUtis.Utf8PlainText, DateTimeOffset.UtcNow));
            return true;
        }

        // If a non-image file UTI was declared but could not be resolved yet (e.g. iCloud still staging), allow retry.
        return primaryFileUti is null;
    }

    private static readonly string[] FilenameLookupKeys =
    [
        PasteboardUtis.PromisedSuggestedFileName,
        PasteboardUtis.PromisedFileName,
        PasteboardUtis.Filename,
        PasteboardUtis.FileUrl,
        PasteboardUtis.FinodeFile,
        PasteboardUtis.FinderNoderef,
        "com.apple.finder.node"
    ];

    private async Task<string?> ResolveFilenameAsync(PasteboardItem item, CancellationToken ct)
    {
        if (PasteboardUtis.ExtractItemFilename(item) is { } inlineName)
        {
            return inlineName;
        }

        foreach (string key in FilenameLookupKeys)
        {
            if (!item.Types.Contains(key, StringComparer.OrdinalIgnoreCase)) continue;
            byte[]? bytes;
            try
            {
                bytes = await FetchEntryBytesAsync(item, key, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                continue;
            }
            if (bytes is not { Length: > 0 }) continue;

            if (key is PasteboardUtis.FinodeFile or PasteboardUtis.FinderNoderef or "com.apple.finder.node")
            {
                if (PasteboardUtis.TryExtractFilenameFromBookmarkBytes(bytes) is { } bmName)
                {
                    return bmName;
                }
                continue;
            }

            string s = Encoding.UTF8.GetString(bytes).Trim('\0', ' ', '\r', '\n');
            if (string.Equals(key, PasteboardUtis.FileUrl, StringComparison.OrdinalIgnoreCase))
            {
                if (PasteboardUtis.ExtractLeafFromFileUrl(s) is { } leaf) return leaf;
            }
            else if (!string.IsNullOrWhiteSpace(s))
            {
                return s;
            }
        }

        bool hasNonUrlFileContent = item.Types.Any(t =>
            !PasteboardUtis.IsInternalReferenceUti(t) &&
            !PasteboardUtis.TextUtis.Contains(t, StringComparer.OrdinalIgnoreCase) &&
            !PasteboardUtis.RichTextUtis.Contains(t, StringComparer.OrdinalIgnoreCase) &&
            (!string.Equals(PasteboardUtis.ExtensionForUti(t), ".bin", StringComparison.OrdinalIgnoreCase) ||
             PasteboardUtis.IsGenericDataUti(t)));
        if (hasNonUrlFileContent && item.Types.Contains(PasteboardUtis.UrlName, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                byte[]? bytes = await FetchEntryBytesAsync(item, PasteboardUtis.UrlName, ct).ConfigureAwait(false);
                if (bytes is { Length: > 0 })
                {
                    string s = Encoding.UTF8.GetString(bytes).Trim('\0', ' ', '\r', '\n');
                    if (!string.IsNullOrWhiteSpace(s)) return s;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
            }
        }

        return null;
    }

    private async Task<string?> ResolvePromisedTextAsync(PasteboardItem item, CancellationToken ct)
    {
        foreach (string uti in PasteboardUtis.TextUtis)
        {
            if (item.Types.Contains(uti, StringComparer.Ordinal))
            {
                byte[]? bytes = await FetchEntryBytesAsync(item, uti, ct).ConfigureAwait(false);
                if (bytes is { Length: > 0 } && PasteboardUtis.DecodeTextBytes(uti, bytes) is { } s)
                {
                    return s;
                }
            }
        }
        foreach (string uti in PasteboardUtis.RichTextUtis)
        {
            if (item.Types.Contains(uti, StringComparer.Ordinal))
            {
                byte[]? bytes = await FetchEntryBytesAsync(item, uti, ct).ConfigureAwait(false);
                if (bytes is { Length: > 0 } && PasteboardUtis.TryRichBytesToPlainText(uti, bytes) is { } rich)
                {
                    return rich;
                }
            }
        }
        return null;
    }

    private async Task<byte[]?> TryResolveNonBookmarkBytesAsync(PasteboardItem item, string uti, string displayName, CancellationToken ct)
    {
        try
        {
            byte[]? bytes = await FetchEntryBytesAsync(item, uti, ct, displayName).ConfigureAwait(false);
            if (bytes is { Length: > 0 } && !PasteboardUtis.IsBookmarkPlistBytes(bytes))
            {
                return bytes;
            }
        }
        catch
        {
        }
        return null;
    }

    private async Task<byte[]?> FetchEntryBytesAsync(PasteboardItem item, string uti, CancellationToken ct, string? displayName = null)
    {
        var entry = item.Data.FirstOrDefault(e => string.Equals(e.Uti, uti, StringComparison.Ordinal));
        if (entry?.Payload is PasteboardPayload.Inline inline)
        {
            return inline.Bytes;
        }
        if (_rpcClient is null || _session is null) return null;

        long? expectedSize = (entry?.Payload as PasteboardPayload.Promised)?.Size;
        var onProgress = expectedSize.HasValue
            ? CreateThrottledProgressReporter(ClipboardTransferDirection.DownloadFromIphone, displayName ?? uti, expectedSize.Value)
            : null;
        try
        {
            return await ExecuteRpcWithAutoHealAsync(
                (rpc, token) => rpc.ResolveAsync(item.Index, uti, ct: token, expectedBytes: expectedSize, onProgress: onProgress),
                ct).ConfigureAwait(false);
        }
        finally
        {
            if (onProgress is not null) EmitTransferInactive();
        }
    }

    private Action<long, long>? CreateThrottledProgressReporter(
        ClipboardTransferDirection direction,
        string fileName,
        long totalBytes)
    {
        if (totalBytes < ProgressOverlayThresholdBytes)
        {
            return null;
        }
        long lastEmitTick = 0;
        long lastBytes = -1;
        string cleanName = string.IsNullOrWhiteSpace(fileName) ? "clipboard-item" : Path.GetFileName(fileName);
        return (done, total) =>
        {
            long safeTotal = total > 0 ? total : totalBytes;
            long clampedDone = Math.Clamp(done, 0, safeTotal);
            long nowTick = Environment.TickCount64;
            bool isEdge = clampedDone == 0 || clampedDone >= safeTotal;
            if (!isEdge && (nowTick - Interlocked.Read(ref lastEmitTick)) < 50 && (clampedDone - Interlocked.Read(ref lastBytes)) < 128 * 1024)
            {
                return;
            }
            Interlocked.Exchange(ref lastEmitTick, nowTick);
            Interlocked.Exchange(ref lastBytes, clampedDone);
            TransferProgressChanged?.Invoke(new ClipboardTransferProgress(true, direction, cleanName, clampedDone, safeTotal));
        };
    }

    private void EmitTransferInactive() =>
        TransferProgressChanged?.Invoke(new ClipboardTransferProgress(false, ClipboardTransferDirection.UploadToIphone, string.Empty, 0, 0));

    public static string? FindPrimaryFileUti(PasteboardItem item, bool hasExplicitFilename = false)
    {
        string? explicitName = PasteboardUtis.ExtractItemFilename(item);
        bool hasFileMeta = hasExplicitFilename
            || explicitName is not null
            || item.Types.Contains(PasteboardUtis.FileUrl, StringComparer.OrdinalIgnoreCase)
            || item.Types.Contains(PasteboardUtis.PromisedSuggestedFileName, StringComparer.OrdinalIgnoreCase)
            || item.Types.Contains(PasteboardUtis.Filename, StringComparer.OrdinalIgnoreCase)
            || item.Types.Contains(PasteboardUtis.FinodeFile, StringComparer.OrdinalIgnoreCase)
            || item.Types.Contains(PasteboardUtis.FinderNoderef, StringComparer.OrdinalIgnoreCase)
            || item.Types.Contains("com.apple.finder.node", StringComparer.OrdinalIgnoreCase);

        // 1. Concrete known non-image, non-text file/document/archive/media UTIs (ignore internal Apple refs)
        foreach (string uti in item.Types)
        {
            if (PasteboardUtis.IsInternalReferenceUti(uti)) continue;
            if (PasteboardUtis.IsGenericDataUti(uti)) continue;
            if (PasteboardUtis.TextUtis.Contains(uti, StringComparer.OrdinalIgnoreCase) ||
                PasteboardUtis.RichTextUtis.Contains(uti, StringComparer.OrdinalIgnoreCase)) continue;
            if (PasteboardUtis.IsImageUti(uti)) continue;
            if (!string.Equals(PasteboardUtis.ExtensionForUti(uti), ".bin", StringComparison.OrdinalIgnoreCase))
            {
                return uti;
            }
        }

        // 2. Named image file (e.g. copied from iOS Files app with FINode/filename metadata)
        if (hasFileMeta)
        {
            if (FindBestImageUti(item) is { } imgFileUti)
            {
                return imgFileUti;
            }
        }

        // 3. Generic public.data / public.item / unknown custom file UTI ONLY when backed by file metadata
        // or when no image or text representation exists (so Photos PHAsset IDs never shadow real photos).
        bool hasImage = FindBestImageUti(item) is not null;
        bool hasText = item.Types.Any(t =>
            PasteboardUtis.TextUtis.Contains(t, StringComparer.OrdinalIgnoreCase) ||
            PasteboardUtis.RichTextUtis.Contains(t, StringComparer.OrdinalIgnoreCase));

        foreach (string uti in item.Types)
        {
            if (PasteboardUtis.IsInternalReferenceUti(uti)) continue;
            if (PasteboardUtis.TextUtis.Contains(uti, StringComparer.OrdinalIgnoreCase) ||
                PasteboardUtis.RichTextUtis.Contains(uti, StringComparer.OrdinalIgnoreCase))
            {
                if (!hasFileMeta) continue;
            }
            if (PasteboardUtis.IsImageUti(uti) && !hasFileMeta) continue;
            if (!hasFileMeta && (hasImage || hasText)) continue;
            return uti;
        }

        return null;
    }

    public static string? FindBestImageUti(PasteboardItem item)
    {
        foreach (string uti in PasteboardUtis.ImageUtis)
        {
            if (item.Types.Contains(uti, StringComparer.OrdinalIgnoreCase))
            {
                return uti;
            }
        }
        return null;
    }

    private const int MaxHistoryPayloadBytesPerItem = 256 * 1024;
    private const long MaxHistoryTotalPayloadBytes = 4L * 1024 * 1024;

    // History is an ObservableCollection mutated from background sync tasks while UI reads it;
    // callers that add/clear should marshal to the UI dispatcher when one is available.
    internal void AddHistory(ClipboardHistoryEntry entry)
    {
        var stored = entry.RawPayload.Length > MaxHistoryPayloadBytesPerItem
            ? entry with { RawPayload = [] }
            : entry;

        lock (History)
        {
            History.Insert(0, stored);
            while (History.Count > MaxHistoryItems)
            {
                History.RemoveAt(History.Count - 1);
            }
            long totalPayload = 0;
            for (int i = 0; i < History.Count; i++)
            {
                totalPayload += History[i].RawPayload.Length;
            }
            // Drop payloads from the oldest entries first and keep the running total accurate.
            for (int i = History.Count - 1; i >= 0 && totalPayload > MaxHistoryTotalPayloadBytes; i--)
            {
                int len = History[i].RawPayload.Length;
                if (len == 0) continue;
                totalPayload -= len;
                History[i] = History[i] with { RawPayload = [] };
            }
        }
        // Notify with the trimmed entry actually stored so subscribers never keep multi-MB payloads alive.
        ItemSynced?.Invoke(stored);
    }

    private static string TruncatePreview(string s)
    {
        string singleLine = s.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length > 72 ? singleLine[..72] + "..." : singleLine;
    }

    private static string FormatSize(int bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        _ => $"{bytes / (1024.0 * 1024.0):F2} MB"
    };

    public async ValueTask DisposeAsync()
    {
        await DetachAsync(allowUiDispatch: false).ConfigureAwait(false);
        // Semaphores are intentionally not disposed: background clipboard/sync tasks may still be
        // releasing them after detach; SemaphoreSlim only allocates a wait handle on first Wait(timeout).
    }
}

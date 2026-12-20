using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using IphoneFluent.AppleProtocol.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Streams;
using WinClipboard = Windows.ApplicationModel.DataTransfer.Clipboard;

namespace IphoneFluent.Clipboard;

public abstract record PcClipboardPayload
{
    public sealed record Text(string Value, bool IsWebLink = false) : PcClipboardPayload;
    public sealed record Image(byte[] PngBytes, string? SuggestedName = null) : PcClipboardPayload;
    public sealed record SingleFile(
        string FileName,
        string Uti,
        byte[] Bytes,
        byte[]? TiffTwin,
        string? SourceFilePath = null,
        byte[]? PreviewPngBytes = null) : PcClipboardPayload;
    public sealed record Skipped(string Reason) : PcClipboardPayload;
}

/// <summary>
/// Thread-safe Win32 + WinRT Clipboard bridge.
/// Uses Win32 WM_CLIPBOARDUPDATE + OpenClipboard so background copy/paste in Explorer, Word, or Browsers
/// works reliably even when the WinUI window is unfocused, with WinRT DataPackage fallback for virtual files.
/// </summary>
public sealed class WindowsClipboardBridge
{
    private const uint CfText = 1;
    private const uint CfDib = 8;
    private const uint CfUnicodeText = 13;
    private const uint CfHDrop = 15;
    private const uint CfDibV5 = 17;
    private const uint GmemMoveable = 0x0002;
    private static readonly uint CfPng = RegisterClipboardFormatW("PNG");

    private readonly Func<Func<Task>, Task> _runOnUiAsync;
    private readonly Func<uint> _sequenceProvider;
    private int _selfWriteInProgress;
    private long _selfWrittenSeq = -1;
    private long _selfWriteCompletedAtMs;
    private nint _clipboardHwnd;
    private bool _win32ListenerRegistered;
    private volatile bool _stopped;

    public WindowsClipboardBridge(Func<Func<Task>, Task> runOnUiAsync)
        : this(runOnUiAsync, GetClipboardSequenceNumber)
    {
    }

    internal WindowsClipboardBridge(Func<Func<Task>, Task> runOnUiAsync, Func<uint> sequenceProvider)
    {
        _runOnUiAsync = runOnUiAsync;
        _sequenceProvider = sequenceProvider;
    }

    public event Action? LocalClipboardChanged;

    public void AttachWindowHandle(nint hwnd)
    {
        _clipboardHwnd = hwnd;
    }

    public void DetachWindowHandle()
    {
        if (_win32ListenerRegistered && _clipboardHwnd != nint.Zero)
        {
            try { RemoveClipboardFormatListener(_clipboardHwnd); } catch { }
            _win32ListenerRegistered = false;
        }
        _clipboardHwnd = nint.Zero;
    }

    public void NotifyWindowClipboardUpdate()
    {
        if (IsSuppressedSelfEvent())
        {
            return;
        }
        LocalClipboardChanged?.Invoke();
    }

    public Task StartWatchingAsync()
    {
        _stopped = false;
        return _runOnUiAsync(() =>
        {
            if (!_stopped)
            {
                if (_clipboardHwnd != nint.Zero)
                {
                    if (!_win32ListenerRegistered)
                    {
                        _win32ListenerRegistered = AddClipboardFormatListener(_clipboardHwnd);
                    }
                    if (_win32ListenerRegistered)
                    {
                        WinClipboard.ContentChanged -= OnClipboardContentChanged;
                        return Task.CompletedTask;
                    }
                }

                WinClipboard.ContentChanged -= OnClipboardContentChanged;
                WinClipboard.ContentChanged += OnClipboardContentChanged;
            }
            return Task.CompletedTask;
        });
    }

    public Task StopWatchingAsync()
    {
        _stopped = true;
        return _runOnUiAsync(() =>
        {
            WinClipboard.ContentChanged -= OnClipboardContentChanged;
            if (_win32ListenerRegistered && _clipboardHwnd != nint.Zero)
            {
                try { RemoveClipboardFormatListener(_clipboardHwnd); } catch { }
                _win32ListenerRegistered = false;
            }
            return Task.CompletedTask;
        });
    }

    public void StopWatchingImmediateNoDispatch()
    {
        _stopped = true;
    }

    public async Task<PcClipboardPayload?> CaptureCurrentAsync()
    {
        string? filePathToRead = null;
        IStorageFile? virtualFile = null;
        string? rejectedReason = null;
        byte[]? rawPngBytes = null;
        byte[]? rawBitmapStreamBytes = null;
        string? bitmapTitle = null;
        string? capturedText = null;
        bool isWebLink = false;

        // 1. Primary path: Win32 OpenClipboard works even when the WinUI window is in background (Explorer/Chrome/Word).
        for (int attempt = 0; attempt < 4 && !_stopped; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(50).ConfigureAwait(false);
            }

            if (TryReadWin32Clipboard(
                out filePathToRead,
                out rejectedReason,
                out rawPngBytes,
                out rawBitmapStreamBytes,
                out capturedText))
            {
                break;
            }
        }

        if (_stopped)
        {
            return null;
        }

        // 2. Fallback path: WinRT Clipboard for virtual StorageItems / WebLinks when foreground.
        if (filePathToRead is null &&
            rejectedReason is null &&
            rawPngBytes is null &&
            rawBitmapStreamBytes is null &&
            capturedText is null)
        {
            for (int attempt = 0; attempt < 2 && !_stopped; attempt++)
            {
                if (attempt > 0) await Task.Delay(55).ConfigureAwait(false);
                bool transientRetry = false;

                await _runOnUiAsync(async () =>
                {
                    DataPackageView view;
                    try
                    {
                        view = WinClipboard.GetContent();
                    }
                    catch
                    {
                        transientRetry = true;
                        return;
                    }

                    try
                    {
                        if (view.Contains(StandardDataFormats.StorageItems))
                        {
                            var items = await view.GetStorageItemsAsync();
                            if (items.Count == 1 && items[0] is IStorageFile storageFile)
                            {
                                if (!string.IsNullOrEmpty(storageFile.Path) && File.Exists(storageFile.Path))
                                {
                                    filePathToRead = storageFile.Path;
                                }
                                else
                                {
                                    virtualFile = storageFile;
                                }
                                return;
                            }
                            if (items.Count == 1)
                            {
                                rejectedReason = "Folder clipboard copy is not supported directly; compress as .zip first.";
                                return;
                            }
                            if (items.Count > 1)
                            {
                                rejectedReason = $"Selected {items.Count} files — single-file PC->iPhone copy only (or compress as .zip).";
                                return;
                            }
                        }

                        if (view.Contains(StandardDataFormats.Bitmap))
                        {
                            var streamRef = await view.GetBitmapAsync();
                            using var ras = await streamRef.OpenReadAsync();
                            rawBitmapStreamBytes = await ReadRandomAccessStreamBytesAsync(ras);
                            try
                            {
                                string? title = view.Properties?.Title;
                                if (!string.IsNullOrWhiteSpace(title))
                                {
                                    bitmapTitle = title.Trim();
                                }
                            }
                            catch
                            {
                            }
                            return;
                        }

                        if (view.Contains(StandardDataFormats.WebLink))
                        {
                            var uri = await view.GetWebLinkAsync();
                            if (uri is not null &&
                                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                            {
                                capturedText = uri.ToString();
                                isWebLink = true;
                                return;
                            }
                        }

                        if (view.Contains(StandardDataFormats.Text))
                        {
                            string txt = await view.GetTextAsync();
                            if (!string.IsNullOrWhiteSpace(txt))
                            {
                                capturedText = txt;
                            }
                            return;
                        }
                    }
                    catch
                    {
                        transientRetry = true;
                    }
                }).ConfigureAwait(false);

                if (!transientRetry || filePathToRead is not null || virtualFile is not null ||
                    rawBitmapStreamBytes is not null || capturedText is not null || rejectedReason is not null)
                {
                    break;
                }
            }
        }

        if (rejectedReason is not null)
        {
            return new PcClipboardPayload.Skipped(rejectedReason);
        }

        if (filePathToRead is not null && File.Exists(filePathToRead))
        {
            var fi = new FileInfo(filePathToRead);
            if (fi.Length == 0)
            {
                return new PcClipboardPayload.Skipped($"'{fi.Name}' is empty (0 bytes).");
            }
            if (fi.Length > ClipboardInboxWriter.MaxFileSizeBytes)
            {
                return new PcClipboardPayload.Skipped($"'{fi.Name}' exceeds the 96 MB clipboard transfer limit.");
            }
            byte[] bytes = await File.ReadAllBytesAsync(filePathToRead).ConfigureAwait(false);
            return await BuildSingleFilePayloadAsync(fi.Name, fi.Extension, bytes, filePathToRead).ConfigureAwait(false);
        }

        if (virtualFile is not null)
        {
            using var vStream = await virtualFile.OpenReadAsync().AsTask().ConfigureAwait(false);
            if (vStream.Size > ClipboardInboxWriter.MaxFileSizeBytes)
            {
                return new PcClipboardPayload.Skipped($"'{virtualFile.Name}' exceeds the 96 MB clipboard transfer limit.");
            }
            byte[] vBytes = await ReadRandomAccessStreamBytesAsync(vStream).ConfigureAwait(false);
            if (vBytes.Length == 0)
            {
                return new PcClipboardPayload.Skipped($"'{virtualFile.Name}' is empty (0 bytes).");
            }
            return await BuildSingleFilePayloadAsync(virtualFile.Name, Path.GetExtension(virtualFile.Name), vBytes, null).ConfigureAwait(false);
        }

        byte[]? imgSourceBytes = rawPngBytes is { Length: > 0 } ? rawPngBytes : rawBitmapStreamBytes;
        if (imgSourceBytes is { Length: > 0 })
        {
            byte[] pngBytes;
            try
            {
                pngBytes = rawPngBytes is { Length: > 0 } && ImageTranscoder.IsPngSignature(rawPngBytes)
                    ? rawPngBytes
                    : await ImageTranscoder.TranscodeToPngAsync(imgSourceBytes).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return new PcClipboardPayload.Skipped($"Corrupt clipboard image skipped: {ex.Message}");
            }
            string? suggestedName = NormalizeBitmapTitle(bitmapTitle);
            return new PcClipboardPayload.Image(pngBytes, suggestedName);
        }

        if (!string.IsNullOrEmpty(capturedText))
        {
            if (!isWebLink && TryNormalizeHttpWebLink(capturedText, out string webUrl))
            {
                return new PcClipboardPayload.Text(webUrl, IsWebLink: true);
            }
            return new PcClipboardPayload.Text(capturedText, isWebLink);
        }

        return null;
    }

    private bool TryReadWin32Clipboard(
        out string? filePath,
        out string? rejectedReason,
        out byte[]? rawPngBytes,
        out byte[]? rawBmpBytes,
        out string? text)
    {
        filePath = null;
        rejectedReason = null;
        rawPngBytes = null;
        rawBmpBytes = null;
        text = null;

        if (_stopped || !OpenClipboard(_clipboardHwnd))
        {
            return false;
        }

        try
        {
            if (IsClipboardFormatAvailable(CfHDrop))
            {
                nint hDrop = GetClipboardData(CfHDrop);
                if (hDrop != nint.Zero)
                {
                    uint count = DragQueryFileW(hDrop, 0xFFFFFFFFu, null, 0);
                    if (count == 1)
                    {
                        uint charLen = DragQueryFileW(hDrop, 0, null, 0);
                        if (charLen > 0)
                        {
                            char[] buf = new char[charLen + 1];
                            uint copied = DragQueryFileW(hDrop, 0, buf, (uint)buf.Length);
                            string candidate = new(buf, 0, (int)copied);
                            if (Directory.Exists(candidate))
                            {
                                rejectedReason = "Folder clipboard copy is not supported directly; compress as .zip first.";
                            }
                            else if (File.Exists(candidate))
                            {
                                filePath = candidate;
                            }
                        }
                        if (filePath is not null || rejectedReason is not null)
                        {
                            return true;
                        }
                    }
                    if (count > 1)
                    {
                        rejectedReason = $"Selected {count} files — single-file PC->iPhone copy only (or compress as .zip).";
                        return true;
                    }
                }
            }

            if (CfPng != 0 && IsClipboardFormatAvailable(CfPng))
            {
                nint hPng = GetClipboardData(CfPng);
                if (ReadGlobalBytes(hPng) is { Length: > 0 } png)
                {
                    rawPngBytes = png;
                    return true;
                }
            }

            if (IsClipboardFormatAvailable(CfDibV5))
            {
                nint hDib = GetClipboardData(CfDibV5);
                if (ReadGlobalBytes(hDib) is { Length: > 0 } dib && BuildBmpFromDib(dib) is { } bmp)
                {
                    rawBmpBytes = bmp;
                    return true;
                }
            }

            if (IsClipboardFormatAvailable(CfDib))
            {
                nint hDib = GetClipboardData(CfDib);
                if (ReadGlobalBytes(hDib) is { Length: > 0 } dib && BuildBmpFromDib(dib) is { } bmp)
                {
                    rawBmpBytes = bmp;
                    return true;
                }
            }

            if (IsClipboardFormatAvailable(CfUnicodeText))
            {
                nint hText = GetClipboardData(CfUnicodeText);
                if (ReadGlobalUnicodeString(hText) is { Length: > 0 } uTxt && !string.IsNullOrWhiteSpace(uTxt))
                {
                    text = uTxt;
                    return true;
                }
            }

            if (IsClipboardFormatAvailable(CfText))
            {
                nint hAnsi = GetClipboardData(CfText);
                if (ReadGlobalAnsiString(hAnsi) is { Length: > 0 } aTxt && !string.IsNullOrWhiteSpace(aTxt))
                {
                    text = aTxt;
                    return true;
                }
            }

            // Nothing readable on the clipboard (e.g. only exotic formats): report failure so the
            // WinRT fallback path in CaptureCurrentAsync still runs.
            return false;
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static byte[]? BuildBmpFromDib(byte[] dib)
    {
        if (dib.Length < 40) return null;
        uint biSize = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(0, 4));
        if (biSize < 40 || biSize > dib.Length) return null;
        int width = BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(4, 4));
        int height = BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(8, 4));
        ushort bpp = BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(14, 2));
        uint compression = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(16, 4));
        uint clrUsed = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(32, 4));
        uint biSizeImage = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(20, 4));
        if (width <= 0 || height == 0 || bpp == 0) return null;

        int paletteCount = clrUsed > 0 ? (int)Math.Min(clrUsed, 256u) : (bpp <= 8 ? (1 << bpp) : 0);
        int masks = (biSize == 40 && compression == 3) ? 12 : 0;
        int headerBytes = 14 + (int)biSize + paletteCount * 4 + masks;
        if (headerBytes > 14 + dib.Length) return null;

        // Trim the trailing GlobalAlloc padding so the BMP contains exactly the pixel data the
        // header declares; some decoders reject files with stray bytes past the bitmap array.
        int declaredPixels = biSizeImage > 0
            ? (int)Math.Min(biSizeImage, (uint)dib.Length)
            : (int)Math.Min((((long)width * bpp + 31) / 32) * 4 * Math.Abs((long)height), dib.Length);
        int dibBytes = Math.Min(dib.Length, (int)biSize + paletteCount * 4 + masks + declaredPixels);
        dibBytes = Math.Max(dibBytes, (int)biSize);

        byte[] bmp = new byte[14 + dibBytes];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(2, 4), (uint)bmp.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(10, 4), (uint)headerBytes);
        System.Buffer.BlockCopy(dib, 0, bmp, 14, dibBytes);
        return bmp;
    }

    // CF_TEXT is ANSI: use the active system code page, not Latin1.
    private static readonly Encoding AnsiEncoding = ResolveAnsiEncoding();

    private static Encoding ResolveAnsiEncoding()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(GetACP());
        }
        catch
        {
            return Encoding.UTF8;
        }
    }

    [DllImport("kernel32.dll")]
    private static extern int GetACP();

    private static async Task<PcClipboardPayload.SingleFile> BuildSingleFilePayloadAsync(
        string fileName,
        string extension,
        byte[] bytes,
        string? sourceFilePath)
    {
        string uti = PasteboardUtis.UtiForExtension(extension);
        byte[]? fallbackPngTwin = null;
        byte[]? previewPng = null;
        if (PasteboardUtis.IsImageUti(uti))
        {
            previewPng = await ImageTranscoder.TryTranscodeToPngAsync(bytes).ConfigureAwait(false);
            if (previewPng is not null &&
                !string.Equals(uti, PasteboardUtis.Png, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(uti, PasteboardUtis.Jpeg, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(uti, PasteboardUtis.Heic, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(uti, PasteboardUtis.Heif, StringComparison.OrdinalIgnoreCase))
            {
                fallbackPngTwin = previewPng;
            }
        }
        return new PcClipboardPayload.SingleFile(fileName, uti, bytes, fallbackPngTwin, sourceFilePath, previewPng);
    }

    private static async Task<byte[]> ReadRandomAccessStreamBytesAsync(IRandomAccessStream stream)
    {
        ulong size = stream.Size;
        if (size == 0 || size > ClipboardInboxWriter.MaxFileSizeBytes)
        {
            return [];
        }
        int total = checked((int)size);
        byte[] bytes = new byte[total];
        using var reader = new DataReader(stream.GetInputStreamAt(0));
        int offset = 0;
        while (offset < total)
        {
            uint loaded = await reader.LoadAsync((uint)(total - offset)).AsTask().ConfigureAwait(false);
            if (loaded == 0) break;
            byte[] chunk = new byte[loaded];
            reader.ReadBytes(chunk);
            System.Buffer.BlockCopy(chunk, 0, bytes, offset, (int)loaded);
            offset += (int)loaded;
        }
        try { reader.DetachStream(); } catch { }
        return offset == total ? bytes : bytes[..offset];
    }

    private static string? NormalizeBitmapTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        string cleaned = ClipboardInboxWriter.SanitizeFilename(title, ".png");
        if (string.IsNullOrWhiteSpace(Path.GetExtension(cleaned)))
        {
            cleaned += ".png";
        }
        return cleaned;
    }

    internal static bool TryNormalizeHttpWebLink(string rawText, out string url)
    {
        url = string.Empty;
        string trimmed = rawText.Trim();
        if (trimmed.Length == 0 || trimmed.Any(char.IsWhiteSpace))
        {
            return false;
        }
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            url = trimmed;
            return true;
        }
        return false;
    }

    public async Task SetTextAsync(string text)
    {
        if (_stopped) return;
        uint seqBefore = BeginSelfWrite();
        try
        {
            if (await TryWriteWin32WithRetryAsync(() => WriteWin32TextLocked(text)).ConfigureAwait(false))
            {
                return;
            }

            await ExecuteClipboardWriteWithRetryAsync(() =>
            {
                var pkg = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
                pkg.SetText(text);
                if (TryNormalizeHttpWebLink(text, out string webUrl) && Uri.TryCreate(webUrl, UriKind.Absolute, out var uri))
                {
                    pkg.SetWebLink(uri);
                }
                WinClipboard.SetContent(pkg);
                try { WinClipboard.Flush(); } catch { }
                return Task.CompletedTask;
            }).ConfigureAwait(false);
        }
        finally
        {
            EndSelfWrite(seqBefore);
        }
    }

    public async Task SetBitmapAsync(byte[] pngBytes)
    {
        if (_stopped) return;
        byte[]? dib = await ImageTranscoder.TryBuildDibAsync(pngBytes).ConfigureAwait(false);
        uint seqBefore = BeginSelfWrite();
        try
        {
            if (await TryWriteWin32WithRetryAsync(() =>
                {
                    if (!WriteWin32PngLocked(pngBytes, clearFirst: true)) return false;
                    if (dib is { Length: > 0 }) WriteWin32DibLocked(dib);
                    return true;
                }).ConfigureAwait(false))
            {
                return;
            }

            await ExecuteClipboardWriteWithRetryAsync(async () =>
            {
                using var ras = new InMemoryRandomAccessStream();
                await ras.WriteAsync(pngBytes.AsBuffer());
                ras.Seek(0);

                var pkg = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
                pkg.SetBitmap(RandomAccessStreamReference.CreateFromStream(ras));
                WinClipboard.SetContent(pkg);
                try { WinClipboard.Flush(); } catch { }
            }).ConfigureAwait(false);
        }
        finally
        {
            EndSelfWrite(seqBefore);
        }
    }

    public async Task SetFileAsync(string localFilePath, byte[]? optionalPreviewPngBytes = null)
    {
        if (_stopped) return;
        if (!File.Exists(localFilePath)) return;
        byte[]? optionalDib = optionalPreviewPngBytes is { Length: > 0 }
            ? await ImageTranscoder.TryBuildDibAsync(optionalPreviewPngBytes).ConfigureAwait(false)
            : null;
        uint seqBefore = BeginSelfWrite();
        try
        {
            bool winRtOk = false;
            await _runOnUiAsync(async () =>
            {
                try
                {
                    var file = await StorageFile.GetFileFromPathAsync(localFilePath);
                    var pkg = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
                    pkg.SetStorageItems([file], readOnly: true);

                    if (optionalPreviewPngBytes is { Length: > 0 })
                    {
                        using var ras = new InMemoryRandomAccessStream();
                        await ras.WriteAsync(optionalPreviewPngBytes.AsBuffer());
                        ras.Seek(0);
                        pkg.SetBitmap(RandomAccessStreamReference.CreateFromStream(ras));
                    }

                    WinClipboard.SetContent(pkg);
                    try { WinClipboard.Flush(); } catch { }
                    winRtOk = true;
                }
                catch
                {
                    winRtOk = false;
                }
            }).ConfigureAwait(false);

            if (winRtOk)
            {
                return;
            }

            // Background fallback when WinRT Clipboard.SetContent fails due to unfocused desktop window.
            await TryWriteWin32WithRetryAsync(() =>
            {
                if (!EmptyClipboard()) return false;
                if (!WriteWin32HdropLocked(localFilePath)) return false;
                if (optionalPreviewPngBytes is { Length: > 0 })
                {
                    WriteWin32PngLocked(optionalPreviewPngBytes, clearFirst: false);
                    if (optionalDib is { Length: > 0 }) WriteWin32DibLocked(optionalDib);
                }
                return true;
            }).ConfigureAwait(false);
        }
        finally
        {
            EndSelfWrite(seqBefore);
        }
    }

    private async Task<bool> TryWriteWin32WithRetryAsync(Func<bool> writeUnderLock)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (_stopped) return false;
            if (attempt > 0) await Task.Delay(50).ConfigureAwait(false);
            if (!OpenClipboard(_clipboardHwnd)) continue;
            try
            {
                if (writeUnderLock()) return true;
            }
            finally
            {
                CloseClipboard();
            }
        }
        return false;
    }

    private static bool WriteWin32TextLocked(string text)
    {
        byte[] utf16 = Encoding.Unicode.GetBytes(text + "\0");
        nint hMem = AllocAndCopyHGlobal(utf16);
        if (hMem == nint.Zero) return false;
        if (!EmptyClipboard() || SetClipboardData(CfUnicodeText, hMem) == nint.Zero)
        {
            // Allocate before emptying so a failed allocation never clears the user's clipboard.
            GlobalFree(hMem);
            return false;
        }
        return true;
    }

    private static bool WriteWin32PngLocked(byte[] pngBytes, bool clearFirst)
    {
        if (CfPng == 0) return false;
        nint hMem = AllocAndCopyHGlobal(pngBytes);
        if (hMem == nint.Zero) return false;
        if (clearFirst && !EmptyClipboard())
        {
            GlobalFree(hMem);
            return false;
        }
        if (SetClipboardData(CfPng, hMem) == nint.Zero)
        {
            GlobalFree(hMem);
            return false;
        }
        return true;
    }

    private static bool WriteWin32DibLocked(byte[] dib)
    {
        nint hMem = AllocAndCopyHGlobal(dib);
        if (hMem == nint.Zero) return false;
        if (SetClipboardData(CfDib, hMem) == nint.Zero)
        {
            GlobalFree(hMem);
            return false;
        }
        return true;
    }

    private static bool WriteWin32HdropLocked(string localFilePath)
    {
        byte[] pathUtf16 = Encoding.Unicode.GetBytes(localFilePath + "\0\0");
        const int dropFilesHeaderSize = 20;
        byte[] block = new byte[dropFilesHeaderSize + pathUtf16.Length];
        BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(0, 4), dropFilesHeaderSize); // pFiles
        BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(16, 4), 1); // fWide = TRUE
        System.Buffer.BlockCopy(pathUtf16, 0, block, dropFilesHeaderSize, pathUtf16.Length);

        nint hMem = AllocAndCopyHGlobal(block);
        if (hMem == nint.Zero) return false;
        if (SetClipboardData(CfHDrop, hMem) == nint.Zero)
        {
            GlobalFree(hMem);
            return false;
        }
        return true;
    }

    private static nint AllocAndCopyHGlobal(byte[] data)
    {
        nint hMem = GlobalAlloc(GmemMoveable, (nuint)data.Length);
        if (hMem == nint.Zero) return nint.Zero;
        nint ptr = GlobalLock(hMem);
        if (ptr == nint.Zero)
        {
            GlobalFree(hMem);
            return nint.Zero;
        }
        try
        {
            Marshal.Copy(data, 0, ptr, data.Length);
            return hMem;
        }
        finally
        {
            GlobalUnlock(hMem);
        }
    }

    private static byte[]? ReadGlobalBytes(nint hMem)
    {
        if (hMem == nint.Zero) return null;
        nuint sz = GlobalSize(hMem);
        if (sz == 0 || sz > ClipboardInboxWriter.MaxFileSizeBytes) return null;
        nint ptr = GlobalLock(hMem);
        if (ptr == nint.Zero) return null;
        try
        {
            byte[] buf = new byte[(int)sz];
            Marshal.Copy(ptr, buf, 0, buf.Length);
            return buf;
        }
        finally
        {
            GlobalUnlock(hMem);
        }
    }

    private static string? ReadGlobalUnicodeString(nint hMem)
    {
        if (hMem == nint.Zero) return null;
        nuint sz = GlobalSize(hMem);
        if (sz < 2 || sz > ClipboardInboxWriter.MaxFileSizeBytes) return null;
        nint ptr = GlobalLock(hMem);
        if (ptr == nint.Zero) return null;
        try
        {
            int byteLen = (int)(sz & ~(nuint)1);
            byte[] buf = new byte[byteLen];
            Marshal.Copy(ptr, buf, 0, byteLen);
            int nullAt = -1;
            for (int i = 0; i + 1 < byteLen; i += 2)
            {
                if (buf[i] == 0 && buf[i + 1] == 0)
                {
                    nullAt = i;
                    break;
                }
            }
            return Encoding.Unicode.GetString(buf, 0, nullAt >= 0 ? nullAt : byteLen);
        }
        finally { GlobalUnlock(hMem); }
    }

    private static string? ReadGlobalAnsiString(nint hMem)
    {
        if (hMem == nint.Zero) return null;
        nuint sz = GlobalSize(hMem);
        if (sz == 0 || sz > ClipboardInboxWriter.MaxFileSizeBytes) return null;
        nint ptr = GlobalLock(hMem);
        if (ptr == nint.Zero) return null;
        try
        {
            int byteLen = (int)sz;
            byte[] buf = new byte[byteLen];
            Marshal.Copy(ptr, buf, 0, byteLen);
            int nullAt = Array.IndexOf(buf, (byte)0);
            return AnsiEncoding.GetString(buf, 0, nullAt >= 0 ? nullAt : byteLen);
        }
        finally { GlobalUnlock(hMem); }
    }

    private async Task ExecuteClipboardWriteWithRetryAsync(Func<Task> uiWriteAction)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (_stopped) return;
            if (attempt > 0)
            {
                await Task.Delay(55).ConfigureAwait(false);
            }

            bool retry = false;
            await _runOnUiAsync(async () =>
            {
                try
                {
                    await uiWriteAction().ConfigureAwait(false);
                }
                catch
                {
                    retry = true;
                }
            }).ConfigureAwait(false);

            if (!retry)
            {
                return;
            }
        }
    }

    internal uint BeginSelfWrite()
    {
        uint seqBefore = _sequenceProvider();
        Interlocked.Increment(ref _selfWriteInProgress);
        return seqBefore;
    }

    internal void EndSelfWrite(uint seqBefore)
    {
        uint seqAfter = _sequenceProvider();
        if (seqAfter > 0 && seqAfter != seqBefore)
        {
            Interlocked.Exchange(ref _selfWrittenSeq, seqAfter);
            Interlocked.Exchange(ref _selfWriteCompletedAtMs, Environment.TickCount64);
        }
        Interlocked.Decrement(ref _selfWriteInProgress);
    }

    internal bool IsSuppressedSelfEvent()
    {
        if (_stopped)
        {
            return true;
        }
        if (Volatile.Read(ref _selfWriteInProgress) > 0)
        {
            return true;
        }

        uint currentSeq = _sequenceProvider();
        long recordedSeq = Interlocked.Read(ref _selfWrittenSeq);
        long elapsedMs = Environment.TickCount64 - Interlocked.Read(ref _selfWriteCompletedAtMs);
        if (currentSeq > 0)
        {
            if (recordedSeq > 0)
            {
                if (currentSeq == (uint)recordedSeq && elapsedMs <= 5000)
                {
                    return true;
                }
                if (currentSeq != (uint)recordedSeq)
                {
                    Interlocked.CompareExchange(ref _selfWrittenSeq, -1, recordedSeq);
                }
            }
            return false;
        }

        return elapsedMs >= 0 && elapsedMs <= 800 && Interlocked.Read(ref _selfWriteCompletedAtMs) > 0;
    }

    private void OnClipboardContentChanged(object? sender, object e)
    {
        if (IsSuppressedSelfEvent())
        {
            return;
        }
        LocalClipboardChanged?.Invoke();
    }

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(nint hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(nint hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(nint hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll")]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetClipboardData(uint uFormat);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetClipboardData(uint uFormat, nint hMem);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterClipboardFormatW(string lpszFormat);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFileW(nint hDrop, uint iFile, [Out] char[]? lpszFile, uint cch);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalFree(nint hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalLock(nint hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(nint hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint GlobalSize(nint hMem);
}

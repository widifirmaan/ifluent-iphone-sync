using System.Collections.ObjectModel;
using System.Net.NetworkInformation;
using IphoneFluent.App.Dialogs;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.RemoteXpc;
using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.AppleProtocol.Services.DisplayStream;
using IphoneFluent.AppleProtocol.Usbmux;
using IphoneFluent.Clipboard;
using IphoneFluent.Media;
using Microsoft.UI.Dispatching;

namespace IphoneFluent.App.Services;

public sealed record SavedDeviceItem(
    string Udid,
    string DisplayName,
    string Model,
    string WifiEndpoint,
    string TailscaleEndpoint,
    string PinStatus,
    bool HasRemotePairing)
{
    public static SavedDeviceItem FromRecord(StoredDeviceRecord rec) => FromRecord(rec, null);

    public static SavedDeviceItem FromRecord(StoredDeviceRecord rec, ConnectedDeviceInfo? activeDevice)
    {
        string pinStatus = rec.NoPin
            ? "No PIN (auto-unlock off)"
            : (!string.IsNullOrEmpty(rec.Pin) ? "Protected (DPAPI)" : "Not configured");

        bool isThisActive = activeDevice is not null &&
            string.Equals(activeDevice.Udid, rec.Udid, StringComparison.OrdinalIgnoreCase);

        string wifi = isThisActive
            ? (activeDevice!.Transport == ConnectionTransportKind.Wifi && !string.IsNullOrWhiteSpace(activeDevice.WifiIp)
                ? activeDevice.WifiIp
                : activeDevice.Transport == ConnectionTransportKind.Usb ? "USB CoreDevice" : "Dynamic")
            : "Dynamic (Wi-Fi Lokal)";

        string ts = isThisActive &&
            activeDevice!.Transport == ConnectionTransportKind.Tailscale &&
            !string.IsNullOrWhiteSpace(activeDevice.WifiIp)
            ? activeDevice.WifiIp
            : "Dynamic (Tailscale)";

        return new SavedDeviceItem(
            rec.Udid,
            string.IsNullOrWhiteSpace(rec.DeviceName) ? "iPhone" : rec.DeviceName,
            string.IsNullOrWhiteSpace(rec.DeviceModel) ? "iPhone" : rec.DeviceModel,
            wifi,
            ts,
            pinStatus,
            rec.RemotePairingIdentity is not null);
    }
}

public sealed class IphoneControllerService : IAsyncDisposable
{
    public const string AppServiceRsdServiceName = "com.apple.coredevice.appservice";
    public const string LaunchApplicationFeature = "com.apple.coredevice.feature.launchapplication";
    // iOS forgets the external keyboard after roughly 30 s without a HID report.
    private const int KeyboardPresencePulseMs = 10_000;

    private readonly DispatcherQueue _uiDispatcher;
    private readonly DeviceSecretVault _vault;
    private readonly ConnectionOrchestrator _orchestrator;
    private readonly ClipboardInboxWriter _inboxWriter;
    private readonly WindowsClipboardBridge _clipboardBridge;
    private readonly ClipboardSyncEngine _clipboardEngine;
    private readonly AncsNotificationService _notifications;
    private readonly AppPreferencesStore _preferences;
    private readonly TailscaleService _tailscale;
    private readonly WindowsNotificationForwarder _winNotifier = new();
    private readonly D3D11VideoPresenter _presenter = new();
    private readonly AudioOutputPresenter _audioPresenter = new();

    private readonly SemaphoreSlim _transitionLock = new(1, 1);
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly System.Threading.Channels.Channel<Func<Task>> _hidCommandChannel =
        System.Threading.Channels.Channel.CreateBounded<Func<Task>>(
            new System.Threading.Channels.BoundedChannelOptions(256)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = System.Threading.Channels.BoundedChannelFullMode.Wait
            });
    private readonly Task _hidCommandWorkerTask;
    private readonly object _usbStateSync = new();
    private readonly SessionLogWriter _sessionLog = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "IphoneFluent",
        "session.log"));

    private CancellationTokenSource? _connectAttemptCts;
    private int _connectInFlight;
    private int _displayLossRetryInFlight;
    private DisplayMediaStreamSession? _latestFaultedDisplay;
    private CancellationTokenSource? _usbFlowCts;
    private Task? _usbWatcherTask;
    private Task? _usbFlowTask;
    private UsbOnboardingPrompts? _usbPrompts;
    private long _pendingTouchMoveSeq;
    private ushort _lastTouchX = 32767;
    private ushort _lastTouchY = 32767;

    private IphoneSession? _session;
    private DisplayMediaStreamSession? _displaySession;
    private HidController? _hid;
    private OrientationServiceClient? _orientation;
    private int _shutdownStarted;
    private int _disposed;
    private volatile bool _isShuttingDown;

    private uint? _activeUsbDeviceId;
    private string? _activeUsbUdid;
    private bool _usbReadyForUnplugWifi;
    private bool _usbDeclinedOnCurrentPlug;
    private volatile int _currentRotationDegrees;
    private volatile ConnectionPhase _phase = ConnectionPhase.Idle;
    private volatile string _statusMessage = string.Empty;
    private volatile TailscaleStatusSnapshot? _tailscaleStatus;
    private volatile int _progressPercent;
    private volatile bool _isAudioForwardedToPc;
    private volatile bool _isIphoneSilent;
    private volatile bool _isScreenshotInProgress;
    private volatile bool _hasFirstVideoFrame;
    private volatile bool _autoUnlockInProgress;
    private volatile bool _isExternallyLocked;
    private volatile bool _isUnlockInProgress;
    private volatile bool _isClipboardTransferActive;
    private string _clipboardTransferTitle = string.Empty;
    private string _clipboardTransferDetail = string.Empty;
    private double _clipboardTransferPercent;
    private readonly SyntheticPasteTracker _syntheticPastes = new();
    private long _syntheticPasteGeneration;
    private bool _isCtrlHeldOnPc;
    private int _unlockGate;
    private int _screenshotGate;
    private long _lastDisplayRecoveryRestartTickMs = 0;
    private volatile bool _isMirrorPaused;
    private volatile bool _resumeAudioAfterMirrorPause;

    public IphoneControllerService(DispatcherQueue uiDispatcher)
    {
        _uiDispatcher = uiDispatcher;
        _vault = new DeviceSecretVault();
        _orchestrator = new ConnectionOrchestrator(_vault);
        _inboxWriter = new ClipboardInboxWriter();
        _clipboardBridge = new WindowsClipboardBridge(RunOnUiAsync);
        _clipboardEngine = new ClipboardSyncEngine(_clipboardBridge, _inboxWriter);
        _notifications = new AncsNotificationService(uiDispatcher);
        _preferences = new AppPreferencesStore();
        _tailscale = new TailscaleService();

        _orchestrator.PhaseChanged += OnOrchestratorPhaseChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        _clipboardEngine.ItemSynced += OnClipboardEngineItemSynced;
        _clipboardEngine.SyncWarning += msg => RaiseLog($"[Clipboard] {msg}");
        _clipboardEngine.TransferProgressChanged += OnClipboardTransferProgressChanged;
        _notifications.StatusChanged += RaiseStateChanged;
        _notifications.LogMessage += RaiseLog;
        _notifications.NewRealtimeNotificationReceived += OnRealtimeNotificationReceived;
        _notifications.NotificationDismissed += uid => _winNotifier.DismissToast(uid);
        _presenter.FrameSizeChanged += (_, size) =>
            RunOnUi(() => VideoSizeChanged?.Invoke(size));
        _presenter.ExternalLockStateChanged += OnExternalBlackScreenChanged;
        _presenter.KeyframeNeeded += () =>
        {
            if (Volatile.Read(ref _displaySession) is { } disp)
            {
                _ = disp.RequestKeyframeAsync();
            }
        };
        _hidCommandWorkerTask = Task.Run(() => RunHidCommandWorkerAsync(_lifetimeCts.Token));
    }

    public D3D11VideoPresenter Presenter => _presenter;
    public AudioOutputPresenter AudioPresenter => _audioPresenter;
    public DeviceSecretVault Vault => _vault;
    public ClipboardInboxWriter InboxWriter => _inboxWriter;
    public AncsNotificationService Notifications => _notifications;
    public AppPreferencesStore Preferences => _preferences;
    public TailscaleStatusSnapshot? TailscaleStatus => _tailscaleStatus;

    public ObservableCollection<SavedDeviceItem> SavedDevices { get; } = new();
    public ObservableCollection<TailscalePeerInfo> TailscalePeers { get; } = new();
    public ObservableCollection<string> DiagnosticLogs { get; } = new();

    public ConnectionPhase Phase => _phase;
    public ConnectedDeviceInfo? CurrentDevice => Volatile.Read(ref _session)?.Device;
    public int CurrentRotationDegrees => _currentRotationDegrees;
    public string StatusMessage => _statusMessage;
    public int ProgressPercent => _progressPercent;
    public bool IsConnected => Volatile.Read(ref _session) is not null;
    public bool IsMirrorStreamReady
    {
        get
        {
            var session = Volatile.Read(ref _session);
            return session is not null && _hasFirstVideoFrame && !_autoUnlockInProgress && !_isMirrorPaused;
        }
    }
    public bool IsAudioForwardedToPc => _isAudioForwardedToPc;
    public bool IsMirrorPaused => _isMirrorPaused;
    public bool IsScreenDimmed => Volatile.Read(ref _hid)?.IsScreenDimmed ?? false;
    public bool IsIphoneLocked => (Volatile.Read(ref _hid)?.IsLockedByController ?? false) || _isExternallyLocked;
    public bool IsUnlocking => _autoUnlockInProgress || _isUnlockInProgress;
    public bool IsIphoneSilent => _isIphoneSilent;
    public bool IsScreenshotInProgress => _isScreenshotInProgress;
    public bool IsLandscape => _presenter.IsLandscape;
    public bool IsClipboardTransferActive => _isClipboardTransferActive;
    public string ClipboardTransferTitle => _clipboardTransferTitle;
    public string ClipboardTransferDetail => _clipboardTransferDetail;
    public double ClipboardTransferPercent => _clipboardTransferPercent;

    /// <summary>
    /// Toggles the iPhone silent switch (Consumer HID Mute 0x00E2) and persists the state.
    /// </summary>
    public async Task ToggleMuteAsync()
    {
        if (_hid is not { } hid) return;
        try
        {
            await hid.PressButtonAsync(IndigoButtonKind.Mute, holdMs: 60, _lifetimeCts.Token).ConfigureAwait(false);
            _isIphoneSilent = !_isIphoneSilent;
            RaiseLog($"[HID] iPhone silent switch -> {(_isIphoneSilent ? "mute" : "unmute")}.");
        }
        catch (Exception ex)
        {
            RaiseLog($"[HID] Mute toggle failed: {ex.Message}");
        }
        RaiseStateChanged();
    }

    /// <summary>
    /// Toggles landscape/portrait. Rotates the iPhone orientation 90 degrees via the devicecontrol
    /// service; the next video frame changes aspect and the UI resizes the window to match.
    /// </summary>
    public Task ToggleOrientationAsync() =>
        RotateAsync(_currentRotationDegrees is 90 or 270 ? RotationDirection.Left : RotationDirection.Right);

    /// <summary>
    /// Lock when unlocked (PowerLock tap), wake and Auto-Unlock with saved PIN when locked
    /// (whether locked via this controller or manually on the iPhone itself).
    /// </summary>
    public async Task ToggleLockAsync()
    {
        if (_hid is not { } hid)
        {
            return;
        }
        // Atomic single-flight guard: two quick UI clicks must not run two unlock sequences.
        if (Interlocked.CompareExchange(ref _unlockGate, 1, 0) != 0)
        {
            return;
        }
        try
        {
            await ToggleLockCoreAsync(hid).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _unlockGate, 0);
        }
    }

    private async Task ToggleLockCoreAsync(HidController hid)
    {
        if (IsIphoneLocked)
        {
            _isUnlockInProgress = true;
            _presenter.SetPrivacyBlur(true);
            _presenter.SuppressExternalLockTransitions(suppressDetectMs: 9000, suppressClearMs: 9000);
            RaiseStateChanged();
            try
            {
                string? udid = _session?.Device.Udid;
                StoredDeviceRecord? pinRecord = !string.IsNullOrEmpty(udid) ? _vault.LoadDevice(udid) : null;
                bool hasPin = pinRecord is not null && !pinRecord.NoPin && !string.IsNullOrWhiteSpace(pinRecord.Pin);
                bool unlockSucceeded = false;

                if (hasPin && pinRecord is not null)
                {
                    RaiseLog("[HID] Unlock requested — waking iPhone and running Auto-Unlock PIN...");
                    unlockSucceeded = await SafeHidAsync(() => hid.TryAutoUnlockWithPinAsync(
                        pinRecord.Pin,
                        pinRecord.NoPin,
                        _lifetimeCts.Token,
                        RaiseLog,
                        allowRepeatAfterManualLock: true)).ConfigureAwait(false);
                    try { await Task.Delay(320, _lifetimeCts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { }
                }
                else
                {
                    RaiseLog("[HID] Unlock requested (no saved PIN) — waking iPhone and swiping up...");
                    unlockSucceeded = await SafeHidAsync(async () =>
                    {
                        await hid.PressButtonAsync(IndigoButtonKind.Wake, holdMs: 65, _lifetimeCts.Token).ConfigureAwait(false);
                        await Task.Delay(900, _lifetimeCts.Token).ConfigureAwait(false);
                        await hid.SwipeUnlockFromBottomAsync(_currentRotationDegrees, _lifetimeCts.Token).ConfigureAwait(false);
                        return true;
                    }).ConfigureAwait(false);
                }

                if (unlockSucceeded)
                {
                    _isExternallyLocked = false;
                    hid.ClearLockState();
                    _presenter.ResetExternalLockState();
                    _presenter.SuppressExternalLockTransitions(suppressDetectMs: 1200);
                    _presenter.SetPrivacyBlur(false);
                    if (_displaySession is { } disp)
                    {
                        try { await disp.RequestKeyframeAsync().ConfigureAwait(false); } catch { }
                    }
                }
                else
                {
                    _presenter.SuppressExternalLockTransitions(suppressDetectMs: 1200);
                }
            }
            finally
            {
                _isUnlockInProgress = false;
                RaiseStateChanged();
            }
            return;
        }

        _presenter.SuppressExternalLockTransitions(suppressDetectMs: 2200, suppressClearMs: 2200);
        _presenter.SetPrivacyBlur(true);
        await SafeHidAsync(async () =>
        {
            if (await hid.LockScreenAsync(force: true, ct: _lifetimeCts.Token).ConfigureAwait(false))
            {
                _isExternallyLocked = false;
                RaiseLog("[HID] Locked iPhone screen.");
            }
            else if (!_isExternallyLocked)
            {
                _presenter.SetPrivacyBlur(false);
            }
        }).ConfigureAwait(false);
        RaiseStateChanged();
    }

    /// <summary>
    /// Captures the current mirror frame, presses the hardware screenshot combo on the iPhone
    /// (Power + VolumeUp) so iOS saves it to Photos, and saves the PNG on this PC.
    /// Returns the PC file path, or null when no frame is available yet.
    /// </summary>
    public async Task<string?> TakeScreenshotAsync()
    {
        if (Interlocked.Exchange(ref _screenshotGate, 1) != 0) return null;

        _isScreenshotInProgress = true;
        RaiseStateChanged();
        try
        {
            byte[]? rgba = null;
            uint w = 0;
            uint h = 0;
            byte[]? png = null;
            await Task.Run(async () =>
            {
                rgba = _presenter.TryCaptureFrameRgba(out w, out h);
                if (rgba is not null && w > 0 && h > 0)
                {
                    png = await ImageTranscoder.EncodeRgbaToPngAsync(rgba, (int)w, (int)h).ConfigureAwait(false);
                }
            }).ConfigureAwait(false);

            if (rgba is null || w == 0 || h == 0)
            {
                RaiseLog("[Screenshot] No frame available yet.");
                return null;
            }
            if (png is null)
            {
                RaiseLog("[Screenshot] PNG encode failed.");
                return null;
            }

            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "IphoneFluent");
            Directory.CreateDirectory(dir);
            string fileName = $"screenshot-{DateTime.Now:yyyyMMdd-HHmmss}.png";
            string path = Path.Combine(dir, fileName);
            await File.WriteAllBytesAsync(path, png).ConfigureAwait(false);
            RaiseLog($"[Screenshot] Saved to PC: {path}");

            try { await _clipboardEngine.PushImagePngToBothAsync(png, fileName).ConfigureAwait(false); }
            catch (Exception ex) { RaiseLog($"[Screenshot] Clipboard copy skipped: {ex.Message}"); }

            if (_hid is { } hid)
            {
                await SafeHidAsync(() => hid.PressButtonsTogetherAsync([IndigoButtonKind.PowerLock, IndigoButtonKind.VolumeUp], holdMs: 70, _lifetimeCts.Token)).ConfigureAwait(false);
                RaiseLog("[Screenshot] Hardware combo sent (Power + VolumeUp).");
            }
            return path;
        }
        catch (Exception ex)
        {
            RaiseLog($"[Screenshot] Failed: {ex.Message}");
            return null;
        }
        finally
        {
            _isScreenshotInProgress = false;
            Volatile.Write(ref _screenshotGate, 0);
            RaiseStateChanged();
        }
    }

    public event Action? StateChanged;
    public event Action? PreferencesChanged;
    public event Action<string?>? NotificationActivationRequested;
    public event Action<(uint Width, uint Height)>? VideoSizeChanged;
    public event Action<EnvironmentReport>? EnvironmentChecked;
    public event Action<string, InfoBarSeverityKind>? BannerNotification;

    public sealed record UsbOnboardingPrompts(
        Func<string, CancellationToken, Task<bool>> ConfirmResetAsync,
        Func<string, string, CancellationToken, Task<(string? Pin, bool NoPin)>> PromptPinAsync,
        Func<TailscaleStatusSnapshot, CancellationToken, Task<TailscaleSetupResult>> PromptTailscaleAsync,
        Func<string, string, CancellationToken, Task<bool>> PromptActionRetryAsync);

    public enum InfoBarSeverityKind
    {
        Info,
        Success,
        Warning,
        Error
    }

    public Task StartAsync(UsbOnboardingPrompts prompts)
    {
        _usbPrompts = prompts;
        _sessionLog.StartSession($"--- Session started {DateTime.Now:yyyy-MM-dd HH:mm:ss} ---");
        RefreshSavedDevices();

        // Pause background ANCS auto-connect until RunStartupAndUsbLoopAsync checks USB first,
        // preventing premature wireless/ANCS connect when opening the app with USB attached.
        _winNotifier.EnsureRegistered();
        _notifications.SetAutoConnectPaused(true);
        _ = _notifications.StartAsync();
        _ = RefreshTailscaleSafeAsync();
        _usbWatcherTask = Task.Run(() => RunStartupAndUsbLoopAsync(_lifetimeCts.Token));
        return Task.CompletedTask;
    }

    public async Task<TailscaleStatusSnapshot> RefreshTailscaleAsync()
    {
        var snap = await _tailscale.RefreshStatusAsync(_lifetimeCts.Token).ConfigureAwait(false);
        ApplyTailscaleSnapshot(snap);
        return snap;
    }

    private async Task RefreshTailscaleSafeAsync()
    {
        try
        {
            await RefreshTailscaleAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            RaiseLog($"[Tailscale] Status refresh failed: {ex.Message}");
        }
    }

    public async Task<TailscaleStatusSnapshot> LoginTailscaleAsync(bool forceReauth, Action<string>? onStatus = null)
    {
        var snap = await _tailscale.LoginAsync(forceReauth, onStatus, _lifetimeCts.Token).ConfigureAwait(false);
        ApplyTailscaleSnapshot(snap);
        RaiseLog($"[Tailscale] Auth state: {snap.BackendState} ({snap.AccountLabel ?? "none"})");
        return snap;
    }

    public async Task<TailscaleStatusSnapshot> LogoutTailscaleAsync()
    {
        var snap = await _tailscale.LogoutAsync(_lifetimeCts.Token).ConfigureAwait(false);
        ApplyTailscaleSnapshot(snap);
        RaiseLog("[Tailscale] Logged out.");
        return snap;
    }

    public void UpdateTailscaleSettings(bool enabled, bool preferOverLan, string? tailscaleIp)
    {
        string? cleaned = string.IsNullOrWhiteSpace(tailscaleIp) ? null : tailscaleIp.Trim();
        _preferences.Update(p => p with
        {
            TailscaleEnabled = enabled,
            PreferTailscaleOverLan = preferOverLan,
            DefaultTailscaleIp = cleaned
        });

        if (cleaned is not null)
        {
            foreach (var dev in _vault.ListDevices())
            {
                _vault.UpdateTailscaleEndpoint(dev.Udid, cleaned, preferOverLan);
            }
            RefreshSavedDevices();
        }
        RaisePreferencesChanged();
        RaiseStateChanged();
    }

    public void UpdateAutomationSettings(
        bool autoForwardAudio,
        bool autoDimScreen,
        bool autoLockOnStop,
        bool forwardNotificationsToWindows,
        int volumePercent)
    {
        int clampedVol = Math.Clamp(volumePercent, 0, 100);
        _preferences.Update(p => p with
        {
            AutoForwardAudioOnConnect = autoForwardAudio,
            AutoDimScreenOnConnect = autoDimScreen,
            AutoLockScreenOnStop = autoLockOnStop,
            ForwardNotificationsToWindows = forwardNotificationsToWindows,
            PcAudioVolumePercent = clampedVol
        });
        if (!forwardNotificationsToWindows)
        {
            _winNotifier.ClearDelivered();
        }
        _audioPresenter.VolumePercent = clampedVol;
        RaisePreferencesChanged();
        RaiseStateChanged();
    }

    public Task ToggleAudioForwardAsync()
    {
        if (_session is null || _displaySession is null)
        {
            return Task.CompletedTask;
        }

        if (_isAudioForwardedToPc)
        {
            UnforwardAudio();
        }
        else
        {
            StartAudioForwardingAsync(_preferences.Current);
        }

        RaiseStateChanged();
        return Task.CompletedTask;
    }

    public async Task ToggleScreenDimAsync()
    {
        if (_hid is not { } hid)
        {
            return;
        }

        try
        {
            if (hid.IsScreenDimmed)
            {
                if (await hid.UndimScreenAsync(ct: _lifetimeCts.Token).ConfigureAwait(false))
                {
                    RaiseLog("[HID] Restored iPhone screen brightness (undimmed).");
                }
            }
            else
            {
                if (await hid.DimScreenAsync(ct: _lifetimeCts.Token).ConfigureAwait(false))
                {
                    RaiseLog("[HID] Dimmed iPhone screen.");
                }
            }
        }
        catch (Exception ex)
        {
            RaiseLog($"[HID] Screen dim toggle failed: {ex.Message}");
        }

        RaiseStateChanged();
    }

    private void StartAudioForwardingAsync(AppPreferencesData prefs)
    {
        if (_displaySession is null || !_displaySession.IsAudioStreamActive)
        {
            RaiseLog($"[Audio] CoreDevice audio stream unavailable: {_displaySession?.AudioStartupError ?? "inactive"}");
            return;
        }

        if (_isAudioForwardedToPc && _audioPresenter.IsActive)
        {
            return;
        }

        _audioPresenter.VolumePercent = Math.Clamp(prefs.PcAudioVolumePercent, 0, 100);
        _audioPresenter.Muted = false;

        if (!_audioPresenter.Start())
        {
            RaiseLog($"[Audio] Failed to start PC audio output: {_audioPresenter.LastError ?? "unknown"}");
            _isAudioForwardedToPc = false;
            return;
        }

        _isAudioForwardedToPc = true;
        RaiseLog("[Audio] Forwarding iPhone audio -> PC (48 kHz AAC-ELD).");
    }

    private void UnforwardAudio()
    {
        bool wasForwarded = _isAudioForwardedToPc;
        _isAudioForwardedToPc = false;
        _audioPresenter.Stop();

        if (wasForwarded)
        {
            RaiseLog("[Audio] Stopped PC audio forwarding.");
        }
    }

    private void ApplyTailscaleSnapshot(TailscaleStatusSnapshot snap)
    {
        _tailscaleStatus = snap;
        RunOnUi(() =>
        {
            if (!TailscalePeers.SequenceEqual(snap.Peers))
            {
                TailscalePeers.Clear();
                foreach (var peer in snap.Peers)
                {
                    TailscalePeers.Add(peer);
                }
            }
            RaiseStateChanged();
        });
    }

    public async Task<EnvironmentReport> RefreshEnvironmentAsync()
    {
        var report = await EnvironmentDiagnostics.ProbeAsync(_lifetimeCts.Token).ConfigureAwait(false);
        RunOnUi(() => EnvironmentChecked?.Invoke(report));
        return report;
    }

    public void RefreshSavedDevices()
    {
        var active = CurrentDevice;
        var list = _vault.ListDevices().Select(r => SavedDeviceItem.FromRecord(r, active)).ToList();
        RunOnUi(() =>
        {
            SavedDevices.Clear();
            foreach (var item in list)
            {
                SavedDevices.Add(item);
            }
        });
    }

    public async Task ConnectWifiManualAsync(string udid, bool forceTailscaleOverride = false)
    {
        var rec = _vault.LoadDevice(udid);
        if (rec is null)
        {
            RaiseBanner("Device record not found. Connect via USB first.", InfoBarSeverityKind.Warning);
            return;
        }

        await ConnectWifiRecordAsync(rec, cancelActiveUsb: false, forceTailscaleOverride).ConfigureAwait(false);
    }

    public async Task DisconnectAsync()
    {
        CancelInFlightConnect();
        CancelInFlightUsbFlow(resetDeclinedFlag: true);
        _notifications.SetAutoConnectPaused(false);

        bool acquired = await _transitionLock.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        try
        {
            if (acquired)
            {
                await TeardownActiveSessionLocked(allowAutoLock: true, fastShutdown: false).ConfigureAwait(false);
                if (!_isShuttingDown)
                {
                    RefreshSavedDevices();
                    SetLocalStatus(ConnectionPhase.Idle, string.Empty, 0);
                }
            }
            else
            {
                RaiseLog("[Session] Disconnect skipped hardware teardown: another transition is still running.");
            }
        }
        finally
        {
            if (acquired)
            {
                _transitionLock.Release();
            }
        }
    }

    public async Task ResumeMirrorAsync()
    {
        if (_isShuttingDown || _session is not null)
        {
            return;
        }

        var saved = _vault.ListDevices().FirstOrDefault(d => d.RemotePairingIdentity is not null);
        if (saved is null)
        {
            return;
        }

        _notifications.SetAutoConnectPaused(false);
        try
        {
            await ConnectWifiRecordAsync(saved, cancelActiveUsb: false).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RaiseLog($"[Session] Resume mirror failed: {ex.Message}");
        }
    }

    public async Task PauseMirrorForMinimizeAsync()
    {
        if (_isShuttingDown || Volatile.Read(ref _session) is null || _isMirrorPaused)
        {
            return;
        }
        if (!await _transitionLock.WaitAsync(TimeSpan.FromMilliseconds(1500)).ConfigureAwait(false))
        {
            return;
        }
        try
        {
            if (_isShuttingDown || _isMirrorPaused || Volatile.Read(ref _session) is null)
            {
                return;
            }
            _isMirrorPaused = true;
            _resumeAudioAfterMirrorPause = _isAudioForwardedToPc;
            _hasFirstVideoFrame = false;

            UnforwardAudio();

            var displaySession = Interlocked.Exchange(ref _displaySession, null);
            if (displaySession is not null)
            {
                displaySession.AccessUnitReceived -= OnVideoAccessUnitReceived;
                displaySession.AudioAccessUnitReceived -= OnAudioAccessUnitReceived;
                try { await displaySession.DisposeAsync().ConfigureAwait(false); } catch { }
            }
            _presenter.ResetStream(preservePrivacyBlur: true);
            RaiseLog("[Session] Window minimized: paused mirror and audio to save battery.");
            RaiseStateChanged();
        }
        finally
        {
            _transitionLock.Release();
        }
    }

    public async Task ResumeMirrorFromMinimizeAsync()
    {
        if (_isShuttingDown || !_isMirrorPaused)
        {
            return;
        }
        if (!await _transitionLock.WaitAsync(TimeSpan.FromMilliseconds(1500)).ConfigureAwait(false))
        {
            return;
        }
        try
        {
            if (_isShuttingDown || !_isMirrorPaused)
            {
                return;
            }
            var session = Volatile.Read(ref _session);
            if (session is null)
            {
                _isMirrorPaused = false;
                _resumeAudioAfterMirrorPause = false;
                return;
            }
            if (Volatile.Read(ref _displaySession) is not null)
            {
                _isMirrorPaused = false;
                return;
            }

            try
            {
                using var restartCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
                restartCts.CancelAfter(TimeSpan.FromSeconds(6));
                var fresh = await DisplayMediaStreamSession.StartAsync(session, enableAudio: true, restartCts.Token).ConfigureAwait(false);
                if (_isShuttingDown || !ReferenceEquals(Volatile.Read(ref _session), session))
                {
                    try { await fresh.DisposeAsync().ConfigureAwait(false); } catch { }
                    return;
                }
                _displaySession = fresh;
                _isMirrorPaused = false;
                _presenter.SuppressExternalLockTransitions(suppressDetectMs: 1200);
                _audioPresenter.ResetStreamBuffer();
                AttachDisplaySessionEvents(fresh);
                if (fresh.AudioStartupError is { } audioErr)
                {
                    RaiseLog($"[Audio] CoreDevice audio stream unavailable: {audioErr}");
                }
                _ = Task.Run(() => RunDisplayLockMonitorLoopAsync(fresh, _lifetimeCts.Token));
                if (_resumeAudioAfterMirrorPause)
                {
                    _resumeAudioAfterMirrorPause = false;
                    StartAudioForwardingAsync(_preferences.Current);
                }
                RaiseLog("[Session] Window restored: resumed mirror.");
                RaiseStateChanged();
                await fresh.RequestKeyframeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _isMirrorPaused = false;
                RaiseLog($"[Session] Resume mirror from minimize failed: {ex.Message}");
                RaiseStateChanged();
            }
        }
        finally
        {
            _transitionLock.Release();
        }
    }

    private async Task<bool> TryReconnectDisplayStreamAsync(DisplayMediaStreamSession? faulted = null)
    {
        if (_isShuttingDown || _isMirrorPaused)
        {
            return false;
        }

        var session = Volatile.Read(ref _session);
        if (session is null)
        {
            return false;
        }

        if (!await _transitionLock.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false))
        {
            return false;
        }

        try
        {
            if (_isShuttingDown || _isMirrorPaused || !ReferenceEquals(Volatile.Read(ref _session), session))
            {
                return false;
            }

            // Retry loops can overlap; when a specific faulted stream is named, only tear down
            // if that stream is still the live one (another retry may already have replaced it).
            DisplayMediaStreamSession? expected;
            if (faulted is not null)
            {
                var current = Volatile.Read(ref _displaySession);
                if (current is not null && !ReferenceEquals(current, faulted))
                {
                    return false;
                }
                expected = Interlocked.Exchange(ref _displaySession, null);
            }
            else
            {
                expected = Interlocked.Exchange(ref _displaySession, null);
            }
            if (expected is not null)
            {
                expected.AccessUnitReceived -= OnVideoAccessUnitReceived;
                expected.AudioAccessUnitReceived -= OnAudioAccessUnitReceived;
                try { await expected.DisposeAsync().ConfigureAwait(false); } catch { }
            }

            _hasFirstVideoFrame = false;
            _presenter.ResetStream(preservePrivacyBlur: true);
            RaiseStateChanged();

            using var restartCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
            restartCts.CancelAfter(TimeSpan.FromSeconds(6));
            var fresh = await DisplayMediaStreamSession.StartAsync(session, enableAudio: true, restartCts.Token).ConfigureAwait(false);
            if (_isShuttingDown || !ReferenceEquals(Volatile.Read(ref _session), session))
            {
                try { await fresh.DisposeAsync().ConfigureAwait(false); } catch { }
                return false;
            }

            _displaySession = fresh;
            if (ReferenceEquals(Volatile.Read(ref _latestFaultedDisplay), faulted))
            {
                Volatile.Write(ref _latestFaultedDisplay, null);
            }
            _audioPresenter.ResetStreamBuffer();
            AttachDisplaySessionEvents(fresh);
            if (fresh.AudioStartupError is { } audioErr)
            {
                RaiseLog($"[Audio] CoreDevice audio stream unavailable: {audioErr}");
            }
            _ = Task.Run(() => RunDisplayLockMonitorLoopAsync(fresh, _lifetimeCts.Token));
            RaiseStateChanged();
            await fresh.RequestKeyframeAsync().ConfigureAwait(false);
            RaiseLog("[Display] Screen stream restarted; requested a fresh keyframe.");
            return true;
        }
        catch (Exception ex)
        {
            RaiseLog($"[Display] Screen stream restart failed: {ex.Message}");
            return false;
        }
        finally
        {
            _transitionLock.Release();
        }
    }

    public Task PrepareShutdownAsync(bool fastShutdown = true)
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0)
        {
            return Task.CompletedTask;
        }
        return RunShutdownCoreAsync(fastShutdown);
    }

    public void ShutdownSynchronouslyOnExit(int timeoutMs = 2400)
    {
        _isShuttingDown = true;
        try { _preferences.Flush(); } catch { }
        if (Volatile.Read(ref _shutdownStarted) != 0)
        {
            return;
        }
        try
        {
            Task.Run(() => PrepareShutdownAsync(fastShutdown: true)).Wait(Math.Max(300, timeoutMs));
        }
        catch
        {
        }
    }

    private async Task RunShutdownCoreAsync(bool fastShutdown)
    {
        _isShuttingDown = true;
        CancelInFlightConnect();
        CancelInFlightUsbFlow(resetDeclinedFlag: true);
        try { _lifetimeCts.Cancel(); } catch { }

        bool acquired = false;
        try
        {
            acquired = await _transitionLock.WaitAsync(TimeSpan.FromMilliseconds(650)).ConfigureAwait(false);
        }
        catch
        {
        }

        try
        {
            if (acquired)
            {
                await TeardownActiveSessionLocked(allowAutoLock: true, fastShutdown: fastShutdown).ConfigureAwait(false);
            }
            else
            {
                await ExecuteSnapshotHardwareTeardownAsync(allowAutoLock: true, fastShutdown: true).ConfigureAwait(false);
            }
        }
        finally
        {
            if (acquired)
            {
                try { _transitionLock.Release(); } catch { }
            }
        }

        try
        {
            using var postCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(700));
            if (_usbWatcherTask is not null)
            {
                await Task.WhenAny(_usbWatcherTask, Task.Delay(200, postCts.Token)).ConfigureAwait(false);
            }
            await Task.WhenAny(_clipboardEngine.DisposeAsync().AsTask(), Task.Delay(250, postCts.Token)).ConfigureAwait(false);
            await Task.WhenAny(_notifications.DisposeAsync().AsTask(), Task.Delay(350, postCts.Token)).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    public async Task RequestKeyframeAsync()
    {
        if (_displaySession is { } d)
        {
            await d.RequestKeyframeAsync().ConfigureAwait(false);
        }
    }

    public async Task RotateAsync(RotationDirection dir)
    {
        bool wasLandscape = IsLandscape || _currentRotationDegrees is 90 or 270;
        OrientationState? deviceState = null;

        if (_orientation is { } ori)
        {
            try
            {
                deviceState = await ori.RotateAsync(dir, _lifetimeCts.Token).ConfigureAwait(false);
                if (deviceState.IsLocked)
                {
                    RaiseBanner("iPhone Portrait Orientation Lock is ON — rotating mirror view only.", InfoBarSeverityKind.Warning);
                }
            }
            catch (Exception ex)
            {
                RaiseLog($"[Orientation] Device control notice: {ex.Message}");
            }
        }

        string? devOrient = deviceState is null
            ? null
            : (deviceState.Orientation.ToLowerInvariant() is "faceup" or "facedown"
                ? deviceState.NonFlatOrientation.ToLowerInvariant()
                : deviceState.Orientation.ToLowerInvariant());

        int deviceReportedDeg = devOrient switch
        {
            "landscapeleft" => 270,
            "landscaperight" => 90,
            "portraitupsidedown" => 180,
            _ => 0
        };

        var rawSize = _presenter.CurrentVideoSize;
        bool streamIsNaturallyLandscape = _presenter.ManualRotationDegrees == 0 && rawSize.Width > rawSize.Height;

        int nextViewerRot;
        int nextHidRot;
        if (deviceReportedDeg != 0 && !streamIsNaturallyLandscape)
        {
            // iPhone entered landscape internally (or awaits keyframe): match HID & viewer unless video resized already.
            nextViewerRot = deviceReportedDeg;
            nextHidRot = deviceReportedDeg;
        }
        else if (deviceReportedDeg == 0 && streamIsNaturallyLandscape)
        {
            // Video frame itself arrived wider than tall; toggle portrait/landscape fallback view.
            nextViewerRot = wasLandscape ? 90 : 0;
            nextHidRot = nextViewerRot == 90 ? 0 : 270;
        }
        else
        {
            // Typical CoreDevice iOS behavior when stationary: toggle 0° Portrait <-> 270° Landscape.
            nextViewerRot = wasLandscape ? 0 : (dir == RotationDirection.Right ? 270 : 90);
            nextHidRot = nextViewerRot;
        }

        _currentRotationDegrees = nextHidRot;
        _presenter.SetManualRotationDegrees(nextViewerRot);

        if (_displaySession is { } disp)
        {
            try { await disp.RequestKeyframeAsync().ConfigureAwait(false); } catch { }
        }

        RaiseLog($"[Orientation] Rotated {dir} -> viewer={nextViewerRot}° hid={nextHidRot}° (device={deviceState?.Orientation ?? "n/a"}, locked={deviceState?.IsLocked ?? false})");
        RaiseStateChanged();
    }

    public void AttachClipboardWindowHandle(nint hwnd) => _clipboardBridge.AttachWindowHandle(hwnd);

    public void DetachClipboardWindowHandle() => _clipboardBridge.DetachWindowHandle();

    public void NotifyClipboardUpdatedFromWindowHook() => _clipboardBridge.NotifyWindowClipboardUpdate();

    public Task SendTouchNormalizedAsync(bool touching, double normX, double normY, bool isMove = false)
    {
        if (_hid is null || IsIphoneLocked || IsUnlocking)
        {
            return Task.CompletedTask;
        }

        if (touching && _presenter.IsPrivacyBlurred && !IsIphoneLocked)
        {
            _presenter.SetPrivacyBlur(false);
            RaiseStateChanged();
        }
        // Every touch event bumps the move generation so any still-queued intermediate move
        // samples short-circuit instantly. That keeps down/up latency tiny: a delayed up is
        // what makes a quick tap register as a long press on iOS.
        long moveSeq = Interlocked.Increment(ref _pendingTouchMoveSeq);
        var (ix, iy) = HidController.MapNormalizedToIos(normX, normY, _currentRotationDegrees);
        Func<Task> work = () =>
        {
            if (isMove && moveSeq != Volatile.Read(ref _pendingTouchMoveSeq))
            {
                return Task.CompletedTask;
            }
            if (_hid is not { } hid)
            {
                return Task.CompletedTask;
            }
            _lastTouchX = ix;
            _lastTouchY = iy;
            return hid.SendTouchAsync(touching, ix, iy, _lifetimeCts.Token, isMove);
        };
        // Moves are positional samples: drop them when the worker queue is saturated instead of
        // growing a backlog. Down/up must always be delivered, so they wait for room.
        return isMove ? TryEnqueueHidAsync(work) : EnqueueHidAsync(work);
    }

    public Task SwipeNormalizedAsync(double x1, double y1, double x2, double y2)
    {
        if (_hid is null)
        {
            return Task.CompletedTask;
        }

        var p1 = HidController.MapNormalizedToIos(x1, y1, _currentRotationDegrees);
        var p2 = HidController.MapNormalizedToIos(x2, y2, _currentRotationDegrees);
        return EnqueueHidAsync(() =>
        {
            if (_hid is not { } hid)
            {
                return Task.CompletedTask;
            }
            _lastTouchX = p2.X;
            _lastTouchY = p2.Y;
            return hid.SwipeAsync(
                p1.X,
                p1.Y,
                p2.X,
                p2.Y,
                steps: 8,
                stepDelayMs: 12,
                _lifetimeCts.Token,
                pauseBeforeReleaseMs: 55);
        });
    }

    public Task ExecuteScrollCommandAsync(ScrollStepCommand cmd)
    {
        if (_hid is null || IsIphoneLocked || IsUnlocking || cmd.Kind == ScrollActionKind.None)
        {
            return Task.CompletedTask;
        }

        // Horizontal commands carry the drag travel in FromY/ToY and the cross-axis anchor in
        // AnchorX, so the axes are swapped before mapping into iOS device space.
        var pFrom = cmd.Horizontal
            ? HidController.MapNormalizedToIos(cmd.FromY, cmd.AnchorX, _currentRotationDegrees)
            : HidController.MapNormalizedToIos(cmd.AnchorX, cmd.FromY, _currentRotationDegrees);
        var pTo = cmd.Horizontal
            ? HidController.MapNormalizedToIos(cmd.ToY, cmd.AnchorX, _currentRotationDegrees)
            : HidController.MapNormalizedToIos(cmd.AnchorX, cmd.ToY, _currentRotationDegrees);
        // Every scroll command bumps the generation: a queued Move from an earlier gesture or
        // before a runway reset / release is stale and must not inject a stray drag (ghost scroll).
        long moveSeq = Interlocked.Increment(ref _pendingTouchMoveSeq);
        bool isPureMove = cmd.Kind == ScrollActionKind.Move;

        return EnqueueHidAsync(async () =>
        {
            if (isPureMove && moveSeq != Volatile.Read(ref _pendingTouchMoveSeq))
            {
                return;
            }
            // A stale runway reset must not tear down a newer gesture's contact.
            if (cmd.Kind == ScrollActionKind.ResetRunwayAndMove && moveSeq != Volatile.Read(ref _pendingTouchMoveSeq))
            {
                return;
            }
            if (_hid is not { } hid)
            {
                return;
            }
            _lastTouchX = pTo.X;
            _lastTouchY = pTo.Y;
            var ct = _lifetimeCts.Token;

            switch (cmd.Kind)
            {
                case ScrollActionKind.BeginAndMove:
                    await hid.SendTouchAsync(true, pFrom.X, pFrom.Y, ct, isMove: true).ConfigureAwait(false);
                    await Task.Delay(8, ct).ConfigureAwait(false);
                    await hid.SendTouchAsync(true, pTo.X, pTo.Y, ct, isMove: true).ConfigureAwait(false);
                    break;

                case ScrollActionKind.Move:
                    await hid.SendTouchAsync(true, pTo.X, pTo.Y, ct, isMove: true).ConfigureAwait(false);
                    break;

                case ScrollActionKind.ResetRunwayAndMove:
                    await hid.SendTouchAsync(true, pFrom.X, pFrom.Y, ct, isMove: true).ConfigureAwait(false);
                    await Task.Delay(18, ct).ConfigureAwait(false);
                    await hid.SendTouchAsync(true, pFrom.X, pFrom.Y, ct, isMove: true).ConfigureAwait(false);
                    await Task.Delay(16, ct).ConfigureAwait(false);
                    await hid.SendTouchAsync(false, pFrom.X, pFrom.Y, ct).ConfigureAwait(false);
                    await Task.Delay(14, ct).ConfigureAwait(false);
                    var pAnchor = cmd.Horizontal
                        ? HidController.MapNormalizedToIos(TrackpadScrollPlanner.RunwayAnchorY, cmd.AnchorX, _currentRotationDegrees)
                        : HidController.MapNormalizedToIos(cmd.AnchorX, TrackpadScrollPlanner.RunwayAnchorY, _currentRotationDegrees);
                    await hid.SendTouchAsync(true, pAnchor.X, pAnchor.Y, ct, isMove: true).ConfigureAwait(false);
                    await Task.Delay(8, ct).ConfigureAwait(false);
                    await hid.SendTouchAsync(true, pTo.X, pTo.Y, ct, isMove: true).ConfigureAwait(false);
                    break;

                case ScrollActionKind.BrakeAndRelease:
                    // Hold the contact stationary briefly before lifting so iOS reads zero release
                    // velocity. Lifting mid-motion triggered an inertial fling that felt "fast" and
                    // overshot lists on every touchpad gesture.
                    await hid.SendTouchAsync(true, pTo.X, pTo.Y, ct, isMove: true).ConfigureAwait(false);
                    await Task.Delay(16, ct).ConfigureAwait(false);
                    await hid.SendTouchAsync(true, pTo.X, pTo.Y, ct, isMove: true).ConfigureAwait(false);
                    await Task.Delay(16, ct).ConfigureAwait(false);
                    await hid.SendTouchAsync(false, pTo.X, pTo.Y, ct).ConfigureAwait(false);
                    break;
            }
        });
    }

    public Task GoHomeAsync()
    {
        if (_hid is null) return Task.CompletedTask;
        if (_presenter.IsPrivacyBlurred)
        {
            _presenter.SetPrivacyBlur(false);
            RaiseStateChanged();
        }
        return EnqueueHidAsync(() => _hid is { } h ? h.GoHomeAsync(_lifetimeCts.Token) : Task.CompletedTask);
    }

    public Task SwipeHomeAsync() =>
        _hid is not null
            ? EnqueueHidAsync(() => _hid is { } h ? h.SwipeHomeAsync(_currentRotationDegrees, _lifetimeCts.Token) : Task.CompletedTask)
            : Task.CompletedTask;

    public Task ReleaseAllKeyboardKeysAsync() =>
        _hid is not null
            ? EnqueueHidAsync(() => _hid is { } h ? h.ReleaseAllKeyboardKeysAsync(_lifetimeCts.Token) : Task.CompletedTask)
            : Task.CompletedTask;

    public Task ReleaseAllInputAsync(bool releaseTouch = true) =>
        _hid is not null
            ? EnqueueHidAsync(async () =>
            {
                if (_hid is not { } h)
                {
                    return;
                }
                if (releaseTouch)
                {
                    await h.SendTouchAsync(false, _lastTouchX, _lastTouchY, _lifetimeCts.Token).ConfigureAwait(false);
                }
                await h.ReleaseAllKeyboardKeysAsync(_lifetimeCts.Token).ConfigureAwait(false);
            })
            : Task.CompletedTask;

    public Task SwipeBackAsync() =>
        _hid is not null
            ? EnqueueHidAsync(() => _hid is { } h ? h.SwipeBackAsync(_currentRotationDegrees, _lifetimeCts.Token) : Task.CompletedTask)
            : Task.CompletedTask;

    public Task PressButtonAsync(IndigoButtonKind btn) =>
        _hid is not null
            ? EnqueueHidAsync(() => _hid is { } h ? h.PressButtonAsync(btn, holdMs: 60, _lifetimeCts.Token) : Task.CompletedTask)
            : Task.CompletedTask;

    /// <summary>
    /// Brings the app that produced an ANCS notification to the iPhone foreground via the
    /// CoreDevice appservice feature (iOS 17+). Returns false when the service or feature is
    /// unavailable so callers can fall back to just showing the window.
    /// </summary>
    public async Task<bool> LaunchAppOnIphoneAsync(string? bundleIdentifier)
    {
        if (_isShuttingDown || string.IsNullOrWhiteSpace(bundleIdentifier))
        {
            return false;
        }
        var session = Volatile.Read(ref _session);
        if (session is null)
        {
            return false;
        }

        try
        {
            using var launchCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
            launchCts.CancelAfter(TimeSpan.FromSeconds(6));
            RaiseLog($"[Launch] Opening {bundleIdentifier} on iPhone (service={AppServiceRsdServiceName}, feature={LaunchApplicationFeature})...");
            var client = await session.OpenCoreDeviceServiceAsync(AppServiceRsdServiceName, launchCts.Token)
                .ConfigureAwait(false);
            await using (client.ConfigureAwait(false))
            {
                var input = new Dictionary<string, PlistValue>(StringComparer.Ordinal)
                {
                    ["applicationSpecifier"] = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
                    {
                        ["bundleIdentifier"] = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
                        {
                            ["_0"] = PlistValue.String(bundleIdentifier)
                        })
                    }),
                    // Matches the CoreDevice codable shape: only the documented option keys are sent.
                    ["options"] = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
                    {
                        ["arguments"] = PlistValue.Array(),
                        ["environmentVariables"] = PlistValue.Dict(),
                        ["standardIOUsesPseudoterminals"] = PlistValue.Boolean(true),
                        ["startStopped"] = PlistValue.Boolean(false),
                        ["terminateExisting"] = PlistValue.Boolean(false),
                        ["user"] = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
                        {
                            ["active"] = PlistValue.Boolean(true),
                            ["shortName"] = PlistValue.String("mobile")
                        }),
                        // CoreDevice decodes this as a binary plist; zero-length data fails with
                        // "Cannot parse a NULL or zero-length data".
                        ["platformSpecificOptions"] = PlistValue.Data(PlistCodec.ToBinaryBytes(PlistValue.Dict()))
                    }),
                    ["standardIOIdentifiers"] = PlistValue.Dict()
                };

                await client.InvokeWithPlistAsync(LaunchApplicationFeature, input, launchCts.Token)
                    .ConfigureAwait(false);
                // Brief settle so the iPhone app has time to come to the foreground.
                try { await Task.Delay(250, launchCts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { }
            }
            RaiseLog($"[Launch] Opened {bundleIdentifier} on iPhone.");
            return true;
        }
        catch (Exception ex)
        {
            RaiseLog($"[Launch] Could not open {bundleIdentifier} on iPhone: {ex.Message}");
            return false;
        }
    }

    public Task SendKeyboardTapAsync(int virtualKey) => _hid is not null && HidController.TryMapVirtualKeyToHidUsage(virtualKey, out byte u)
        ? EnqueueHidAsync(() => _hid is { } h ? h.SendKeyboardTapAsync(u, ct: _lifetimeCts.Token) : Task.CompletedTask)
        : Task.CompletedTask;

    public Task TypeTextAsync(string text) =>
        _hid is not null && !string.IsNullOrEmpty(text)
            ? EnqueueHidAsync(() => _hid is { } h ? h.TypeTextAsync(text, _lifetimeCts.Token) : Task.CompletedTask)
            : Task.CompletedTask;

    public Task SendKeyboardKeyAsync(
        int virtualKey,
        bool down,
        bool ctrlPressed,
        bool shiftPressed,
        bool altPressed,
        bool cmdPressed)
    {
        if (_hid is null)
        {
            return Task.CompletedTask;
        }

        // Map Windows Ctrl (VK_CONTROL / VK_LCONTROL / VK_RCONTROL) onto iOS Command (KeyLeftGui)
        // so Windows shortcuts (Ctrl+C/V/X/A/Z) translate to native iOS Cmd+ shortcuts cleanly.
        bool isCtrlVk = virtualKey is 0x11 or 0xA2 or 0xA3;
        byte usage;
        if (isCtrlVk)
        {
            Volatile.Write(ref _isCtrlHeldOnPc, down);
            usage = HidController.KeyLeftGui;
        }
        else if (!HidController.TryMapVirtualKeyToHidUsage(virtualKey, out usage))
        {
            return Task.CompletedTask;
        }

        bool effectiveCmd = cmdPressed || ctrlPressed;
        if (effectiveCmd && down && virtualKey == 0x56)
        {
            var sessionSnap = Volatile.Read(ref _session);
            long pasteGen = Interlocked.Increment(ref _syntheticPasteGeneration);
            _syntheticPastes.NoteSyntheticPaste();
            _ = Task.Run(async () =>
            {
                using var pasteTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
                pasteTimeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    await _clipboardEngine.PushCurrentPcClipboardToIphoneAsync(pasteTimeoutCts.Token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!_lifetimeCts.IsCancellationRequested)
                {
                    RaiseLog("[Clipboard] Auto-paste skipped: upload still in progress after 5s. Press Ctrl+V once upload finishes.");
                    return;
                }
                catch (Exception ex)
                {
                    RaiseLog($"[Clipboard] Paste sync skipped: {ex.Message}");
                }
                if (_isShuttingDown ||
                    !ReferenceEquals(Volatile.Read(ref _session), sessionSnap) ||
                    Volatile.Read(ref _hid) is null ||
                    pasteGen != Volatile.Read(ref _syntheticPasteGeneration))
                {
                    return;
                }
                try
                {
                    await EnqueueHidAsync(async () =>
                    {
                        if (Volatile.Read(ref _hid) is not { } hid || pasteGen != Volatile.Read(ref _syntheticPasteGeneration)) return;
                        bool ownGuiDown = !Volatile.Read(ref _isCtrlHeldOnPc);
                        if (shiftPressed) await hid.SendKeyboardKeyAsync(HidController.KeyLeftShift, HidButtonState.Down, _lifetimeCts.Token).ConfigureAwait(false);
                        if (ownGuiDown) await hid.SendKeyboardKeyAsync(HidController.KeyLeftGui, HidButtonState.Down, _lifetimeCts.Token).ConfigureAwait(false);
                        if (altPressed) await hid.SendKeyboardKeyAsync(HidController.KeyLeftAlt, HidButtonState.Down, _lifetimeCts.Token).ConfigureAwait(false);
                        await hid.SendKeyboardKeyAsync(usage, HidButtonState.Down, _lifetimeCts.Token).ConfigureAwait(false);
                        await hid.SendKeyboardKeyAsync(usage, HidButtonState.Up, _lifetimeCts.Token).ConfigureAwait(false);
                        if (altPressed) await hid.SendKeyboardKeyAsync(HidController.KeyLeftAlt, HidButtonState.Up, _lifetimeCts.Token).ConfigureAwait(false);
                        if (ownGuiDown) await hid.SendKeyboardKeyAsync(HidController.KeyLeftGui, HidButtonState.Up, _lifetimeCts.Token).ConfigureAwait(false);
                        if (shiftPressed) await hid.SendKeyboardKeyAsync(HidController.KeyLeftShift, HidButtonState.Up, _lifetimeCts.Token).ConfigureAwait(false);
                    }).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    RaiseLog($"[Clipboard] Paste keystroke skipped: {ex.Message}");
                }
            }, _lifetimeCts.Token);
            return Task.CompletedTask;
        }
        if (!down && virtualKey == 0x56 && _syntheticPastes.TryConsumePhysicalKeyUp())
        {
            return Task.CompletedTask;
        }

        return EnqueueHidAsync(async () =>
        {
            if (_hid is not { } hid)
            {
                return;
            }

            HidButtonState st = down ? HidButtonState.Down : HidButtonState.Up;
            bool isModKey = virtualKey is 0x10 or 0xA0 or 0xA1 or 0x11 or 0xA2 or 0xA3 or 0x12 or 0xA4 or 0xA5 or 0x5B or 0x5C;
            if (!isModKey && down)
            {
                if (shiftPressed) await hid.SendKeyboardKeyAsync(HidController.KeyLeftShift, HidButtonState.Down, _lifetimeCts.Token).ConfigureAwait(false);
                if (effectiveCmd) await hid.SendKeyboardKeyAsync(HidController.KeyLeftGui, HidButtonState.Down, _lifetimeCts.Token).ConfigureAwait(false);
                if (altPressed) await hid.SendKeyboardKeyAsync(HidController.KeyLeftAlt, HidButtonState.Down, _lifetimeCts.Token).ConfigureAwait(false);
            }

            await hid.SendKeyboardKeyAsync(usage, st, _lifetimeCts.Token).ConfigureAwait(false);
        });
    }

    public Task PushCurrentPcClipboardAsync() => _clipboardEngine.PushCurrentPcClipboardToIphoneAsync();

    public void UpdateDevicePin(string udid, string? pin, bool noPin)
    {
        _vault.SaveDevicePin(udid, pin, noPin);
        RefreshSavedDevices();
        RaiseLog($"[Vault] Updated DPAPI PIN preference for {ShortUdid(udid)}.");
    }

    public async Task ForgetDeviceAsync(string udid)
    {
        var rec = _vault.LoadDevice(udid);
        string? btMac = rec?.BluetoothMac;
        string? devName = !string.IsNullOrWhiteSpace(rec?.DeviceName)
            ? rec.DeviceName
            : CurrentDevice?.Name;

        bool isActive = string.Equals(CurrentDevice?.Udid, udid, StringComparison.OrdinalIgnoreCase)
            || (_session is null && _phase is not ConnectionPhase.Idle and not ConnectionPhase.Error);
        if (isActive)
        {
            CancelInFlightUsbFlow(resetDeclinedFlag: true);
            await DisconnectAsync().ConfigureAwait(false);
        }

        _vault.DeleteDevice(udid);
        _notifications.SetAutoConnectPaused(false);
        _notifications.SetTargetDeviceHint(null, null);
        await _notifications.ForgetDeviceAsync(btMac, devName, _lifetimeCts.Token).ConfigureAwait(false);
        RefreshSavedDevices();
        RaiseLog($"[Vault] Forgot device {ShortUdid(udid)} (credentials, Bluetooth, and notifications cleared).");
        RaiseStateChanged();
    }

    private async Task RunStartupAndUsbLoopAsync(CancellationToken ct)
    {
        Task<EnvironmentReport> envTask = RefreshEnvironmentAsync();
        _ = NotifyStartupEnvironmentAsync(envTask, ct);

        bool initialUsbPresent = false;
        try
        {
            await using var initMux = await UsbmuxClient.ConnectAsync(ct: ct).ConfigureAwait(false);
            var devices = await initMux.ListDevicesAsync(ct).ConfigureAwait(false);
            var firstUsb = devices.FirstOrDefault(d =>
                d.ConnectionKind == UsbmuxConnectionKind.Usb && !string.IsNullOrWhiteSpace(d.Udid));
            if (firstUsb is not null)
            {
                initialUsbPresent = true;
                TriggerUsbAttached(firstUsb.DeviceId, firstUsb.Udid);
            }
        }
        catch
        {
        }

        if (!initialUsbPresent)
        {
            var firstSaved = _vault.ListDevices().FirstOrDefault(d => d.RemotePairingIdentity is not null);
            if (firstSaved is not null)
            {
                _notifications.SetTargetDeviceHint(firstSaved.BluetoothMac, firstSaved.DeviceName);
                _notifications.SetAutoConnectPaused(false);
                _ = Task.Run(() => TryStartupSavedWifiAsync(ct), ct);
            }
            else
            {
                _notifications.SetAutoConnectPaused(false);
            }
        }

        // Long-running non-blocking usbmuxd ListenAsync auto-reconnect loop so Attached/Detached
        // events are never missed while dialogs or USB setup retries are open.
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var mux = await UsbmuxClient.ConnectAsync(ct: ct).ConfigureAwait(false);
                RaiseLog("[USB] Listening for iPhone plug-in / unplug events...");

                await foreach (var ev in mux.ListenAsync(ct).ConfigureAwait(false))
                {
                    if (ev is UsbmuxListenEvent.Attached attached &&
                        attached.Device.ConnectionKind == UsbmuxConnectionKind.Usb &&
                        !string.IsNullOrWhiteSpace(attached.Device.Udid))
                    {
                        TriggerUsbAttached(attached.Device.DeviceId, attached.Device.Udid);
                    }
                    else if (ev is UsbmuxListenEvent.Detached detached)
                    {
                        TriggerUsbDetached(detached.DeviceId);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                RaiseLog($"[USB] usbmuxd offline ({ex.Message}); retrying in 4s...");
                await Task.Delay(4000, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task NotifyStartupEnvironmentAsync(Task<EnvironmentReport> envTask, CancellationToken ct)
    {
        try
        {
            EnvironmentReport env = await envTask.ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;

            if (!env.HevcAvailable)
            {
                RaiseBanner(
                    "HEVC decoder missing on this Windows PC. Install Microsoft 'HEVC Video Extensions' or ensure a supported GPU for iPhone screen mirroring.",
                    InfoBarSeverityKind.Warning);
            }

            if (!env.UsbmuxAvailable)
            {
                RaiseBanner(
                    "Apple Mobile Device Service (usbmuxd on 127.0.0.1:27015) is not running. Install Apple Devices / iTunes Driver to enable USB plug-in provisioning.",
                    InfoBarSeverityKind.Warning);
            }
        }
        catch
        {
        }
    }

    private async Task TryStartupSavedWifiAsync(CancellationToken ct)
    {
        var saved = _vault.ListDevices().FirstOrDefault(d => d.RemotePairingIdentity is not null);
        if (saved is not null && !ct.IsCancellationRequested && _session is null && _activeUsbDeviceId is null)
        {
            SetLocalStatus(ConnectionPhase.SearchingWifi, "Searching via Wi-Fi Lokal...", 5);
            await ConnectWifiRecordAsync(saved, cancelActiveUsb: false).ConfigureAwait(false);
        }
    }

    private void TriggerUsbAttached(uint deviceId, string udid)
    {
        CancellationTokenSource? staleCtsToCancel = null;
        CancellationTokenSource flowCts;
        Task flowTask;

        lock (_usbStateSync)
        {
            if (_usbDeclinedOnCurrentPlug &&
                string.Equals(_activeUsbUdid, udid, StringComparison.OrdinalIgnoreCase))
            {
                _activeUsbDeviceId = deviceId;
                return;
            }

            if (_usbFlowTask is { IsCompleted: false } &&
                string.Equals(_activeUsbUdid, udid, StringComparison.OrdinalIgnoreCase))
            {
                _activeUsbDeviceId = deviceId;
                return;
            }

            if (_activeUsbDeviceId == deviceId && _usbReadyForUnplugWifi)
            {
                return;
            }

            staleCtsToCancel = _usbFlowCts;
            flowCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
            _activeUsbDeviceId = deviceId;
            _activeUsbUdid = udid;
            _usbReadyForUnplugWifi = false;
            _usbDeclinedOnCurrentPlug = false;
            _usbFlowCts = flowCts;
            // Assign the task inside the lock so a concurrent duplicate attach sees it running.
            flowTask = Task.Run(() => RunUsbOnboardingWorkflowAsync(deviceId, udid, flowCts));
            _usbFlowTask = flowTask;
        }

        if (staleCtsToCancel is not null)
        {
            try { staleCtsToCancel.Cancel(); } catch { }
        }

        RaiseLog($"[USB] Attached {ShortUdid(udid)} (DeviceID={deviceId}).");
    }

    private void TriggerUsbDetached(uint detachedDeviceId)
    {
        string? unpluggedUdid;
        bool readyForWifi;
        bool declined;
        CancellationTokenSource? ctsToCancel;

        lock (_usbStateSync)
        {
            if (_activeUsbDeviceId != detachedDeviceId)
            {
                return;
            }

            unpluggedUdid = _activeUsbUdid;
            readyForWifi = _usbReadyForUnplugWifi;
            declined = _usbDeclinedOnCurrentPlug;
            ctsToCancel = _usbFlowCts;

            _activeUsbDeviceId = null;
            _activeUsbUdid = null;
            _usbReadyForUnplugWifi = false;
            _usbDeclinedOnCurrentPlug = false;
            _usbFlowCts = null;
        }

        if (readyForWifi)
        {
            RaiseLog($"[USB] Unplugged DeviceID={detachedDeviceId}. Switching to Wi-Fi...");
            _ = Task.Run(async () =>
            {
                try
                {
                    var retryResult = await HandleUsbDetachedAsync(unpluggedUdid).ConfigureAwait(false);
                    if (!retryResult && !_isShuttingDown)
                    {
                        RaiseLog("[USB] Post-unplug Wi-Fi handoff did not connect; leaving session idle.");
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    RaiseLog($"[USB] Post-unplug Wi-Fi handoff failed: {ex.Message}");
                    if (!_isShuttingDown)
                    {
                        SetLocalStatus(ConnectionPhase.Idle, string.Empty, 0);
                        RaiseBanner($"Could not reconnect over Wi-Fi after USB unplug: {ex.Message}", InfoBarSeverityKind.Warning);
                    }
                }
            }, _lifetimeCts.Token);
            return;
        }

        if (ctsToCancel is not null)
        {
            try { ctsToCancel.Cancel(); } catch { }
        }

        _notifications.SetAutoConnectPaused(false);
        if (!declined && _session is null && !_isShuttingDown)
        {
            const string abortedMsg = "USB disconnected during pairing setup. Plug your iPhone back into USB to restart from the beginning.";
            SetLocalStatus(ConnectionPhase.Error, abortedMsg, 0);
            RaiseBanner(abortedMsg, InfoBarSeverityKind.Warning);
        }
        RaiseLog($"[USB] Unplugged DeviceID={detachedDeviceId} before setup completed; pairing failed and will restart cleanly when reconnected.");
    }

    private void CancelInFlightUsbFlow(bool resetDeclinedFlag)
    {
        CancellationTokenSource? toCancel;
        lock (_usbStateSync)
        {
            toCancel = _usbFlowCts;
            _usbFlowCts = null;
            _usbReadyForUnplugWifi = false;
            if (resetDeclinedFlag)
            {
                _usbDeclinedOnCurrentPlug = false;
                _activeUsbDeviceId = null;
                _activeUsbUdid = null;
            }
        }
        if (toCancel is not null)
        {
            try { toCancel.Cancel(); } catch { }
        }
    }

    private async Task RunUsbOnboardingWorkflowAsync(uint initialUsbDeviceId, string udid, CancellationTokenSource flowCts)
    {
        CancellationToken flowToken = flowCts.Token;
        CancelInFlightConnect();
        _notifications.SetAutoConnectPaused(true);

        // Tear down any existing wireless session first before showing the Reset confirmation modal.
        try
        {
            await _transitionLock.WaitAsync(flowToken).ConfigureAwait(false);
            try
            {
                await TeardownActiveSessionLocked(allowAutoLock: false).ConfigureAwait(false);
            }
            finally
            {
                _transitionLock.Release();
            }
        }
        catch (OperationCanceledException)
        {
            _notifications.SetAutoConnectPaused(false);
            lock (_usbStateSync)
            {
                if (ReferenceEquals(_usbFlowCts, flowCts))
                {
                    _usbFlowCts = null;
                }
            }
            try { flowCts.Dispose(); } catch { }
            return;
        }
        catch (Exception ex)
        {
            _notifications.SetAutoConnectPaused(false);
            RaiseLog($"[USB Setup] Teardown before setup failed: {ex.Message}");
            lock (_usbStateSync)
            {
                if (ReferenceEquals(_usbFlowCts, flowCts))
                {
                    _usbFlowCts = null;
                }
            }
            try { flowCts.Dispose(); } catch { }
            return;
        }

        try
        {
            SetLocalStatus(ConnectionPhase.UsbDetected, "USB iPhone detected. Waiting for reset confirmation...", 5);

            bool confirmed = _usbPrompts is null ||
                await _usbPrompts.ConfirmResetAsync(udid, flowToken).ConfigureAwait(false);
            if (!confirmed)
            {
                lock (_usbStateSync)
                {
                    if (string.Equals(_activeUsbUdid, udid, StringComparison.OrdinalIgnoreCase))
                    {
                        _usbDeclinedOnCurrentPlug = true;
                    }
                }
                _notifications.SetAutoConnectPaused(false);
                SetLocalStatus(ConnectionPhase.Idle, string.Empty, 0);
                RaiseLog($"[USB] User declined reset & setup for {ShortUdid(udid)}.");
                return;
            }

            // Full reset across vault, notifications/BT old pairs, clipboard preview/history/inbox, and preferences.
            await ResetAllAppStateForUsbSetupAsync(flowToken).ConfigureAwait(false);

            string deviceName = "iPhone";
            string? bluetoothMac = null;

            // Step 1 loop: Lockdown Trust + Wi-Fi Sync + Developer Mode + RemotePairing + DDI/CoreDevice verification.
            while (!flowToken.IsCancellationRequested)
            {
                uint? currentUsbId = await ResolveActiveUsbDeviceIdAsync(udid, initialUsbDeviceId, flowToken).ConfigureAwait(false);
                if (currentUsbId is null)
                {
                    flowToken.ThrowIfCancellationRequested();
                    const string unpluggedMsg = "USB disconnected during pairing setup. Plug your iPhone back into USB to restart from the beginning.";
                    SetLocalStatus(ConnectionPhase.Error, unpluggedMsg, 0);
                    return;
                }

                UsbSetupStepException? stepFailure = null;
                Exception? unexpectedFailure = null;
                IphoneSession? usbSession = null;

                await _transitionLock.WaitAsync(flowToken).ConfigureAwait(false);
                try
                {
                    usbSession = await _orchestrator.ProvisionUsbAndConnectAsync(
                        currentUsbId.Value,
                        udid,
                        requestPinSetupAsync: null,
                        (pct, msg) => SetLocalStatus(_phase, msg, pct),
                        forceFreshRemotePairing: true,
                        flowToken).ConfigureAwait(false);

                    deviceName = usbSession.Device.Name;
                    bluetoothMac = usbSession.Device.BluetoothMac;
                    break;
                }
                catch (UsbSetupStepException stepEx)
                {
                    stepFailure = stepEx;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    unexpectedFailure = ex;
                }
                finally
                {
                    if (usbSession is not null)
                    {
                        try { await usbSession.DisposeAsync().ConfigureAwait(false); } catch { }
                    }
                    _transitionLock.Release();
                }

                // Always prompt Action/Retry OUTSIDE _transitionLock, and only if USB is still attached.
                if (flowToken.IsCancellationRequested ||
                    await ResolveActiveUsbDeviceIdAsync(udid, null, flowToken).ConfigureAwait(false) is null)
                {
                    flowToken.ThrowIfCancellationRequested();
                    return;
                }

                if (stepFailure is not null)
                {
                    RaiseLog($"[USB Setup Action] {stepFailure.ActionTitle}: {stepFailure.UserActionMessage}");
                    SetLocalStatus(ConnectionPhase.Error, stepFailure.UserActionMessage, 0);
                    bool retry = await PromptRetrySafeAsync(stepFailure.ActionTitle, stepFailure.UserActionMessage, flowToken)
                        .ConfigureAwait(false);
                    if (!retry)
                    {
                        AbortUsbSetupToIdle();
                        return;
                    }
                }
                else if (unexpectedFailure is not null)
                {
                    string msg = $"USB setup hit an unexpected error: {unexpectedFailure.Message}. Unlock your iPhone on USB and click Retry.";
                    RaiseLog($"[USB Error] {unexpectedFailure}");
                    SetLocalStatus(ConnectionPhase.Error, msg, 0);
                    bool retry = await PromptRetrySafeAsync("USB Setup Error", msg, flowToken).ConfigureAwait(false);
                    if (!retry)
                    {
                        AbortUsbSetupToIdle();
                        return;
                    }
                }
            }

            // Step 2: Fresh Auto-Unlock PIN entry.
            SetLocalStatus(ConnectionPhase.WaitingForPinSetup, "Enter iPhone passcode for Wi-Fi auto-unlock...", 92);
            (string? pin, bool noPin) = _usbPrompts is not null
                ? await _usbPrompts.PromptPinAsync(udid, deviceName, flowToken).ConfigureAwait(false)
                : (null, true);
            _vault.SaveDevicePin(udid, pin, noPin);
            RefreshSavedDevices();

            // Step 3: Optional Tailscale toggle right after PIN (only shown if Windows is logged in to Tailscale).
            TailscaleStatusSnapshot tsSnap = await RefreshTailscaleAsync().ConfigureAwait(false);
            if (tsSnap.IsLoggedIn && !flowToken.IsCancellationRequested && _usbPrompts is not null)
            {
                SetLocalStatus(ConnectionPhase.ProvisioningWifiAndDdi, "Configure Tailscale access...", 94);
                TailscaleSetupResult tsChoice = await _usbPrompts.PromptTailscaleAsync(tsSnap, flowToken)
                    .ConfigureAwait(false);
                if (tsChoice.Saved)
                {
                    UpdateTailscaleSettings(tsChoice.Enabled, tsChoice.PreferOverLan, tsChoice.SelectedIp);
                }
            }

            // Step 4: Fresh Windows Bluetooth / ANCS pairing loop (with Retry modal on failure).
            SetLocalStatus(ConnectionPhase.ProvisioningWifiAndDdi, "Resetting & pairing Bluetooth...", 96);
            await _notifications.ResetAndUnpairTargetsAsync(
                new[] { (bluetoothMac, (string?)deviceName) },
                clearHistory: false,
                statusMessage: null,
                ct: flowToken).ConfigureAwait(false);
            _notifications.SetTargetDeviceHint(bluetoothMac, deviceName, signalReconnect: false);

            while (!flowToken.IsCancellationRequested)
            {
                bool btReady = await _notifications.EnsureBluetoothPairedAsync(
                    bluetoothMac,
                    deviceName,
                    flowToken,
                    connectAfterPair: false).ConfigureAwait(false);
                if (btReady)
                {
                    break;
                }

                if (flowToken.IsCancellationRequested ||
                    await ResolveActiveUsbDeviceIdAsync(udid, null, flowToken).ConfigureAwait(false) is null)
                {
                    flowToken.ThrowIfCancellationRequested();
                    return;
                }

                string btInstructions =
                    $"Could not complete Bluetooth pairing for \"{deviceName}\".\n\n" +
                    "1. Ensure Bluetooth is turned ON on both this PC and your iPhone.\n" +
                    "2. If this PC already appears under iPhone Settings -> Bluetooth, tap (i) -> Forget This Device.\n" +
                    "3. Keep your iPhone unlocked and accept the Bluetooth 'Pair' confirmation.\n\n" +
                    "Then click Retry.";

                SetLocalStatus(ConnectionPhase.Error, "Bluetooth pairing action required.", 96);
                bool retryBt = await PromptRetrySafeAsync("Bluetooth Pairing Required", btInstructions, flowToken)
                    .ConfigureAwait(false);
                if (!retryBt)
                {
                    AbortUsbSetupToIdle();
                    return;
                }
                SetLocalStatus(ConnectionPhase.ProvisioningWifiAndDdi, "Retrying Bluetooth pairing...", 96);
            }

            RefreshSavedDevices();

            // Step 5: Setup verified! Verify USB is still attached before switching to WaitingForUsbUnplug.
            bool stillPlugged = !flowToken.IsCancellationRequested &&
                await ResolveActiveUsbDeviceIdAsync(udid, null, flowToken).ConfigureAwait(false) is not null;
            if (!stillPlugged)
            {
                flowToken.ThrowIfCancellationRequested();
                return;
            }

            lock (_usbStateSync)
            {
                if (_activeUsbDeviceId is null || !string.Equals(_activeUsbUdid, udid, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
                _usbReadyForUnplugWifi = true;
            }
            SetLocalStatus(
                ConnectionPhase.WaitingForUsbUnplug,
                $"Wi-Fi, PIN, & Bluetooth ready for {deviceName}. Unplug the USB cable now to activate Mirror, Audio, Notifications, and Clipboard.",
                100);
        }
        catch (OperationCanceledException)
        {
            _notifications.SetAutoConnectPaused(false);
        }
        catch (Exception ex)
        {
            _notifications.SetAutoConnectPaused(false);
            RaiseLog($"[USB Setup] Failed: {ex.Message}");
        }
        finally
        {
            lock (_usbStateSync)
            {
                if (ReferenceEquals(_usbFlowCts, flowCts))
                {
                    _usbFlowCts = null;
                }
            }
            try { flowCts.Dispose(); } catch { }
        }
    }

    private async Task ResetAllAppStateForUsbSetupAsync(CancellationToken ct)
    {
        var priorTargets = _vault.ListDevices()
            .Select(r => (r.BluetoothMac, r.DeviceName))
            .ToList();

        _vault.ClearAllDevices();
        _winNotifier.ClearDelivered();
        await _clipboardEngine.ResetStateAsync(allowUiDispatch: true).ConfigureAwait(false);

        AppPreferencesData defaults = _preferences.ResetToDefaults();
        _audioPresenter.VolumePercent = defaults.PcAudioVolumePercent;
        RaisePreferencesChanged();

        await _notifications.ResetAndUnpairTargetsAsync(
            priorTargets,
            clearHistory: true,
            statusMessage: "App data reset. Preparing iPhone USB setup...",
            ct: ct).ConfigureAwait(false);

        RunOnUi(() => DiagnosticLogs.Clear());
        RefreshSavedDevices();
        RaiseLog("[Setup] Reset saved devices, PINs, notifications, Bluetooth, clipboard cache, and preferences to defaults.");
        RaiseStateChanged();
    }

    private Task<bool> PromptRetrySafeAsync(string title, string message, CancellationToken ct) =>
        _usbPrompts is null || ct.IsCancellationRequested || _activeUsbDeviceId is null
            ? Task.FromResult(false)
            : _usbPrompts.PromptActionRetryAsync(title, message, ct);

    private void AbortUsbSetupToIdle()
    {
        _notifications.SetAutoConnectPaused(false);
        lock (_usbStateSync)
        {
            _usbReadyForUnplugWifi = false;
            if (_activeUsbDeviceId is not null)
            {
                _usbDeclinedOnCurrentPlug = true;
            }
        }
        RefreshSavedDevices();
        SetLocalStatus(ConnectionPhase.Idle, string.Empty, 0);
    }

    private async Task<uint?> ResolveActiveUsbDeviceIdAsync(string udid, uint? fallbackId, CancellationToken ct)
    {
        try
        {
            await using var mux = await UsbmuxClient.ConnectAsync(ct: ct).ConfigureAwait(false);
            var devices = await mux.ListDevicesAsync(ct).ConfigureAwait(false);
            var match = devices.FirstOrDefault(d =>
                d.ConnectionKind == UsbmuxConnectionKind.Usb &&
                string.Equals(d.Udid, udid, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                lock (_usbStateSync)
                {
                    _activeUsbDeviceId = match.DeviceId;
                }
                return match.DeviceId;
            }
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            lock (_usbStateSync)
            {
                return _activeUsbDeviceId ?? fallbackId;
            }
        }
    }

    private async Task<bool> HandleUsbDetachedAsync(string? udid)
    {
        if (_isShuttingDown || _lifetimeCts.IsCancellationRequested)
        {
            return false;
        }
        CancelInFlightConnect();
        await _transitionLock.WaitAsync(_lifetimeCts.Token).ConfigureAwait(false);
        try
        {
            await TeardownActiveSessionLocked(allowAutoLock: false).ConfigureAwait(false);
            _notifications.SetAutoConnectPaused(false);
            SetLocalStatus(ConnectionPhase.SearchingWifi, "USB unplugged. Activating wireless control...", 10);
        }
        finally
        {
            _transitionLock.Release();
        }

        if (string.IsNullOrWhiteSpace(udid))
        {
            return false;
        }

        var record = _vault.LoadDevice(udid);
        if (record is null || record.RemotePairingIdentity is null)
        {
            SetLocalStatus(ConnectionPhase.Idle, "USB unplugged before wireless pairing completed.", 0);
            return false;
        }

        // Allow iOS time to transition coredevice/remotepairingd listener onto Wi-Fi after unplug.
        try { await Task.Delay(1300, _lifetimeCts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return false; }

        await ConnectWifiRecordAsync(record, cancelActiveUsb: false, forceTailscaleOverride: false, maxAttempts: 2)
            .ConfigureAwait(false);
        return Volatile.Read(ref _session) is not null;
    }

    private async Task ConnectWifiRecordAsync(
        StoredDeviceRecord record,
        bool cancelActiveUsb,
        bool forceTailscaleOverride = false,
        int maxAttempts = 1)
    {
        if (cancelActiveUsb)
        {
            lock (_usbStateSync)
            {
                _activeUsbDeviceId = null;
                _usbReadyForUnplugWifi = false;
            }
        }

        // Single-flight: only start if no other connect attempt is live. Two overlapping attempts
        // (tray double-click, resume while reconnecting) tear down each other's session.
        if (Interlocked.CompareExchange(ref _connectInFlight, 1, 0) != 0)
        {
            RaiseLog("[Session] Connect skipped: another connect attempt is already running.");
            return;
        }

        CancellationTokenSource? attemptCts = null;
        bool lockTaken = false;
        try
        {
            CancelInFlightConnect();
            _notifications.SetAutoConnectPaused(false);
            attemptCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
            _connectAttemptCts = attemptCts;
            await _transitionLock.WaitAsync(_lifetimeCts.Token).ConfigureAwait(false);
            lockTaken = true;
            await TeardownActiveSessionLocked(allowAutoLock: false).ConfigureAwait(false);
            SetLocalStatus(ConnectionPhase.SearchingWifi, "Searching via Wi-Fi Lokal...", 5);

            if (_tailscaleStatus is null || !_tailscaleStatus.Peers.Any(p => p.IsIos && p.Online))
            {
                try
                {
                    using var tsCts = CancellationTokenSource.CreateLinkedTokenSource(attemptCts.Token);
                    tsCts.CancelAfter(TimeSpan.FromMilliseconds(2200));
                    var refreshed = await _tailscale.RefreshStatusAsync(tsCts.Token).ConfigureAwait(false);
                    ApplyTailscaleSnapshot(refreshed);
                }
                catch
                {
                }
            }

            var prefs = _preferences.Current;
            bool tsLoggedIn = _tailscaleStatus?.IsLoggedIn == true;
            string? livePeerIp = _tailscaleStatus?.Peers.FirstOrDefault(p => p.IsIos && p.Online)?.Ipv4;
            string? fallbackTsIp = livePeerIp
                ?? prefs.DefaultTailscaleIp
                ?? record.TailscaleIp;

            var wirelessOpts = new ConnectWirelessOptions(
                TailscaleEnabled: forceTailscaleOverride || prefs.TailscaleEnabled || tsLoggedIn,
                PreferTailscale: forceTailscaleOverride || prefs.PreferTailscaleOverLan,
                TailscaleOnly: forceTailscaleOverride,
                OverrideTailscaleIp: fallbackTsIp);

            IphoneSession? session = null;
            Exception? lastConnectEx = null;
            for (int attempt = 1; attempt <= Math.Max(1, maxAttempts); attempt++)
            {
                try
                {
                    using var connectTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(attemptCts.Token);
                    connectTimeoutCts.CancelAfter(TimeSpan.FromSeconds(24));

                    session = await _orchestrator.ConnectWifiAsync(
                        record,
                        wirelessOpts,
                        (pct, msg) => SetLocalStatus(_phase, msg, pct),
                        connectTimeoutCts.Token).ConfigureAwait(false);
                    break;
                }
                catch (OperationCanceledException) when (attemptCts.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (attempt < maxAttempts)
                {
                    lastConnectEx = ex;
                    RaiseLog($"[Wireless] Post-unplug attempt {attempt} missed ({ex.Message}); retrying in 1.4s...");
                    await Task.Delay(1400, attemptCts.Token).ConfigureAwait(false);
                }
            }

            if (session is null)
            {
                throw lastConnectEx ?? new TimeoutException("Could not connect to iPhone over Wi-Fi or Tailscale.");
            }

            attemptCts.Token.ThrowIfCancellationRequested();
            await AttachLiveServicesLocked(session, isWifiAutoUnlock: true, attemptCts.Token).ConfigureAwait(false);
            RefreshSavedDevices();

            string via = session.Device.Transport == ConnectionTransportKind.Tailscale ? "Tailscale" : "Wi-Fi Lokal";
            RaiseLog($"[Session] Connected over {via} ({session.Device.Name}).");
        }
        catch (OperationCanceledException) when (attemptCts?.IsCancellationRequested == true)
        {
        }
        catch (OperationCanceledException)
        {
            RefreshSavedDevices();
            SetLocalStatus(ConnectionPhase.Idle, string.Empty, 0);
            RaiseBanner("Could not connect: timed out searching for iPhone.", InfoBarSeverityKind.Warning);
            RaiseLog("[Wireless Timeout] Connect attempt timed out.");
        }
        catch (Exception ex)
        {
            RefreshSavedDevices();
            SetLocalStatus(ConnectionPhase.Idle, string.Empty, 0);
            RaiseBanner($"Could not connect: {ex.Message}", InfoBarSeverityKind.Warning);
            RaiseLog($"[Wireless Timeout/Error] {ex.Message}");
        }
        finally
        {
            if (attemptCts is not null && ReferenceEquals(_connectAttemptCts, attemptCts))
            {
                _connectAttemptCts = null;
            }
            attemptCts?.Dispose();
            Volatile.Write(ref _connectInFlight, 0);
            if (lockTaken)
            {
                _transitionLock.Release();
            }
        }
    }

    private async Task AttachLiveServicesLocked(IphoneSession session, bool isWifiAutoUnlock, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _hasFirstVideoFrame = false;
        _isExternallyLocked = false;
        _isUnlockInProgress = false;
        Interlocked.Exchange(ref _session, session);
        _presenter.ResetStream(preservePrivacyBlur: true);
        _presenter.SuppressExternalLockTransitions(suppressDetectMs: isWifiAutoUnlock ? 6500 : 1200);

        try
        {
            var hid = await HidController.ConnectAsync(session, ct).ConfigureAwait(false);
            Interlocked.Exchange(ref _hid, hid);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            RaiseLog($"[HID] Could not connect HID channels: {ex.Message}");
        }

        try
        {
            if (session.Rsd.TryGetService(OrientationServiceClient.RsdServiceName, out _))
            {
                _orientation = await OrientationServiceClient.CreateAsync(session, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            RaiseLog($"[Orientation] Service unavailable: {ex.Message}");
        }

        StoredDeviceRecord? pinRecord = isWifiAutoUnlock && _hid is not null
            ? _vault.LoadDevice(session.Device.Udid)
            : null;
        bool willAutoUnlock = pinRecord is not null && !pinRecord.NoPin && !string.IsNullOrWhiteSpace(pinRecord.Pin);

        _autoUnlockInProgress = willAutoUnlock;
        Interlocked.Exchange(ref _lastDisplayRecoveryRestartTickMs, 0);
        SetLocalStatus(_phase, willAutoUnlock ? "Unlocking iPhone..." : "Starting screen stream...", 90);
        try
        {
            _displaySession = await DisplayMediaStreamSession.StartAsync(session, enableAudio: true, ct).ConfigureAwait(false);
            Volatile.Write(ref _latestFaultedDisplay, null);
            var activeDisplay = _displaySession;
            AttachDisplaySessionEvents(activeDisplay);
            _ = Task.Run(() => RunDisplayLockMonitorLoopAsync(activeDisplay, _lifetimeCts.Token));
            if (_displaySession.AudioStartupError is { } audioErr)
            {
                RaiseLog($"[Audio] CoreDevice audio stream unavailable: {audioErr}");
            }
        }
        catch (Exception ex)
        {
            _hasFirstVideoFrame = true;
            _autoUnlockInProgress = false;
            _presenter.SetPrivacyBlur(false);
            RaiseLog($"[Display] Screen stream failed: {ex.Message}");
            RaiseBanner($"Screen stream unavailable (Developer Mode or DDI required): {ex.Message}", InfoBarSeverityKind.Warning);
        }

        if (willAutoUnlock && _hid is not null && pinRecord is not null)
        {
            try
            {
                await _hid.TryAutoUnlockWithPinAsync(pinRecord.Pin, pinRecord.NoPin, ct, RaiseLog).ConfigureAwait(false);
                RaiseLog("[AutoUnlock] Executed 1-shot PIN unlock sequence.");
                try { await Task.Delay(320, ct).ConfigureAwait(false); } catch (OperationCanceledException) { }
            }
            catch (Exception ex)
            {
                RaiseLog($"[AutoUnlock] Failed: {ex.Message}");
            }
            finally
            {
                _autoUnlockInProgress = false;
                _presenter.ResetExternalLockState();
                _presenter.SuppressExternalLockTransitions(suppressDetectMs: 900);
                if (!IsIphoneLocked)
                {
                    _presenter.SetPrivacyBlur(false);
                }
                RaiseStateChanged();
            }
        }
        else if (_displaySession is not null)
        {
            if (!_presenter.IsExternalBlackScreenLocked)
            {
                _presenter.SetPrivacyBlur(false);
            }
            RaiseStateChanged();
        }

        try
        {
            await _clipboardEngine.AttachAsync(session, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RaiseLog($"[Clipboard] Initial pasteboard attach failed ({ex.Message}); scheduling automatic retry...");
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(1200, _lifetimeCts.Token).ConfigureAwait(false);
                    if (ReferenceEquals(_session, session) && !_isShuttingDown)
                    {
                        await _clipboardEngine.AttachAsync(session, _lifetimeCts.Token).ConfigureAwait(false);
                        RaiseLog("[Clipboard] Pasteboard service attached on retry.");
                    }
                }
                catch (Exception retryEx)
                {
                    RaiseLog($"[Clipboard] Pasteboard service unavailable: {retryEx.Message}");
                }
            }, _lifetimeCts.Token);
        }

        if (session.Device.Transport == ConnectionTransportKind.Usb)
        {
            _notifications.SetTargetDeviceHint(session.Device.BluetoothMac, session.Device.Name, signalReconnect: false);
            _ = Task.Run(async () =>
            {
                try
                {
                    RaiseLog($"[BLE Pair] Checking Bluetooth & ANCS pairing for {session.Device.Name}...");
                    bool paired = await _notifications.EnsureBluetoothPairedAsync(
                        session.Device.BluetoothMac,
                        session.Device.Name,
                        _lifetimeCts.Token).ConfigureAwait(false);
                    if (paired)
                    {
                        RaiseLog($"[BLE Pair] Bluetooth & ANCS ready for {session.Device.Name}.");
                    }
                    RaiseStateChanged();
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    RaiseLog($"[BLE Pair] Bluetooth pairing check failed: {ex.Message}");
                }
            });
        }
        else
        {
            _notifications.SetTargetDeviceHint(session.Device.BluetoothMac, session.Device.Name);
            if (!_notifications.IsConnected)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        if (await _notifications.ReconnectAndRepairIfMissingAsync(_lifetimeCts.Token).ConfigureAwait(false))
                        {
                            RaiseStateChanged();
                        }
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (Exception ex)
                    {
                        RaiseLog($"[ANCS] Auto-reconnect failed: {ex.Message}");
                    }
                });
            }
        }

        if (_hid is { } liveHid)
        {
            _ = Task.Run(() => liveHid.PrewarmKeyboardSurfaceAsync(_lifetimeCts.Token));
            _ = Task.Run(() => RunKeyboardPresenceLoopAsync(liveHid, session, _lifetimeCts.Token));
        }

        var prefs = _preferences.Current;
        if (prefs.AutoForwardAudioOnConnect && _displaySession is not null)
        {
            StartAudioForwardingAsync(prefs);
        }

        if (prefs.AutoDimScreenOnConnect && _hid is not null)
        {
            try { await Task.Delay(150, ct).ConfigureAwait(false); } catch (OperationCanceledException) { }
            await SafeHidAsync(async () =>
            {
                if (await _hid.DimScreenAsync(ct: ct).ConfigureAwait(false))
                {
                    RaiseLog("[HID] Auto-dimmed iPhone screen on connect.");
                }
            }).ConfigureAwait(false);
        }

        RaiseStateChanged();
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable || _isShuttingDown)
        {
            return;
        }

        var session = Volatile.Read(ref _session);
        if (session is null ||
            session.Device.Transport is not (ConnectionTransportKind.Wifi or ConnectionTransportKind.Tailscale))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                // Windows reports availability flaps during adapter/Wi-Fi/VPN re-negotiation.
                // Require sustained unavailability before tearing down a live wireless session.
                for (int check = 0; check < 4; check++)
                {
                    await Task.Delay(750).ConfigureAwait(false);
                    if (_isShuttingDown || NetworkInterface.GetIsNetworkAvailable())
                    {
                        return;
                    }
                }

                RaiseLog("[Network] Network connection lost; closing wireless session.");
                await HandleConnectionLostAsync(
                    "network connection lost",
                    "Wi-Fi/network connection lost. Disconnected from iPhone.",
                    faultedSession: null,
                    expectedSession: session).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                RaiseLog($"[Network] Loss handler failed: {ex.Message}");
            }
        });
    }

    private async Task HandleDisplayStreamLostAsync(DisplayMediaStreamSession faultedSession, string reason)
    {
        // Single-flight: video and audio can fault at the same time. Remember the newest faulted
        // stream so a stream that faults while a retry is already running is still handled instead
        // of being treated as "recovered".
        Volatile.Write(ref _latestFaultedDisplay, faultedSession);
        if (Interlocked.CompareExchange(ref _displayLossRetryInFlight, 1, 0) != 0)
        {
            return;
        }
        try
        {
            while (!_isShuttingDown)
            {
                bool retryNewerFault = false;
                for (int attempt = 1; attempt <= 5 && !_isShuttingDown; attempt++)
                {
                    RaiseLog($"[Display] Connection lost ({reason}); retrying mirror {attempt}/5...");
                    SetLocalStatus(ConnectionPhase.SearchingWifi, $"Retrying mirror {attempt}/5...", 0);
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5), _lifetimeCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    var target = Volatile.Read(ref _latestFaultedDisplay) ?? faultedSession;

                    // Another path already rebuilt the stream while we waited.
                    if (Volatile.Read(ref _displaySession) is { } current &&
                        !ReferenceEquals(current, target))
                    {
                        RaiseLog("[Display] Mirror already recovered by another retry.");
                        return;
                    }

                    if (await TryReconnectDisplayStreamAsync(target).ConfigureAwait(false))
                    {
                        if (!ReferenceEquals(Volatile.Read(ref _latestFaultedDisplay), target) &&
                            Volatile.Read(ref _latestFaultedDisplay) is { } newer)
                        {
                            // A newer fault occurred during/right after rebuild; retry for it instead of exiting.
                            faultedSession = newer;
                            retryNewerFault = true;
                            break;
                        }
                        RaiseLog("[Display] Mirror reconnected after retry.");
                        return;
                    }
                }

                if (retryNewerFault)
                {
                    continue;
                }

                if (ReferenceEquals(Volatile.Read(ref _latestFaultedDisplay), faultedSession))
                {
                    await HandleConnectionLostAsync(
                        reason,
                        "Connection to iPhone lost. Check Wi-Fi and reconnect.",
                        Volatile.Read(ref _latestFaultedDisplay) ?? faultedSession,
                        Volatile.Read(ref _session)).ConfigureAwait(false);
                    return;
                }
            }
        }
        finally
        {
            // Do not clear _latestFaultedDisplay here: a stream that faulted while this loop was
            // running may already have stored a newer faulted session that the next loop must see.
            // It is cleared when the session is rebuilt (AttachLiveServicesLocked/teardown).
            Volatile.Write(ref _displayLossRetryInFlight, 0);
        }
    }

    private async Task HandleConnectionLostAsync(
        string reason,
        string userMessage,
        DisplayMediaStreamSession? faultedSession,
        IphoneSession? expectedSession = null)
    {
        if (!await _transitionLock.WaitAsync(TimeSpan.FromMilliseconds(2000)).ConfigureAwait(false))
        {
            return;
        }
        try
        {
            if (_isShuttingDown)
            {
                return;
            }
            if (faultedSession is not null && _displaySession is not null && !ReferenceEquals(_displaySession, faultedSession))
            {
                return;
            }
            var session = Volatile.Read(ref _session);
            if (session is null || (expectedSession is not null && !ReferenceEquals(session, expectedSession)))
            {
                return;
            }

            // Give feedback before teardown, because teardown may wait on the unreachable iPhone.
            _hasFirstVideoFrame = false;
            _presenter.SetPrivacyBlur(true);
            SetLocalStatus(ConnectionPhase.Error, userMessage, 0);
            RaiseLog($"[Session] Lost connection to iPhone: {reason}");

            await TeardownActiveSessionLocked(allowAutoLock: false, fastShutdown: true).ConfigureAwait(false);
            RefreshSavedDevices();
            RaiseStateChanged();
        }
        finally
        {
            _transitionLock.Release();
        }
    }

    private Task TeardownActiveSessionLocked(bool allowAutoLock, bool fastShutdown = false) =>
        ExecuteSnapshotHardwareTeardownAsync(allowAutoLock, fastShutdown);

    private async Task ExecuteSnapshotHardwareTeardownAsync(bool allowAutoLock, bool fastShutdown)
    {
        _hasFirstVideoFrame = false;
        _autoUnlockInProgress = false;
        _isExternallyLocked = false;
        _isUnlockInProgress = false;
        _isMirrorPaused = false;
        _resumeAudioAfterMirrorPause = false;
        Volatile.Write(ref _latestFaultedDisplay, null);
        var displaySession = Interlocked.Exchange(ref _displaySession, null);
        var orientation = Interlocked.Exchange(ref _orientation, null);
        var hid = Interlocked.Exchange(ref _hid, null);
        var session = Interlocked.Exchange(ref _session, null);

        if (displaySession is null &&
            hid is null &&
            orientation is null &&
            session is null &&
            !_isAudioForwardedToPc)
        {
            return;
        }

        // Immediately blur the mirror canvas before releasing the stream so no sharp freeze frame
        // lingers behind the disconnected overlay.
        _presenter.SetPrivacyBlur(true);

        UnforwardAudio();

        // Stop active CoreDevice display/audio capture session BEFORE sending PowerLock so iOS
        // releases remote viewing/mirroring assertions prior to screen lock.
        if (displaySession is not null)
        {
            displaySession.AccessUnitReceived -= OnVideoAccessUnitReceived;
            displaySession.AudioAccessUnitReceived -= OnAudioAccessUnitReceived;
            try
            {
                await displaySession.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
            }
        }

        if (hid is not null)
        {
            using var restoreCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1800));
            bool shouldAutoLock = allowAutoLock && _preferences.Current.AutoLockScreenOnStop;
            if (shouldAutoLock)
            {
                try
                {
                    bool wasDimmed = hid.IsScreenDimmed;
                    bool needsLockTap = !hid.IsLockedByController || wasDimmed;
                    bool locked = false;
                    if (needsLockTap)
                    {
                        locked = await hid.LockScreenAsync(
                            respectDebounce: false,
                            force: true,
                            postLockSettleMs: 140,
                            ct: restoreCts.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        RaiseLog("[HID] iPhone already locked by controller; skipping duplicate PowerLock toggle.");
                    }

                    if (wasDimmed && !hid.IsScreenDimmed)
                    {
                        RaiseLog("[HID] Restored iPhone screen brightness (undimmed).");
                    }
                    if (locked)
                    {
                        RaiseLog("[HID] Locked iPhone screen on stop mirror.");
                    }
                }
                catch (Exception ex)
                {
                    RaiseLog($"[HID] Could not restore/lock iPhone screen: {ex.Message}");
                }
            }
            else if (hid.IsScreenDimmed)
            {
                try
                {
                    if (await hid.UndimScreenAsync(ct: restoreCts.Token).ConfigureAwait(false))
                    {
                        RaiseLog("[HID] Restored iPhone screen brightness (undimmed).");
                    }
                }
                catch (Exception ex)
                {
                    RaiseLog($"[HID] Could not restore screen brightness: {ex.Message}");
                }
            }
        }

        try { await _clipboardEngine.DetachAsync(allowUiDispatch: !fastShutdown).ConfigureAwait(false); } catch { }

        if (orientation is not null)
        {
            try { await orientation.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        if (hid is not null)
        {
            try { await hid.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        if (session is not null)
        {
            try { await session.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        _currentRotationDegrees = 0;
        _presenter.ResetStream(preservePrivacyBlur: true);
        RaiseLog("[Session] Clean disconnect complete.");
        RaiseStateChanged();
    }

    private void OnExternalBlackScreenChanged(bool locked)
    {
        if (_isShuttingDown || _session is null || _autoUnlockInProgress || _isUnlockInProgress)
        {
            return;
        }

        if (locked)
        {
            if (!_isExternallyLocked)
            {
                _isExternallyLocked = true;
                _presenter.SetPrivacyBlur(true);
                RaiseLog("[Display] iPhone lock/screen off detected; privacy blur enabled.");
                RaiseStateChanged();
            }
        }
        else if (_isExternallyLocked || (_hid?.IsLockedByController ?? false))
        {
            _isExternallyLocked = false;
            _hid?.ClearLockState();
            _presenter.SetPrivacyBlur(false);
            RaiseLog("[Display] Active iPhone screen resumed; privacy blur cleared.");
            RaiseStateChanged();
        }
    }

    /// <summary>
    /// Keeps iOS convinced a hardware keyboard is attached for as long as the mirror session is
    /// live, which suppresses the on-screen keyboard. One prewarm tap at connect was not enough:
    /// iOS drops the external-keyboard state after it stops receiving HID reports.
    /// </summary>
    private async Task RunKeyboardPresenceLoopAsync(
        HidController hid,
        IphoneSession session,
        CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(KeyboardPresencePulseMs, ct).ConfigureAwait(false);
                if (!ReferenceEquals(Volatile.Read(ref _hid), hid) ||
                    !ReferenceEquals(Volatile.Read(ref _session), session))
                {
                    return;
                }
                try
                {
                    await hid.PulseKeyboardPresenceAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch
                {
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void AttachDisplaySessionEvents(DisplayMediaStreamSession activeDisplay)
    {
        activeDisplay.AccessUnitReceived += OnVideoAccessUnitReceived;
        activeDisplay.AudioAccessUnitReceived += OnAudioAccessUnitReceived;
        activeDisplay.LogMessage += msg => RaiseLog($"[Display] {msg}");
        activeDisplay.StreamFaulted += msg =>
        {
            RaiseLog($"[Display] {msg}");
            if (!_isShuttingDown &&
                ReferenceEquals(_displaySession, activeDisplay) &&
                (msg.StartsWith("Display ", StringComparison.Ordinal) ||
                 msg.StartsWith("Audio ", StringComparison.Ordinal)))
            {
                _ = HandleDisplayStreamLostAsync(activeDisplay, msg);
            }
        };
    }

    private async Task RunDisplayLockMonitorLoopAsync(
        DisplayMediaStreamSession activeDisplay,
        CancellationToken ct)
    {
        bool everPresented = false;
        long lastPresented = _presenter.FramesPresented;
        long lastProgressMs = Environment.TickCount64;
        long lastKeyframeRequestMs = 0;
        try
        {
            while (!ct.IsCancellationRequested && !_isShuttingDown && ReferenceEquals(_displaySession, activeDisplay))
            {
                await Task.Delay(1000, ct).ConfigureAwait(false);
                if (!ReferenceEquals(_displaySession, activeDisplay) || _isShuttingDown)
                {
                    break;
                }
                _presenter.PollBlackScreenCheck();

                long now = Environment.TickCount64;
                long presented = _presenter.FramesPresented;
                if (presented != lastPresented)
                {
                    lastPresented = presented;
                    lastProgressMs = now;
                    lastKeyframeRequestMs = 0;
                    if (presented > 0)
                    {
                        everPresented = true;
                    }
                    continue;
                }

                if (IsIphoneLocked || IsUnlocking || _presenter.IsExternalBlackScreenLocked)
                {
                    // iOS pauses video frames while the screen is locked or during unlock.
                    lastProgressMs = now;
                    lastKeyframeRequestMs = 0;
                    continue;
                }

                long stalledMs = now - lastProgressMs;
                long keyframeThresholdMs = everPresented ? 8000 : 12000;
                if (stalledMs >= keyframeThresholdMs &&
                    (lastKeyframeRequestMs == 0 || now - lastKeyframeRequestMs >= 8000))
                {
                    if (lastKeyframeRequestMs == 0 || now - lastKeyframeRequestMs >= 60000)
                    {
                        RaiseLog($"[Display] No new frame for {stalledMs / 1000.0:F1}s (frames={presented}, locked={IsIphoneLocked}, dimmed={IsScreenDimmed}, unlocking={IsUnlocking}); requesting keyframe...");
                    }
                    lastKeyframeRequestMs = now;
                    _ = activeDisplay.RequestKeyframeAsync();
                }

                // Never restart or tear down the stream just because frames stopped arriving: iOS
                // pauses video when the screen is static/dimmed. Real connection loss is detected by
                // the HTTP/2 liveness loop, which raises StreamFaulted.
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            RaiseLog($"[Display] Lock monitor loop failed: {ex.Message}");
        }
    }

    private void OnAudioAccessUnitReceived(AudioAccessUnit au) =>
        _audioPresenter.SubmitEncodedPacket(au.SequenceNumber, au.Payload);

    private void OnVideoAccessUnitReceived(VideoAccessUnit au)
    {
        if (!_hasFirstVideoFrame)
        {
            _hasFirstVideoFrame = true;
            RaiseStateChanged();
        }
        var crop = new VideoCropRect((int)au.Trim.Left, (int)au.Trim.Top, (int)au.Trim.Right, (int)au.Trim.Bottom);
        _presenter.SubmitFrame(
            au.AnnexBData,
            au.Codec == VideoCodecKind.Hevc,
            au.CodedWidth,
            au.CodedHeight,
            crop,
            (long)au.RtpTimestamp * 1000L / 9L, // 90 kHz -> 100 ns units
            au.IsKeyframe);
    }

    private void CancelInFlightConnect()
    {
        try { _connectAttemptCts?.Cancel(); } catch { }
    }

    private void OnOrchestratorPhaseChanged(ConnectionPhase phase, string message)
    {
        SetLocalStatus(phase, message, _progressPercent);
        RaiseLog($"[{phase}] {message}");
    }

    private void OnRealtimeNotificationReceived(NotificationHistoryItem entry, string? cachedIconPath, bool isSilent)
    {
        if (_isShuttingDown || !_preferences.Current.ForwardNotificationsToWindows)
        {
            return;
        }
        if (!_winNotifier.TryShowToast(
                entry,
                cachedIconPath,
                isSilent,
                onActivated: () => RunOnUi(() => NotificationActivationRequested?.Invoke(entry.AppIdentifier)),
                out string? err) &&
            !string.IsNullOrWhiteSpace(err))
        {
            RaiseLog($"[ANCS] Windows notification forward failed: {err}");
        }
    }

    private void OnClipboardTransferProgressChanged(ClipboardTransferProgress p)
    {
        if (!p.IsActive || p.TotalBytes <= 0)
        {
            if (!_isClipboardTransferActive) return;
            _isClipboardTransferActive = false;
            _clipboardTransferTitle = string.Empty;
            _clipboardTransferDetail = string.Empty;
            _clipboardTransferPercent = 0;
            RaiseStateChanged();
            return;
        }

        double pct = Math.Clamp(p.BytesTransferred * 100.0 / p.TotalBytes, 0, 100);
        _clipboardTransferTitle = "Syncing Clipboard";
        _clipboardTransferDetail = $"{p.FileName} • {p.BytesTransferred / (1024.0 * 1024.0):F2} / {p.TotalBytes / (1024.0 * 1024.0):F2} MB";
        _clipboardTransferPercent = pct;
        _isClipboardTransferActive = true;
        RaiseStateChanged();
    }

    private void OnClipboardEngineItemSynced(ClipboardHistoryEntry entry)
    {
        string dir = entry.Origin == ClipboardOrigin.IPhone ? "iPhone -> PC" : "PC -> iPhone";
        string kind = entry.Kind switch
        {
            ClipboardContentKind.Image => "Image",
            ClipboardContentKind.File => "File",
            _ => "Text"
        };
        string detail = string.IsNullOrWhiteSpace(entry.Subtitle)
            ? entry.Title
            : $"{entry.Title} ({entry.Subtitle})";
        RaiseLog($"[Clipboard] {dir} [{kind}]: {detail}");
        RaiseStateChanged();
    }

    private void SetLocalStatus(ConnectionPhase phase, string msg, int pct)
    {
        _phase = phase;
        _statusMessage = msg;
        _progressPercent = pct;
        RaiseStateChanged();
    }

    private async Task RunHidCommandWorkerAsync(CancellationToken ct)
    {
        try
        {
            await foreach (Func<Task> work in _hidCommandChannel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                if (_isShuttingDown || ct.IsCancellationRequested)
                {
                    break;
                }
                await SafeHidAsync(work).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _hidCommandChannel.Writer.TryComplete();
            while (_hidCommandChannel.Reader.TryRead(out var leftover))
            {
                try { await leftover().ConfigureAwait(false); } catch { }
            }
        }
    }

    private Task EnqueueHidAsync(Func<Task> action) =>
        EnqueueHidCoreAsync(action, allowDropWhenFull: false);

    // Best-effort enqueue for coalescible samples (pointer moves, scroll steps). Returns a
    // completed task when the queue is full; the newer sample supersedes the dropped one.
    private Task TryEnqueueHidAsync(Func<Task> action) =>
        EnqueueHidCoreAsync(action, allowDropWhenFull: true);

    private async Task EnqueueHidCoreAsync(Func<Task> action, bool allowDropWhenFull)
    {
        if (_isShuttingDown || _lifetimeCts.IsCancellationRequested)
        {
            return;
        }
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<Task> wrapped = async () =>
        {
            try
            {
                if (_isShuttingDown || _lifetimeCts.IsCancellationRequested)
                {
                    return;
                }
                await action().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                RaiseLog($"[HID] Command failed: {ex.Message}");
            }
            finally
            {
                // Always complete successfully: most callers fire-and-forget, and faulting a
                // discarded task would raise UnobservedTaskException during shutdown.
                tcs.TrySetResult();
            }
        };

        if (allowDropWhenFull)
        {
            if (!_hidCommandChannel.Writer.TryWrite(wrapped))
            {
                tcs.TrySetResult();
            }
            return;
        }

        try
        {
            await _hidCommandChannel.Writer.WriteAsync(wrapped, _lifetimeCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            tcs.TrySetResult();
            return;
        }
        catch (System.Threading.Channels.ChannelClosedException)
        {
            tcs.TrySetResult();
            return;
        }
        await tcs.Task.ConfigureAwait(false);
    }

    private async Task SafeHidAsync(Func<Task> action)
    {
        await SafeHidAsync<bool>(async () =>
        {
            await action().ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
    }

    private async Task<T> SafeHidAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_isShuttingDown)
        {
            return default!;
        }
        catch (Exception ex)
        {
            RaiseLog($"[HID] {ex.Message}");
            return default!;
        }
    }

    private void RaiseStateChanged() => RunOnUi(() => StateChanged?.Invoke());

    private void RaisePreferencesChanged() => RunOnUi(() => PreferencesChanged?.Invoke());

    private void RaiseBanner(string msg, InfoBarSeverityKind kind) =>
        RunOnUi(() => BannerNotification?.Invoke(msg, kind));

    private void RaiseLog(string line)
    {
        string formatted = $"{DateTime.Now:HH:mm:ss} {line}";
        _sessionLog.Enqueue(formatted);
        RunOnUi(() =>
        {
            DiagnosticLogs.Insert(0, formatted);
            while (DiagnosticLogs.Count > 80)
            {
                DiagnosticLogs.RemoveAt(DiagnosticLogs.Count - 1);
            }
        });
    }

    private void RunOnUi(Action action)
    {
        if (_isShuttingDown)
        {
            return;
        }
        if (_uiDispatcher.HasThreadAccess)
        {
            action();
            return;
        }
        _uiDispatcher.TryEnqueue(() => action());
    }

    private Task RunOnUiAsync(Func<Task> asyncAction)
    {
        if (_isShuttingDown)
        {
            return Task.CompletedTask;
        }
        if (_uiDispatcher.HasThreadAccess)
        {
            return asyncAction();
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_uiDispatcher.TryEnqueue(async () =>
        {
            try
            {
                await asyncAction().ConfigureAwait(false);
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }))
        {
            tcs.TrySetCanceled();
        }
        return tcs.Task;
    }

    private static string ShortUdid(string udid) =>
        udid.Length <= 12 ? udid : $"{udid[..6]}...{udid[^4..]}";

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await PrepareShutdownAsync(fastShutdown: true).ConfigureAwait(false);
        }
        catch
        {
        }

        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        _audioPresenter.Dispose();
        _presenter.Dispose();
        _orchestrator.Dispose();
        _winNotifier.ClearDelivered();
        _hidCommandChannel.Writer.TryComplete();
        _clipboardBridge.DetachWindowHandle();
        try { _preferences.Dispose(); } catch { }
        _syntheticPastes.Reset();
        try { await _sessionLog.DisposeAsync().ConfigureAwait(false); } catch { }
        // Lifetime CTS and transition lock are intentionally not disposed: fire-and-forget UI
        // and retry tasks may still read _lifetimeCts.Token or release the lock during shutdown.
    }
}

using iFluent.Services;
using System.Collections.ObjectModel;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.AppleProtocol.Services.DisplayStream;
using IphoneFluent.AppleProtocol.Tunnel;
using IphoneFluent.Clipboard;
using IphoneFluent.Media;
using Microsoft.UI.Dispatching;

namespace iFluent.Pages.Mirroring;

// The mirroring page logic: owns the live IphoneSession, display/audio stream, HID, orientation, clipboard server.
// It connects over Wi-Fi/Tailscale (ConnectionWireless), starts mirroring, forwards input (InputForwarder),
// handles lock state (LockState) and keeps the stream alive with retries. Each public/private operation lives in its own file.
public sealed partial class MirroringController : IAsyncDisposable
{
    private const int KeyboardPresencePulseMs = 10_000;
    private const int MaxDisplayRetries = 5;

    private readonly AppController _app;
    private readonly DispatcherQueue _ui;
    private readonly DeviceSecretVault _vault;
    private readonly D3D11VideoPresenter _presenter = new();
    private readonly AudioOutputPresenter _audioPresenter = new();
    private readonly WindowsClipboardBridge _clipboardBridge;
    private readonly ClipboardInboxWriter _inboxWriter = new();
    private readonly LockState _lockState;
    private readonly InputForwarder _input;
    private readonly SemaphoreSlim _transitionLock = new(1, 1);
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly string _hostName;

    private CancellationTokenSource? _connectAttemptCts;
    private int _connectInFlight;
    private int _displayLossRetryInFlight;
    private DisplayMediaStreamSession? _latestFaultedDisplay;
    private DisplayMediaStreamSession? _displaySession;
    private HidController? _hid;
    private OrientationServiceClient? _orientation;
    private ClipboardServer? _clipboard;
    private volatile IphoneSession? _session;
    private volatile ConnectionPhase _phase = ConnectionPhase.Idle;
    private volatile string _statusMessage = string.Empty;
    private volatile int _progressPercent;
    private volatile int _currentRotationDegrees;
    private volatile bool _hasFirstVideoFrame;
    private volatile bool _isAudioForwardedToPc;
    private volatile bool _isIphoneSilent;
    private volatile bool _isScreenshotInProgress;
    private volatile bool _isMirrorPaused;
    private volatile bool _resumeAudioAfterMirrorPause;
    private volatile bool _isClipboardTransferActive;
    private string _clipboardTransferTitle = string.Empty;
    private string _clipboardTransferDetail = string.Empty;
    private double _clipboardTransferPercent;
    private int _screenshotGate;
    private long _lastDisplayRecoveryRestartTickMs;
    private int _disposed;

    public MirroringController(AppController app)
    {
        Trace.Step("src/Pages/Mirroring/MirroringController.cs:64", "enter method");
        _app = app;
        _ui = app.Ui;
        _vault = app.Vault;
        _hostName = Environment.MachineName;
        _clipboardBridge = new WindowsClipboardBridge(func => UiThread.PostAsync(_ui, func));
        _lockState = new LockState(
            log: msg => _app.Log(msg),
            stateChanged: RaiseStateChanged,
            presenter: _presenter,
            hid: () => Volatile.Read(ref _hid),
            pinRecord: () => CurrentDevice is { } d ? _vault.LoadDevice(d.Udid) : null,
            display: () => Volatile.Read(ref _displaySession),
            rotationDegrees: () => _currentRotationDegrees,
            lifetimeToken: () => _lifetimeCts.Token);
        _input = new InputForwarder(
            log: msg => _app.Log(msg),
            hid: () => Volatile.Read(ref _hid),
            presenter: () => _presenter,
            rotationDegrees: () => _currentRotationDegrees,
            isBlocked: () => _lockState.IsLocked || _lockState.IsUnlocking,
            stateChanged: RaiseStateChanged,
            lifetimeToken: () => _lifetimeCts.Token,
            clipboard: () => Volatile.Read(ref _clipboard));

        _presenter.FrameSizeChanged += (_, size) => UiThread.Post(_ui, () => VideoSizeChanged?.Invoke(size));
        _presenter.KeyframeNeeded += () =>
        {
            if (Volatile.Read(ref _displaySession) is { } disp)
            {
                _ = disp.RequestKeyframeAsync();
            }
        };
    }

    public D3D11VideoPresenter Presenter => _presenter;
    public AudioOutputPresenter AudioPresenter => _audioPresenter;
    public ObservableCollection<ClipboardHistoryEntry> ClipboardHistory => _clipboard?.History ?? EmptyClipboardHistory;
    private static readonly ObservableCollection<ClipboardHistoryEntry> EmptyClipboardHistory = new();

    public ConnectionPhase Phase => _phase;
    public ConnectedDeviceInfo? CurrentDevice => _session?.Device;
    public int CurrentRotationDegrees => _currentRotationDegrees;
    public string StatusMessage => _statusMessage;
    public int ProgressPercent => _progressPercent;
    public bool IsConnected => _session is not null;
    public bool IsMirrorStreamReady => _session is not null && _hasFirstVideoFrame && !_lockState.IsAutoUnlockInProgress && !_isMirrorPaused;
    public bool IsAudioForwardedToPc => _isAudioForwardedToPc;
    public bool IsMirrorPaused => _isMirrorPaused;
    public bool IsIphoneLocked => _lockState.IsLocked;
    public bool IsUnlocking => _lockState.IsUnlocking;
    public bool IsIphoneSilent => _isIphoneSilent;
    public bool IsScreenshotInProgress => _isScreenshotInProgress;
    public bool IsLandscape => _presenter.IsLandscape;
    public bool IsClipboardTransferActive => _isClipboardTransferActive;
    public string ClipboardTransferTitle => _clipboardTransferTitle;
    public string ClipboardTransferDetail => _clipboardTransferDetail;
    public double ClipboardTransferPercent => _clipboardTransferPercent;

    public event Action? StateChanged;
    public event Action<(uint Width, uint Height)>? VideoSizeChanged;
    public bool IsScreenDimmed => Volatile.Read(ref _hid)?.IsScreenDimmed ?? false;
    // ------------------------------------------------------------------
    // Connection
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // Disconnect / teardown
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // Pause / resume (minimize to tray)
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // Actions
    // ------------------------------------------------------------------

    public const string AppServiceRsdServiceName = "com.apple.coredevice.appservice";
    public const string LaunchApplicationFeature = "com.apple.coredevice.feature.launchapplication";

    // ------------------------------------------------------------------
    // Input pass-through (used by the Mirroring page UI)
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // Clipboard progress + logs
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------
}

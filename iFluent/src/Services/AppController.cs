using System.Collections.ObjectModel;
using System.Net.NetworkInformation;
using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Usbmux;
using Microsoft.UI.Dispatching;

namespace iFluent.Services;

// Application-level state shared by every page: vault, preferences, Tailscale, log, ANCS server, Bluetooth pairing.
// Owns the USB watcher loop and exposes settings/notification actions to the Settings and Notifications pages.
public sealed partial class AppController : IAsyncDisposable
{
    private readonly DispatcherQueue _ui;
    private readonly AppLog _log;
    private readonly DeviceSecretVault _vault;
    private readonly AppPreferencesStore _preferences;
    private readonly TailscaleService _tailscale = new();
    private readonly WindowsNotificationForwarder _winNotifier = new();
    private readonly BluetoothPairing _bluetooth;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly Task _usbWatcherTask;

    private volatile TailscaleStatusSnapshot? _tailscaleStatus;
    private volatile bool _isShuttingDown;
    private int _disposed;

    public AppController(DispatcherQueue ui)
    {
        _ui = ui;
        _log = new AppLog(ui, Path.Combine(LocalAppDataRoot, "session.log"));
        Trace.SetSink(_log.Write);
        _vault = new DeviceSecretVault(AppData.Root);
        _preferences = new AppPreferencesStore(AppData.Root);
        Notifications = new AncsServer(ui, AppData.Root);
        _bluetooth = new BluetoothPairing(
            log: msg => Log(msg),
            status: text => Notifications.SetStatusExternal(Notifications.IsConnected, text),
            reconnectAncs: () => Notifications.ReconnectAsync(),
            isAncsConnected: () => Notifications.IsConnected,
            isPaused: () => Notifications.IsAutoConnectPaused);
        Notifications.RepairHandler = ct => _bluetooth.ReconnectAndRepairIfMissingAsync(
            Notifications.TargetBluetoothMac, Notifications.TargetDeviceName, ct);

        Mirror = new Pages.Mirroring.MirroringController(this);
        Onboarding = new Pages.Onboarding.OnboardingController(this);

        Notifications.StatusChanged += RaiseStateChanged;
        Notifications.LogMessage += Log;
        Notifications.NewRealtimeNotificationReceived += OnRealtimeNotificationReceived;
        Notifications.NotificationDismissed += uid => _winNotifier.DismissToast(uid);
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;

        _usbWatcherTask = Task.Run(() => RunUsbLoopAsync(_lifetimeCts.Token));
    }

    public static string LocalAppDataRoot => AppData.Root;

    public DispatcherQueue Ui => _ui;
    public bool IsShuttingDown => _isShuttingDown;
    public DeviceSecretVault Vault => _vault;
    public AppPreferencesStore Preferences => _preferences;
    public AppLog Logs => _log;
    public AncsServer Notifications { get; }
    public BluetoothPairing Bluetooth => _bluetooth;
    public Pages.Mirroring.MirroringController Mirror { get; }
    public Pages.Onboarding.OnboardingController Onboarding { get; }
    public TailscaleStatusSnapshot? TailscaleStatus => _tailscaleStatus;
    public CancellationToken LifetimeToken => _lifetimeCts.Token;

    public ObservableCollection<SavedDeviceItem> SavedDevices { get; } = new();
    public ObservableCollection<TailscalePeerInfo> TailscalePeers { get; } = new();

    public event Action? StateChanged;
    public event Action? PreferencesChanged;
    public event Action<string?>? NotificationActivationRequested;
    public event Action<string?>? OpenNotificationRequested;
    public event Action<EnvironmentReport>? EnvironmentChecked;
    public event Action<string, BannerKind>? BannerNotification;

    // ------------------------------------------------------------------
    // Tailscale
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // Preferences
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // Environment
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // Saved devices
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // Windows notifications
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // USB watcher loop
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // Shutdown
    // ------------------------------------------------------------------

    private int _shutdownStartedFlag;
}

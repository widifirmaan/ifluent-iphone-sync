using System.Diagnostics;
using System.Runtime.InteropServices;
using iFluent.Pages.Mirroring;
using iFluent.Pages.Onboarding;
using iFluent.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace iFluent;

// Application shell: navigation between Mirroring / Notifications / Settings pages, window sizing to the
// video aspect, the window-scoped alert modal + InfoBar, tray icon integration, dialog serialization and
// onboarding prompt wiring. Page-specific behavior lives in each page's folder.
public sealed partial class MainWindow : Window
{
    private const int SwRestore = 9;
    private const int SwHide = 0;

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    private static readonly SolidColorBrush AlertErrorBrush = new(Color.FromArgb(255, 241, 112, 122));
    private static readonly SolidColorBrush AlertWarnBrush = new(Color.FromArgb(255, 255, 185, 0));

    private readonly Queue<(string Message, BannerKind Kind)> _alertQueue = new();
    private readonly SemaphoreSlim _dialogGate = new(1, 1);
    private BannerKind _currentAlertKind = BannerKind.Warning;
    private string? _pendingBannerActionUrl;
    private bool _currentAlertIsConnectionNotice;
    private bool _closingStarted;
    private bool _allowImmediateClose;
    private bool _exitRequested;
    private bool _hideToTrayInProgress;
    private int _showFromTrayGeneration;
    private bool _landscapeMode;
    private nint _hwnd;
    private TrayIcon? _tray;

    public AppController Controller { get; }

    public MainWindow()
    {
        Trace.Step("src/MainWindow.xaml.cs:51", "enter method");
        InitializeComponent();

        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        try { AppWindow.Resize(new SizeInt32(1240, 860)); } catch { }

        Controller = new AppController(DispatcherQueue);
        App.RegisterController(Controller);

        MirrorPage.App = Controller;
        MirrorPage.Host = this;
        NotificationsPage.Initialize(Controller);
        SettingsPage.Initialize(Controller, this);

        ConnectionModal_CenterAlertWiring();
        InstallTray();

        Controller.StateChanged += RefreshShellUi;
        Controller.BannerNotification += ShowBanner;
        Controller.NotificationActivationRequested += OnWindowsNotificationActivated;
        Controller.OpenNotificationRequested += OnOpenNotificationRequested;

        AppWindow.Closing += AppWindow_Closing;
        Closed += MainWindow_Closed;
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            {
                Trace.Step("src/MainWindow.xaml.cs:81", "enter if");
                MirrorPage.CancelInputOnDeactivation();
            }
        };

        RootNav.Loaded += (_, _) =>
        {
            try { AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "app.ico")); } catch { }
            AnchorWindowRightFullHeight();
            Controller.Onboarding.SetPrompts(new OnboardingPrompts(
                ConfirmResetAsync: (udid, trustTask, ct) => ShowSerializedDialogAsync(
                    () => OnboardingDialogs.ShowResetConfirmationAsync(Content.XamlRoot, udid, trustTask, ct), ct),
                PromptPinAsync: PromptPinDialogAsync,
                PromptTailscaleAsync: (snap, ct) => ShowSerializedDialogAsync(
                    () => OnboardingDialogs.ShowTailscaleSetupAsync(Content.XamlRoot, snap, ct), ct),
                PromptActionRetryAsync: (title, msg, ct) => ShowSerializedDialogAsync(
                    () => OnboardingDialogs.ShowSetupActionRetryAsync(Content.XamlRoot, title, msg, ct), ct)));
            _ = Controller.StartAsync();
            RefreshShellUi();
        };
    }

    // ------------------------------------------------------------------
    // Dialogs (serialized: only one ContentDialog at a time)
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // Window sizing
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // Navigation
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // Alerts / InfoBar
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // Notifications activation
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // Keyboard forwarding
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // Tray / window lifecycle
    // ------------------------------------------------------------------
}

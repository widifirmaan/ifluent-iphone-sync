using System.Diagnostics;
using System.Runtime.InteropServices;
using System.IO;
using IphoneFluent.App.Dialogs;
using IphoneFluent.App.Services;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.AppleProtocol.Services.Ancs;
using IphoneFluent.Media;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using WinRT;

namespace IphoneFluent.App;

public sealed partial class MainWindow : Window
{
    private const string AppleDevicesStoreUrl = "https://apps.microsoft.com/detail/9np83lwlpz9k";
    private const string HevcStoreUrl = "ms-windows-store://pdp/?ProductId=9n4wgh0z6vhq";
    private const string MediaFeaturePackUrl = "https://support.microsoft.com/windows/media-feature-pack-for-windows-n-8622b390-4ce6-43c9-9b42-549e5328e407";
    private const string VcRedistX64Url = "https://aka.ms/vs/17/release/vc_redist.x64.exe";

    private static readonly SolidColorBrush WhiteBrush = new(Colors.White);
    private static readonly SolidColorBrush AncsConnectedBrush = new(Color.FromArgb(255, 16, 124, 16));
    private static readonly SolidColorBrush AncsStandbyBrush = new(Color.FromArgb(255, 80, 80, 86));
    private static readonly SolidColorBrush TailscaleOfflineBrush = new(Color.FromArgb(255, 90, 90, 95));
    private static readonly SolidColorBrush TailscaleConnectedBrush = new(Color.FromArgb(255, 16, 124, 16));
    private static readonly SolidColorBrush TailscaleWarnBrush = new(Color.FromArgb(255, 157, 93, 0));
    private static readonly SolidColorBrush AlertErrorBrush = new(Color.FromArgb(255, 241, 112, 122));
    private static readonly SolidColorBrush AlertWarnBrush = new(Color.FromArgb(255, 255, 185, 0));

    private readonly Queue<(string Message, IphoneControllerService.InfoBarSeverityKind Kind)> _alertQueue = new();
    private IphoneControllerService.InfoBarSeverityKind _currentAlertKind = IphoneControllerService.InfoBarSeverityKind.Warning;
    private readonly SemaphoreSlim _dialogGate = new(1, 1);
    private readonly TrackpadScrollPlanner _scrollPlanner = new();
    private readonly TrackpadScrollPlanner _scrollPlannerH = new();
    private DispatcherTimer? _scrollPumpTimer;
    private int _reanchorVerifyBudget;
    private bool _swapChainAttached;
    private bool _pointerDown;
    private bool _pointerMovedPastDeadzone;
    private double _pressPixelX;
    private double _pressPixelY;
    private double _lastNormX = 0.5;
    private double _lastNormY = 0.5;
    private string? _pendingBannerActionUrl;
    private bool _currentAlertIsConnectionNotice;
    private bool _closingStarted;
    private bool _allowImmediateClose;
    private bool _syncingSettingsUi;
    private bool _landscapeMode;
    private bool _wasConnected;
    private bool _tailscaleAuthBusy;
    private bool _tailscalePollBusy;
    private DispatcherTimer? _tailscalePollTimer;
    private TailscaleStatusSnapshot? _lastAppliedTailscale;
    private nint _hwnd;
    private nint _prevWndProc;
    private WndProcDelegate? _wndProcDelegate;

    private const int WmTrayIcon = 0x0401;
    private const uint TrayCallbackLButtonUp = 0x0202;
    private const uint TrayCallbackRButtonUp = 0x0205;
    private const uint NimAdd = 0x00;
    private const uint NimDelete = 0x02;
    private const uint NifMessage = 0x01;
    private const uint NifIcon = 0x02;
    private const uint NifTip = 0x04;
    private const uint TrayIconId = 1;
    private const uint TrayMenuShow = 1001;
    private const uint TrayMenuExit = 1002;
    private const uint MfString = 0x0000;
    private const uint TpmReturnCmd = 0x0100;
    private const uint TpmNonotify = 0x0000;
    private bool _exitRequested;
    private bool _hideToTrayInProgress;
    private int _showFromTrayGeneration;
    private bool _trayIconAdded;
    private nint _trayIconHandle;

    private const int GwlpWndProc = -4;
    private const uint WmQueryEndSession = 0x0011;
    private const uint WmEndSession = 0x0016;
    private const uint WmClipboardUpdate = 0x031D;
    private const uint WmSize = 0x0005;
    private const int SizeMinimized = 1;
    private const int SwRestore = 9;

    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    private static extern nint CallWindowProc(nint lpPrevWndFunc, nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [StructLayout(LayoutKind.Sequential)]
    private struct TrayPoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NotifyIconData pnid);

    [DllImport("user32.dll")]
    private static extern nint LoadIcon(nint hInstance, nint lpIconName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint LoadImage(nint hInst, string lpszName, uint uType, int cxDesired, int cyDesired, uint fuLoad);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint hIcon);

    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x00000010;
    private const uint LrDefaultSize = 0x00000040;

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out TrayPoint lpPoint);

    [DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(nint hMenu, uint uFlags, nuint uIDNewItem, string lpNewItem);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenu(nint hMenu, uint uFlags, int x, int y, int nReserved, nint hwnd, nint prcRect);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(nint hMenu);

    public IphoneControllerService Controller { get; }

    public MainWindow()
    {
        InitializeComponent();
        NotificationsListView.IsItemClickEnabled = true;
        NotificationsListView.ItemClick += NotificationsListView_ItemClick;
        LockedPrivacyModal.ScrimBrush = new SolidColorBrush(Colors.Transparent);
        ConnectionModal.ScrimBrush = new SolidColorBrush(Colors.Transparent);
        ConnectionModal.PrimaryClicked += (_, _) => OverlayConnectWifiBtn_Click(this, new RoutedEventArgs());
        CenterAlertModal.PrimaryClicked += CenterAlertCloseBtn_Click;
        CenterAlertModal.SecondaryClicked += CenterAlertActionBtn_Click;

        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        try
        {
            AppWindow.Resize(new SizeInt32(1240, 860));
        }
        catch
        {
        }

        Controller = new IphoneControllerService(DispatcherQueue);
        App.RegisterController(Controller);
        InstallEndSessionHook();
        Controller.StateChanged += RefreshUiFromController;
        Controller.PreferencesChanged += LoadTailscalePreferencesToUi;
        Controller.NotificationActivationRequested += ShowFromWindowsNotification;
        Controller.VideoSizeChanged += OnVideoSizeChanged;
        Controller.EnvironmentChecked += ApplyEnvironmentReport;
        Controller.BannerNotification += ShowBanner;

        AppWindow.Closing += AppWindow_Closing;
        Closed += MainWindow_Closed;
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            {
                bool hadPointer = _pointerDown;
                bool hadScroll = _scrollPlanner.IsActive || _scrollPlannerH.IsActive;
                _pointerDown = false;
                _pointerMovedPastDeadzone = false;
                CancelActiveTrackpadScroll(sendRelease: true);
                try { TouchOverlay.ReleasePointerCaptures(); } catch { }
                _ = Controller.ReleaseAllInputAsync(releaseTouch: hadPointer || hadScroll);
            }
        };
        RootNav.Loaded += (_, _) =>
        {
            try { AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "app.ico")); } catch { }
            AnchorWindowRightFullHeight();
            AttachSwapChainIfReady();
            LoadTailscalePreferencesToUi();
            _ = Controller.StartAsync(new IphoneControllerService.UsbOnboardingPrompts(
                ConfirmResetAsync: (udid, ct) => ShowSerializedDialogAsync(
                    () => UsbOnboardingDialogs.ShowResetConfirmationAsync(Content.XamlRoot, udid, ct), ct),
                PromptPinAsync: PromptPinDialogAsync,
                PromptTailscaleAsync: (snap, ct) => ShowSerializedDialogAsync(
                    () => UsbOnboardingDialogs.ShowTailscaleSetupAsync(Content.XamlRoot, snap, ct), ct),
                PromptActionRetryAsync: (title, msg, ct) => ShowSerializedDialogAsync(
                    () => UsbOnboardingDialogs.ShowSetupActionRetryAsync(Content.XamlRoot, title, msg, ct), ct)));
            RefreshUiFromController();
        };
    }

    private void LoadTailscalePreferencesToUi()
    {
        _syncingSettingsUi = true;
        try
        {
            var prefs = Controller.Preferences.Current;
            AutoForwardAudioToggle.IsOn = prefs.AutoForwardAudioOnConnect;
            AutoDimScreenToggle.IsOn = prefs.AutoDimScreenOnConnect;
            AutoLockOnStopToggle.IsOn = prefs.AutoLockScreenOnStop;
            ForwardNotificationsToggle.IsOn = prefs.ForwardNotificationsToWindows;
            AudioVolumeSlider.Value = Math.Clamp(prefs.PcAudioVolumePercent, 0, 100);
            AudioVolumeHeaderText.Text = $"PC Audio Volume: {Math.Clamp(prefs.PcAudioVolumePercent, 0, 100)}%";

            TailscaleEnabledToggle.IsOn = prefs.TailscaleEnabled;
            PreferTailscaleToggle.IsOn = prefs.PreferTailscaleOverLan;
            PreferTailscaleToggle.IsEnabled = prefs.TailscaleEnabled;
            SyncSelectedTailscalePeerCombo();
        }
        finally
        {
            _syncingSettingsUi = false;
        }
    }

    private Task<(string? Pin, bool NoPin)> PromptPinDialogAsync(string udid, string deviceName, CancellationToken ct) =>
        ShowSerializedDialogAsync(async () =>
        {
            var existing = Controller.Vault.LoadDevice(udid);
            var res = await PinPromptDialog.ShowAsync(
                Content.XamlRoot,
                deviceName,
                udid,
                existing?.Pin,
                existing?.NoPin ?? false,
                ct);

            // "Skip for now" must preserve the current PIN state instead of saving
            // NoPin=true, which previously wiped an existing PIN and disabled auto-unlock.
            return res.Saved ? (res.Pin, res.NoPin) : (existing?.Pin, existing?.NoPin ?? false);
        }, ct);

    private async Task<T> ShowSerializedDialogAsync<T>(Func<Task<T>> dialogFactory, CancellationToken ct = default)
    {
        await _dialogGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    if (_closingStarted || Content?.XamlRoot is null)
                    {
                        tcs.TrySetCanceled();
                        return;
                    }
                    if (CenterAlertModal.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(CenterAlertModal.Message))
                    {
                        // Preserve the alert currently on screen so it is not lost under the dialog.
                        _alertQueue.Enqueue((CenterAlertModal.Message, _currentAlertKind));
                    }
                    _currentAlertIsConnectionNotice = false;
                    _pendingBannerActionUrl = null;
                    CenterAlertModal.Visibility = Visibility.Collapsed;
                    T result = await dialogFactory();
                    tcs.TrySetResult(result);
                }
                catch (OperationCanceledException)
                {
                    tcs.TrySetCanceled();
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
                finally
                {
                    // Re-present any alert that was queued behind the dialog.
                    if (!_closingStarted && CenterAlertModal.Visibility != Visibility.Visible)
                    {
                        DismissOrAdvanceCenterAlert();
                    }
                }
            }))
            {
                tcs.TrySetCanceled();
            }
            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            _dialogGate.Release();
        }
    }

    /// <summary>
    /// Places the window flush to the right edge of the work area at full height.
    /// Window width is derived from the real layout: the SwapChainPanel gets
    /// exactly work.Height - chrome of vertical space, so its width must be
    /// that height times the active video aspect.
    /// </summary>
    private void AnchorWindowRightFullHeight()
    {
        try
        {
            var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            if (work.Width <= 0 || work.Height <= 0) return;
            double scale = Math.Max(1.0, MirrorSwapChainPanel.CompositionScaleX);

            var (vw, vh) = Controller.Presenter.CurrentVideoSize;
            bool landscape = _landscapeMode || (vw > 0 && vh > 0 && vw > vh);
            double aspect = (vw > 0 && vh > 0) ? (double)vw / vh
                : (landscape ? 2556.0 / 1179.0 : 1179.0 / 2556.0);

            double overheadPxW;
            double overheadPxH;
            var outer = AppWindow.Size;
            if (MirrorPage.Visibility == Visibility.Visible &&
                MirrorSwapChainPanel.ActualWidth >= 64 &&
                MirrorSwapChainPanel.ActualHeight >= 64 &&
                outer.Width > 0 &&
                outer.Height > 0)
            {
                // Derive the exact pixel overhead (DWM non-client frame + titlebar + nav pane + padding + borders + bottom bar)
                // directly from the live visual tree so the SwapChainPanel matches the video aspect without blackbars.
                overheadPxW = Math.Max(0, outer.Width - (MirrorSwapChainPanel.ActualWidth * scale));
                overheadPxH = Math.Max(0, outer.Height - (MirrorSwapChainPanel.ActualHeight * scale));
            }
            else
            {
                var client = AppWindow.ClientSize;
                int frameW = (outer.Width > 0 && client.Width > 0 && outer.Width >= client.Width)
                    ? outer.Width - client.Width
                    : (int)Math.Round(16 * scale);
                int frameH = (outer.Height > 0 && client.Height > 0 && outer.Height >= client.Height)
                    ? outer.Height - client.Height
                    : (int)Math.Round(8 * scale);

                double titleDip = AppTitleBar.ActualHeight > 0 ? AppTitleBar.ActualHeight : 32;
                double barDip = (MirrorBottomBar.ActualHeight > 0 ? MirrorBottomBar.ActualHeight : 44)
                    + MirrorBottomBar.Margin.Top + MirrorBottomBar.Margin.Bottom;
                double mirrorPadVDip = MirrorPage.Padding.Top + MirrorPage.Padding.Bottom;
                double mirrorPadHDip = MirrorPage.Padding.Left + MirrorPage.Padding.Right;
                double borderVDip = MirrorStageBorder.BorderThickness.Top + MirrorStageBorder.BorderThickness.Bottom;
                double borderHDip = MirrorStageBorder.BorderThickness.Left + MirrorStageBorder.BorderThickness.Right;
                double paneDip = ContentHost.ActualWidth > 0 && RootNav.ActualWidth > 0
                    ? Math.Max(0, RootNav.ActualWidth - ContentHost.ActualWidth)
                    : (RootNav.IsPaneOpen ? RootNav.OpenPaneLength : RootNav.CompactPaneLength);

                overheadPxW = frameW + (paneDip + mirrorPadHDip + borderHDip) * scale;
                overheadPxH = frameH + (titleDip + mirrorPadVDip + borderVDip + barDip) * scale;
            }

            double maxPanelPxW = Math.Max(160, work.Width - overheadPxW);
            double maxPanelPxH = Math.Max(120, work.Height - overheadPxH);

            double panelPxH = maxPanelPxH;
            double panelPxW = panelPxH * aspect;
            if (panelPxW > maxPanelPxW)
            {
                panelPxW = maxPanelPxW;
                panelPxH = panelPxW / aspect;
            }

            int w = (int)Math.Round(Math.Clamp(overheadPxW + panelPxW, 300, work.Width));
            int h = (int)Math.Round(Math.Clamp(overheadPxH + panelPxH, 300, work.Height));
            int x = work.X + work.Width - w;
            int y = work.Y + Math.Max(0, (work.Height - h) / 2);
            AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
        }
        catch { }
    }

    /// <summary>
    /// Recomputes the window width from the current aspect after the video size changes.
    /// </summary>
    private void FitWindowToVideoAspect()
    {
        AnchorWindowRightFullHeight();
    }

    private void AttachSwapChainIfReady()
    {
        if (_swapChainAttached)
        {
            return;
        }

        double w = MirrorSwapChainPanel.ActualWidth;
        double h = MirrorSwapChainPanel.ActualHeight;
        if (w < 16 || h < 16)
        {
            return;
        }

        float scale = Math.Max(1.0f, MirrorSwapChainPanel.CompositionScaleX);
        uint pw = (uint)Math.Max(16, Math.Ceiling(w * scale));
        uint ph = (uint)Math.Max(16, Math.Ceiling(h * scale));

        nint panelPtr = ((IWinRTObject)MirrorSwapChainPanel).NativeObject.ThisPtr;
        Controller.Presenter.AttachPanel(panelPtr, pw, ph, scale);
        _swapChainAttached = true;
    }

    private void MirrorSwapChainPanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_swapChainAttached)
        {
            AttachSwapChainIfReady();
            return;
        }

        float scale = Math.Max(1.0f, MirrorSwapChainPanel.CompositionScaleX);
        uint pw = (uint)Math.Max(16, Math.Ceiling(e.NewSize.Width * scale));
        uint ph = (uint)Math.Max(16, Math.Ceiling(e.NewSize.Height * scale));
        Controller.Presenter.Resize(pw, ph, scale);

        if (_reanchorVerifyBudget > 0 && MirrorPage.Visibility == Visibility.Visible && e.NewSize.Height >= 64)
        {
            var (vw, vh) = Controller.Presenter.CurrentVideoSize;
            if (vw > 0 && vh > 0)
            {
                double expectedW = ph * ((double)vw / vh);
                if (Math.Abs((double)pw - expectedW) > 2.0)
                {
                    _reanchorVerifyBudget--;
                    DispatcherQueue.TryEnqueue(AnchorWindowRightFullHeight);
                }
                else
                {
                    _reanchorVerifyBudget = 0;
                }
            }
        }
    }

    private void MirrorSwapChainPanel_CompositionScaleChanged(SwapChainPanel sender, object args)
    {
        if (!_swapChainAttached)
        {
            AttachSwapChainIfReady();
            return;
        }

        float scale = Math.Max(1.0f, sender.CompositionScaleX);
        uint pw = (uint)Math.Max(16, Math.Ceiling(sender.ActualWidth * scale));
        uint ph = (uint)Math.Max(16, Math.Ceiling(sender.ActualHeight * scale));
        Controller.Presenter.Resize(pw, ph, scale);
    }

    private void RefreshUiFromController()
    {
        bool connected = Controller.IsConnected;
        bool streamReady = Controller.IsMirrorStreamReady;
        bool alertVisible = CenterAlertModal.Visibility == Visibility.Visible;
        var dev = Controller.CurrentDevice;
        var phase = Controller.Phase;

        ConnectionModal.Visibility = (streamReady || alertVisible) ? Visibility.Collapsed : Visibility.Visible;
        bool lockedOverlay = streamReady && (Controller.IsIphoneLocked || Controller.IsUnlocking);
        bool blurVisible = !streamReady || lockedOverlay;
        MirrorBlurScrim.Visibility = blurVisible ? Visibility.Visible : Visibility.Collapsed;
        LockedPrivacyModal.Visibility = lockedOverlay ? Visibility.Visible : Visibility.Collapsed;
        LockedPrivacyModal.Glyph = "\uE72E";
        if (Controller.IsUnlocking)
        {
            LockedPrivacyModal.Title = "Unlocking iPhone...";
            LockedPrivacyModal.Message = "Waking screen and entering saved passcode.";
        }
        else if (lockedOverlay)
        {
            LockedPrivacyModal.Title = "iPhone Locked";
            LockedPrivacyModal.Message = "Screen blurred for privacy. Click Unlock below to resume.";
        }
        Controller.Presenter.SetPrivacyBlur(blurVisible);

        var primaryDevice = Controller.SavedDevices.FirstOrDefault();
        bool hasPairedDevice = primaryDevice is not null;
        SessionPairedPanel.Visibility = hasPairedDevice ? Visibility.Visible : Visibility.Collapsed;
        SessionPairedActionsGrid.Visibility = hasPairedDevice ? Visibility.Visible : Visibility.Collapsed;
        SessionEmptyText.Visibility = hasPairedDevice ? Visibility.Collapsed : Visibility.Visible;
        if (primaryDevice is not null)
        {
            SessionModelEndpointText.Text = $"{primaryDevice.Model} • {primaryDevice.WifiEndpoint} • {primaryDevice.TailscaleEndpoint}";
            SessionPinStatusText.Text = primaryDevice.PinStatus;
            SessionUdidText.Text = primaryDevice.Udid;
            BtnSessionEditPin.Tag = primaryDevice.Udid;
            BtnSessionForget.Tag = primaryDevice.Udid;
        }
        bool busy = !streamReady && (connected || phase is ConnectionPhase.UsbDetected
            or ConnectionPhase.WaitingForTrust
            or ConnectionPhase.ProvisioningWifiAndDdi
            or ConnectionPhase.WaitingForPinSetup
            or ConnectionPhase.SearchingWifi
            or ConnectionPhase.ConnectingWifi
            or ConnectionPhase.ConnectedUsb
            or ConnectionPhase.ConnectedWifi);

        ConnectionModal.Glyph = "\uE8EA";
        ConnectionModal.Title = phase switch
        {
            ConnectionPhase.UsbDetected => "USB iPhone Detected",
            ConnectionPhase.WaitingForTrust => "Tap 'Trust' on iPhone",
            ConnectionPhase.ProvisioningWifiAndDdi => "Provisioning Wi-Fi & DDI",
            ConnectionPhase.WaitingForPinSetup => "Waiting for PIN Entry",
            ConnectionPhase.SearchingWifi => "Searching...",
            ConnectionPhase.ConnectingWifi => Controller.StatusMessage.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)
                ? "Pairing via Tailscale"
                : "Pairing via Wi-Fi Lokal",
            ConnectionPhase.ConnectedUsb => "Finalizing USB Setup...",
            ConnectionPhase.ConnectedWifi => "Starting Mirror...",
            ConnectionPhase.WaitingForUsbUnplug => "Unplug USB Cable",
            _ => "iPhone Disconnected"
        };

        if ((busy || phase is ConnectionPhase.Error or ConnectionPhase.WaitingForUsbUnplug) && !string.IsNullOrWhiteSpace(Controller.StatusMessage))
        {
            ConnectionModal.Message = Controller.StatusMessage;
        }
        else
        {
            ConnectionModal.Message = string.Empty;
        }

        ConnectionModal.ShowBusyBar = busy;
        ConnectionModal.IsBusyIndeterminate = phase is ConnectionPhase.SearchingWifi or ConnectionPhase.WaitingForTrust or ConnectionPhase.ConnectedUsb or ConnectionPhase.ConnectedWifi;
        ConnectionModal.BusyValue = Controller.ProgressPercent;

        bool transferVisible = Controller.IsClipboardTransferActive && connected;
        ClipboardTransferModal.Visibility = transferVisible ? Visibility.Visible : Visibility.Collapsed;
        if (transferVisible)
        {
            ClipboardTransferModal.Glyph = string.Empty;
            ClipboardTransferModal.Title = Controller.ClipboardTransferTitle;
            ClipboardTransferModal.Message = Controller.ClipboardTransferDetail;
            ClipboardTransferModal.ShowPercent = true;
            ClipboardTransferModal.ProgressValue = Controller.ClipboardTransferPercent;
        }

        bool hasSavedWifi = Controller.SavedDevices.Any(d => d.HasRemotePairing);
        bool showReconnect = !connected && !busy && phase != ConnectionPhase.WaitingForUsbUnplug && hasSavedWifi;
        ConnectionModal.ShowPrimary = showReconnect;
        ConnectionModal.PrimaryText = "Reconnect";

        RailDeviceNameText.Text = dev is not null ? dev.Name : "Not connected";
        RailSwitchWifiBtn.IsEnabled = hasSavedWifi && phase != ConnectionPhase.WaitingForUsbUnplug && (dev is null || dev.Transport == ConnectionTransportKind.Usb);
        RailDisconnectBtn.IsEnabled = connected || busy || phase == ConnectionPhase.WaitingForUsbUnplug;

        // Bottom icon bar state
        bool iconEnabled = connected && !Controller.IsUnlocking && !Controller.IsIphoneLocked;
        BtnRotateToggle.IsEnabled = iconEnabled;
        BtnMuteToggle.IsEnabled = iconEnabled;
        BtnHomeBar.IsEnabled = iconEnabled;
        BtnScreenshot.IsEnabled = iconEnabled && !Controller.IsScreenshotInProgress;
        BtnLockToggle.IsEnabled = connected && !Controller.IsUnlocking;
        MuteIcon.Glyph = Controller.IsIphoneSilent ? "\uE74F" : "\uE767";
        ToolTipService.SetToolTip(BtnMuteToggle, Controller.IsIphoneSilent ? "Unmute iPhone" : "Mute iPhone");
        LockIcon.Glyph = Controller.IsIphoneLocked ? "\uE785" : "\uE72E";
        ToolTipService.SetToolTip(BtnLockToggle, Controller.IsIphoneLocked ? "Unlock iPhone (Auto-PIN)" : "Lock screen");
        ToolTipService.SetToolTip(BtnRotateToggle, Controller.IsLandscape
            ? "Rotate to portrait"
            : "Rotate to landscape");

        AncsStatusText.Text = Controller.Notifications.StatusText;
        RefreshNotificationDayUi();
        AncsBadgeText.Text = Controller.Notifications.IsConnected ? "Connected" : "Standby";
        AncsBadge.Background = Controller.Notifications.IsConnected ? AncsConnectedBrush : AncsStandbyBrush;
        AncsBadgeText.Foreground = WhiteBrush;
        BtnReconnectAncs.IsEnabled = !Controller.Notifications.IsConnected;

        if (!ReferenceEquals(_lastAppliedTailscale, Controller.TailscaleStatus))
        {
            RefreshTailscaleUi();
        }
        UpdateTelemetryStrip();

        if (streamReady && !_wasConnected)
        {
            if (_currentAlertIsConnectionNotice && CenterAlertModal.Visibility == Visibility.Visible)
            {
                DismissOrAdvanceCenterAlert();
            }
            if (MirrorPage.Visibility == Visibility.Visible)
            {
                TouchOverlay.Focus(FocusState.Programmatic);
            }
        }
        _wasConnected = streamReady;
    }

    private void RefreshTailscaleUi()
    {
        var ts = Controller.TailscaleStatus;
        // Keep the Login button usable even before a snapshot arrives (e.g. after a failed login).
        BtnTailscaleLogin.IsEnabled = (ts?.IsLoggedIn != true) && !_tailscaleAuthBusy;
        if (ts is null)
        {
            return;
        }
        _lastAppliedTailscale = ts;

        TailscaleAccountSummaryText.Text = ts.SummaryText;
        TailscaleStateBadgeText.Text = ts.BackendState;
        TailscaleStateBadge.Background = !ts.IsInstalled
            ? TailscaleOfflineBrush
            : (ts.IsLoggedIn ? TailscaleConnectedBrush : TailscaleWarnBrush);
        TailscaleStateBadgeText.Foreground = WhiteBrush;

        BtnTailscaleLogin.Content = "Login";
        BtnTailscaleLogin.IsEnabled = !ts.IsLoggedIn && !_tailscaleAuthBusy;
        SyncSelectedTailscalePeerCombo();
    }

    private void SyncSelectedTailscalePeerCombo()
    {
        string? savedIp = Controller.Preferences.Current.DefaultTailscaleIp;
        var match = !string.IsNullOrWhiteSpace(savedIp)
            ? Controller.TailscalePeers.FirstOrDefault(p => string.Equals(p.Ipv4, savedIp, StringComparison.OrdinalIgnoreCase))
            : null;
        if (!ReferenceEquals(TailscalePeerCombo.SelectedItem, match))
        {
            bool prev = _syncingSettingsUi;
            _syncingSettingsUi = true;
            try
            {
                TailscalePeerCombo.SelectedItem = match;
            }
            finally
            {
                _syncingSettingsUi = prev;
            }
        }
    }

    private string? GetSelectedTailscaleIp() =>
        (TailscalePeerCombo.SelectedItem as TailscalePeerInfo)?.Ipv4
        ?? Controller.Preferences.Current.DefaultTailscaleIp;

    private void SetTailscalePollActive(bool active)
    {
        if (!active)
        {
            _tailscalePollTimer?.Stop();
            return;
        }
        if (_tailscalePollTimer is null)
        {
            _tailscalePollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _tailscalePollTimer.Tick += async (_, _) =>
            {
                if (_closingStarted || _tailscalePollBusy || _tailscaleAuthBusy || SettingsPage.Visibility != Visibility.Visible)
                {
                    return;
                }
                _tailscalePollBusy = true;
                try
                {
                    await Controller.RefreshTailscaleAsync();
                }
                catch
                {
                }
                finally
                {
                    _tailscalePollBusy = false;
                }
            };
        }
        _tailscalePollTimer.Start();
    }

    private void UpdateTelemetryStrip()
    {
        var dev = Controller.CurrentDevice;
        if (dev is null)
        {
            RailStatsText.Text = string.Empty;
            RailStatsText.Visibility = Visibility.Collapsed;
            return;
        }

        string endpoint = dev.Transport switch
        {
            ConnectionTransportKind.Tailscale => $"Tailscale {dev.WifiIp ?? ""}".Trim(),
            ConnectionTransportKind.Wifi => $"Wi-Fi {dev.WifiIp ?? ""}".Trim(),
            _ => "USB CoreDevice"
        };

        RailStatsText.Text = endpoint;
        RailStatsText.Visibility = Visibility.Visible;
    }

    private void ApplyEnvironmentReport(EnvironmentReport report)
    {
        DiagUsbmuxText.Text = report.UsbmuxAvailable ? "usbmuxd: Installed" : "usbmuxd: Missing (USB disabled)";
        DiagHevcText.Text = report.HevcAvailable ? "HEVC: Installed" : "HEVC: Missing";
        DiagH264Text.Text = report.H264Available ? "H.264: Installed" : "H.264: Missing";
        DiagVcText.Text = report.VcRuntimeAvailable ? "VC++ CRT: Installed" : "VC++ CRT: Missing";

        BtnGetAppleDriver.IsEnabled = !report.UsbmuxAvailable;
        BtnGetHevc.IsEnabled = !report.HevcAvailable;
        BtnGetH264.IsEnabled = !report.H264Available;
        BtnGetVcRuntime.IsEnabled = !report.VcRuntimeAvailable;
    }

    private void ShowBanner(string message, IphoneControllerService.InfoBarSeverityKind kind)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        // Success/Info never block the UI with a modal: show them in the non-blocking status strip.
        if (kind is IphoneControllerService.InfoBarSeverityKind.Success or IphoneControllerService.InfoBarSeverityKind.Info)
        {
            StatusInfoBar.Severity = kind == IphoneControllerService.InfoBarSeverityKind.Success
                ? InfoBarSeverity.Success
                : InfoBarSeverity.Informational;
            StatusInfoBar.Title = kind == IphoneControllerService.InfoBarSeverityKind.Success ? "Done" : "Info";
            StatusInfoBar.Message = message;
            StatusInfoBar.IsOpen = true;
            return;
        }

        // Always enqueue (bounded) so alerts arriving behind a dialog or modal keep FIFO order.
        if (_alertQueue.Count >= 16)
        {
            _alertQueue.Dequeue();
        }
        bool sameVisible = CenterAlertModal.Visibility == Visibility.Visible &&
                           string.Equals(CenterAlertModal.Message, message, StringComparison.Ordinal);
        if (!sameVisible &&
            !_alertQueue.Any(x => string.Equals(x.Message, message, StringComparison.Ordinal)))
        {
            _alertQueue.Enqueue((message, kind));
        }
        if (CenterAlertModal.Visibility != Visibility.Visible)
        {
            if (_alertQueue.TryDequeue(out var next))
            {
                PresentCenterAlert(next.Message, next.Kind);
            }
        }
    }

    private void PresentCenterAlert(string message, IphoneControllerService.InfoBarSeverityKind kind)
    {
        _currentAlertKind = kind;
        _currentAlertIsConnectionNotice =
            message.Contains("Lost connection", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Could not connect", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Connect failed", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Wi-Fi connect failed", StringComparison.OrdinalIgnoreCase);

        if (kind == IphoneControllerService.InfoBarSeverityKind.Error)
        {
            CenterAlertModal.Title = "Connection Error";
            CenterAlertModal.Glyph = "\uEA39";
            CenterAlertModal.GlyphBrush = AlertErrorBrush;
        }
        else if (message.Contains("Lost connection", StringComparison.OrdinalIgnoreCase))
        {
            CenterAlertModal.Title = "Connection Lost";
            CenterAlertModal.Glyph = "\uE7BA";
            CenterAlertModal.GlyphBrush = AlertWarnBrush;
        }
        else if (message.Contains("Could not connect", StringComparison.OrdinalIgnoreCase))
        {
            CenterAlertModal.Title = "Unable to Connect";
            CenterAlertModal.Glyph = "\uE7BA";
            CenterAlertModal.GlyphBrush = AlertWarnBrush;
        }
        else
        {
            CenterAlertModal.Title = "Alert";
            CenterAlertModal.Glyph = "\uE7BA";
            CenterAlertModal.GlyphBrush = AlertWarnBrush;
        }

        CenterAlertModal.Message = message;

        _pendingBannerActionUrl = null;
        if (message.Contains("usbmuxd", StringComparison.OrdinalIgnoreCase))
        {
            CenterAlertModal.SecondaryText = "Get Apple Devices";
            _pendingBannerActionUrl = AppleDevicesStoreUrl;
            CenterAlertModal.ShowSecondary = true;
        }
        else if (message.Contains("HEVC", StringComparison.OrdinalIgnoreCase))
        {
            CenterAlertModal.SecondaryText = "Get HEVC Extension";
            _pendingBannerActionUrl = HevcStoreUrl;
            CenterAlertModal.ShowSecondary = true;
        }
        else
        {
            CenterAlertModal.ShowSecondary = false;
        }

        CenterAlertModal.PrimaryText = "OK";
        CenterAlertModal.ShowPrimary = true;
        ConnectionModal.Visibility = Visibility.Collapsed;
        CenterAlertModal.Visibility = Visibility.Visible;
    }

    private void DismissOrAdvanceCenterAlert()
    {
        _currentAlertIsConnectionNotice = false;
        _pendingBannerActionUrl = null;
        CenterAlertModal.ShowSecondary = false;

        if (_alertQueue.TryDequeue(out var next))
        {
            PresentCenterAlert(next.Message, next.Kind);
            return;
        }

        CenterAlertModal.Visibility = Visibility.Collapsed;
        RefreshUiFromController();
        if (_alertQueue.TryDequeue(out var afterRefresh))
        {
            PresentCenterAlert(afterRefresh.Message, afterRefresh.Kind);
        }
    }

    private void CenterAlertCloseBtn_Click(object sender, RoutedEventArgs e)
    {
        DismissOrAdvanceCenterAlert();
    }

    private void CenterAlertActionBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_pendingBannerActionUrl))
        {
            LaunchUrl(_pendingBannerActionUrl);
        }
    }

    private void RootNav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected)
        {
            CancelActiveTrackpadScroll();
            MirrorPage.Visibility = Visibility.Collapsed;
            NotificationsPage.Visibility = Visibility.Collapsed;
            SettingsPage.Visibility = Visibility.Visible;
            _ = Controller.RefreshEnvironmentAsync();
            _ = Controller.RefreshTailscaleAsync();
            SetTailscalePollActive(true);
            return;
        }

        SetTailscalePollActive(false);
        if (args.SelectedItemContainer is NavigationViewItem item && item.Tag is string tag)
        {
            bool showMirror = tag == "mirror";
            if (!showMirror)
            {
                CancelActiveTrackpadScroll();
            }
            MirrorPage.Visibility = showMirror ? Visibility.Visible : Visibility.Collapsed;
            NotificationsPage.Visibility = tag == "notifications" ? Visibility.Visible : Visibility.Collapsed;
            SettingsPage.Visibility = Visibility.Collapsed;
            if (showMirror && Controller.Presenter.CurrentVideoSize.Width > 0)
            {
                _reanchorVerifyBudget = 2;
                FitWindowToVideoAspect();
            }
        }
    }

    private bool TryMapPointerToNormalized(PointerPoint pt, out double normX, out double normY)
    {
        double panelW = TouchOverlay.ActualWidth;
        double panelH = TouchOverlay.ActualHeight;
        if (panelW < 1 || panelH < 1)
        {
            normX = 0.5;
            normY = 0.5;
            return false;
        }

        if (!TryGetVideoFitRect(panelW, panelH, out double fitLeft, out double fitTop, out double fitW, out double fitH))
        {
            normX = 0.5;
            normY = 0.5;
            return false;
        }

        normX = Math.Clamp((pt.Position.X - fitLeft) / Math.Max(1.0, fitW), 0.0, 1.0);
        normY = Math.Clamp((pt.Position.Y - fitTop) / Math.Max(1.0, fitH), 0.0, 1.0);
        return true;
    }

    private bool TryGetVideoFitRect(
        double panelW,
        double panelH,
        out double fitLeft,
        out double fitTop,
        out double fitW,
        out double fitH)
    {
        fitLeft = 0;
        fitTop = 0;
        fitW = panelW;
        fitH = panelH;

        var (vidW, vidH) = Controller.Presenter.CurrentVideoSize;
        if (vidW == 0 || vidH == 0)
        {
            vidW = 1179;
            vidH = 2556;
        }

        double srcAspect = (double)vidW / vidH;
        double dstAspect = panelW / panelH;
        if (srcAspect > dstAspect)
        {
            fitW = panelW;
            fitH = panelW / srcAspect;
        }
        else
        {
            fitH = panelH;
            fitW = panelH * srcAspect;
        }

        fitLeft = (panelW - fitW) / 2.0;
        fitTop = (panelH - fitH) / 2.0;
        return fitW >= 1 && fitH >= 1;
    }

    /// <summary>True when the pointer is over the letterboxed video, not the black bars.</summary>
    private bool IsPointerOverVideo(PointerPoint pt)
    {
        double panelW = TouchOverlay.ActualWidth;
        double panelH = TouchOverlay.ActualHeight;
        if (panelW < 1 || panelH < 1 ||
            !TryGetVideoFitRect(panelW, panelH, out double fitLeft, out double fitTop, out double fitW, out double fitH))
        {
            return false;
        }
        double x = pt.Position.X;
        double y = pt.Position.Y;
        return x >= fitLeft && x <= fitLeft + fitW && y >= fitTop && y <= fitTop + fitH;
    }

    private void TouchOverlay_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        TouchOverlay.Focus(FocusState.Pointer);
        if (!Controller.IsConnected || Controller.IsIphoneLocked || Controller.IsUnlocking)
        {
            return;
        }

        CancelActiveTrackpadScroll();

        var pt = e.GetCurrentPoint(TouchOverlay);
        if (!pt.Properties.IsLeftButtonPressed && e.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
        {
            if (pt.Properties.IsRightButtonPressed)
            {
                e.Handled = true;
                _ = Controller.SwipeBackAsync();
            }
            return;
        }

        e.Handled = true;
        if (!IsPointerOverVideo(pt))
        {
            // Presses on the letterbox bars used to clamp to 0/1 and land a phantom touch at the
            // screen edge, which iOS apps (Files) interpret as a random tap.
            return;
        }

        _pointerDown = true;
        _pointerMovedPastDeadzone = false;
        _pressPixelX = pt.Position.X;
        _pressPixelY = pt.Position.Y;
        if (!TouchOverlay.CapturePointer(e.Pointer))
        {
            // Without capture a release outside the overlay is lost and would leave the touch down.
            _pointerDown = false;
            return;
        }
        if (TryMapPointerToNormalized(pt, out double nx, out double ny))
        {
            _lastNormX = nx;
            _lastNormY = ny;
            _ = Controller.SendTouchNormalizedAsync(true, nx, ny);
        }
    }

    private void TouchOverlay_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_pointerDown || !Controller.IsConnected)
        {
            return;
        }

        var pt = e.GetCurrentPoint(TouchOverlay);
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !pt.Properties.IsLeftButtonPressed)
        {
            EndPointerTouch(e);
            return;
        }

        e.Handled = true;
        if (!_pointerMovedPastDeadzone)
        {
            double dx = pt.Position.X - _pressPixelX;
            double dy = pt.Position.Y - _pressPixelY;
            // Ignore sub-threshold jitter during a click: sending a move sample turns a tap into
            // a drag/scroll on iOS, which is what made quick taps register as long-press or swipe.
            if (dx * dx + dy * dy < 16)
            {
                return;
            }
            _pointerMovedPastDeadzone = true;
        }
        if (TryMapPointerToNormalized(pt, out double nx, out double ny))
        {
            _lastNormX = nx;
            _lastNormY = ny;
            _ = Controller.SendTouchNormalizedAsync(true, nx, ny, isMove: true);
        }
    }

    private void TouchOverlay_PointerReleased(object sender, PointerRoutedEventArgs e) => EndPointerTouch(e);
    private void TouchOverlay_PointerCanceled(object sender, PointerRoutedEventArgs e) => EndPointerTouch(e);
    private void TouchOverlay_PointerCaptureLost(object sender, PointerRoutedEventArgs e) => EndPointerTouch(e);
    private void TouchOverlay_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        // Mouse: the button can be released outside the panel. Touch/pen: the pointer leaving the
        // panel with no capture means the contact is gone, so the same release applies.
        if (_pointerDown && !e.GetCurrentPoint(TouchOverlay).Properties.IsLeftButtonPressed)
        {
            EndPointerTouch(e);
        }
    }

    private void EndPointerTouch(PointerRoutedEventArgs e)
    {
        if (!_pointerDown)
        {
            return;
        }
        e.Handled = true;
        _pointerDown = false;
        _pointerMovedPastDeadzone = false;
        try { TouchOverlay.ReleasePointerCapture(e.Pointer); } catch { }

        // Lift where the finger last was inside the video, not where the cursor drifted to
        // afterwards: releasing at the clamped edge produced stray swipes/back gestures.
        _ = Controller.SendTouchNormalizedAsync(false, _lastNormX, _lastNormY);
    }

    /// <summary>Wheel-scroll deadzone / ghost-scroll tuning lives in TrackpadScrollPlanner.</summary>
    private void TouchOverlay_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        if (!Controller.IsConnected || _pointerDown || Controller.IsIphoneLocked || Controller.IsUnlocking)
        {
            return;
        }

        var pt = e.GetCurrentPoint(TouchOverlay);
        int delta = pt.Properties.MouseWheelDelta;
        if (delta == 0)
        {
            return;
        }

        if (!TryMapPointerToNormalized(pt, out double nx, out double ny))
        {
            return;
        }

        // Horizontal wheel drives the same drag planner with X as the travel axis, using the
        // pointer's Y as the cross-axis anchor. Only one axis may drag at a time, otherwise the
        // two synthetic contacts read as a pinch.
        TrackpadScrollPlanner target = pt.Properties.IsHorizontalMouseWheel ? _scrollPlannerH : _scrollPlanner;
        TrackpadScrollPlanner other = ReferenceEquals(target, _scrollPlanner) ? _scrollPlannerH : _scrollPlanner;
        var cancelled = other.CancelActive();
        if (cancelled is { } c)
        {
            _ = Controller.ExecuteScrollCommandAsync(c with { Horizontal = !ReferenceEquals(other, _scrollPlanner) });
        }

        target.AddWheelDelta(delta, pt.Properties.IsHorizontalMouseWheel ? ny : nx, Environment.TickCount64);
        EnsureScrollPumpRunning();
    }

    private void EnsureScrollPumpRunning()
    {
        if (_scrollPumpTimer is null)
        {
            _scrollPumpTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _scrollPumpTimer.Tick += (_, _) =>
            {
                if (_closingStarted || !Controller.IsConnected || _pointerDown || Controller.IsIphoneLocked || Controller.IsUnlocking)
                {
                    CancelActiveTrackpadScroll();
                    return;
                }

                long now = Environment.TickCount64;
                var cmd = _scrollPlanner.Step(now);
                var cmdH = _scrollPlannerH.Step(now);
                if (cmd.Kind != ScrollActionKind.None)
                {
                    _ = Controller.ExecuteScrollCommandAsync(cmd);
                }
                if (cmdH.Kind != ScrollActionKind.None)
                {
                    _ = Controller.ExecuteScrollCommandAsync(cmdH with { Horizontal = true });
                }
                if (cmd.Kind == ScrollActionKind.None && cmdH.Kind == ScrollActionKind.None &&
                    !_scrollPlanner.IsActive && !_scrollPlannerH.IsActive)
                {
                    _scrollPumpTimer.Stop();
                }
            };
        }
        if (!_scrollPumpTimer.IsEnabled)
        {
            _scrollPumpTimer.Start();
        }
    }

    private void CancelActiveTrackpadScroll(bool sendRelease = true)
    {
        _scrollPumpTimer?.Stop();
        var cancelCmd = _scrollPlanner.CancelActive();
        var cancelCmdH = _scrollPlannerH.CancelActive();
        if (sendRelease && cancelCmd is { } cmd)
        {
            _ = Controller.ExecuteScrollCommandAsync(cmd);
        }
        if (sendRelease && cancelCmdH is { } cmdH)
        {
            _ = Controller.ExecuteScrollCommandAsync(cmdH with { Horizontal = true });
        }
    }

    private void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e) => ForwardKey(e, down: true);
    private void RootGrid_PreviewKeyUp(object sender, KeyRoutedEventArgs e) => ForwardKey(e, down: false);
    private void TouchOverlay_KeyDown(object sender, KeyRoutedEventArgs e) { }
    private void TouchOverlay_KeyUp(object sender, KeyRoutedEventArgs e) { }

    private void ForwardKey(KeyRoutedEventArgs e, bool down)
    {
        if (!Controller.IsConnected || MirrorPage.Visibility != Visibility.Visible)
        {
            return;
        }

        if (Content?.XamlRoot is { } xamlRoot &&
            FocusManager.GetFocusedElement(xamlRoot) is TextBox or PasswordBox or RichEditBox or AutoSuggestBox or ComboBox)
        {
            return;
        }

        bool isModifierKey = e.Key is VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift
            or VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl
            or VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu
            or VirtualKey.LeftWindows or VirtualKey.RightWindows;
        bool ctrl = IsKeyDown(VirtualKey.Control);
        bool shift = IsKeyDown(VirtualKey.Shift);
        bool alt = IsKeyDown(VirtualKey.Menu);
        bool win = IsKeyDown(VirtualKey.LeftWindows) || IsKeyDown(VirtualKey.RightWindows);
        if (down && e.KeyStatus.WasKeyDown &&
            (isModifierKey || ((ctrl || win) && e.Key is VirtualKey.V or VirtualKey.C or VirtualKey.X)))
        {
            e.Handled = true;
            return;
        }

        e.Handled = true;
        _ = Controller.SendKeyboardKeyAsync((int)e.Key, down, ctrl, shift, alt, win);
    }

    private void FocusStageIfConnected()
    {
        if (Controller.IsConnected && MirrorPage.Visibility == Visibility.Visible)
        {
            TouchOverlay.Focus(FocusState.Programmatic);
        }
    }

    private static bool IsKeyDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

    private async Task RunUiActionAsync(Func<Task> action, string? errorPrefix = null)
    {
        try
        {
            await action();
        }
        catch (Exception ex) when (errorPrefix is not null)
        {
            ShowBanner($"{errorPrefix}: {ex.Message}", IphoneControllerService.InfoBarSeverityKind.Warning);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[UI Action] {ex.Message}");
        }
    }

    private async void OverlayConnectWifiBtn_Click(object sender, RoutedEventArgs e)
    {
        await RunUiActionAsync(async () =>
        {
            var first = Controller.SavedDevices.FirstOrDefault(d => d.HasRemotePairing);
            if (first is not null)
            {
                await Controller.ConnectWifiManualAsync(first.Udid);
            }
        }, "Connect failed");
    }

    private async void RailSwitchWifiBtn_Click(object sender, RoutedEventArgs e)
    {
        await RunUiActionAsync(async () =>
        {
            if (RootNav.MenuItems.Count > 0) RootNav.SelectedItem = RootNav.MenuItems[0];
            string? udid = Controller.CurrentDevice?.Udid
                ?? Controller.SavedDevices.FirstOrDefault(d => d.HasRemotePairing)?.Udid;
            if (udid is not null)
            {
                await Controller.ConnectWifiManualAsync(udid);
            }
        }, "Wi-Fi connect failed");
    }

    private async void RailDisconnectBtn_Click(object sender, RoutedEventArgs e) =>
        await RunUiActionAsync(Controller.DisconnectAsync, "Disconnect error");

    private void BtnHome_Click(object sender, RoutedEventArgs e)
    {
        FocusStageIfConnected();
        _ = Controller.GoHomeAsync();
    }

    private async void BtnRotateToggle_Click(object sender, RoutedEventArgs e)
    {
        FocusStageIfConnected();
        await RunUiActionAsync(Controller.ToggleOrientationAsync);
    }

    private async void BtnMuteToggle_Click(object sender, RoutedEventArgs e)
    {
        FocusStageIfConnected();
        await RunUiActionAsync(Controller.ToggleMuteAsync);
    }

    private async void BtnLockToggle_Click(object sender, RoutedEventArgs e)
    {
        FocusStageIfConnected();
        await RunUiActionAsync(Controller.ToggleLockAsync);
    }

    private async void BtnScreenshot_Click(object sender, RoutedEventArgs e)
    {
        FocusStageIfConnected();
        try
        {
            string? path = await Controller.TakeScreenshotAsync();
            if (path is null)
            {
                ShowBanner("Screenshot failed: no frame yet. Wait for mirroring to start.", IphoneControllerService.InfoBarSeverityKind.Warning);
            }
        }
        catch (Exception ex)
        {
            ShowBanner($"Screenshot error: {ex.Message}", IphoneControllerService.InfoBarSeverityKind.Warning);
        }
    }

    private async void BtnReconnectAncs_Click(object sender, RoutedEventArgs e) =>
        await RunUiActionAsync(() => Controller.Notifications.ReconnectAndRepairIfMissingAsync());

    private void BtnOpenBluetoothSettings_Click(object sender, RoutedEventArgs e) =>
        LaunchUrl("ms-settings:bluetooth");

    private void BtnClearNotifications_Click(object sender, RoutedEventArgs e) =>
        Controller.Notifications.ClearHistory();

    private async void BtnNotifPositiveAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: uint uid })
        {
            await RunUiActionAsync(() => Controller.Notifications.PerformActionAsync(uid, AncsActionId.Positive));
        }
    }

    private void BtnPrevDay_Click(object sender, RoutedEventArgs e) => Controller.Notifications.ShowPreviousDay();
    private void BtnNextDay_Click(object sender, RoutedEventArgs e) => Controller.Notifications.ShowNextDay();
    private void BtnToday_Click(object sender, RoutedEventArgs e) => Controller.Notifications.ShowToday();

    private void RefreshNotificationDayUi()
    {
        var n = Controller.Notifications;
        DayLabelText.Text = n.SelectedDayLabel;
        BtnPrevDay.IsEnabled = n.HasPreviousDay;
        BtnNextDay.IsEnabled = n.HasNextDay;
        BtnToday.IsEnabled = !n.IsTodaySelected;
        NotificationsEmptyText.Visibility = n.DayItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NotificationsListView.Visibility = n.DayItems.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void BtnNotifNegativeAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: uint uid })
        {
            await RunUiActionAsync(() => Controller.Notifications.PerformActionAsync(uid, AncsActionId.Negative));
        }
    }

    private void NotificationsListView_ItemClick(object sender, ItemClickEventArgs e)
    {
        string? bundleId = (e.ClickedItem as NotificationHistoryItem)?.AppIdentifier;
        ShowFromTrayThenOpen(bundleId);
    }

    // List clicks already happen inside the app: just switch back to the mirror tab so the
    // launched iPhone app is visible, then launch it on the iPhone itself.
    private void ShowFromTrayThenOpen(string? bundleId)
    {
        if (_closingStarted) return;
        if (RootNav.MenuItems.Count > 0)
        {
            RootNav.SelectedItem = RootNav.MenuItems[0];
        }
        OpenNotificationOnIphone(bundleId);
    }

    private void ShowFromWindowsNotification(string? bundleId)
    {
        if (_closingStarted) return;
        _ = ShowFromTrayThenOpenAsync(bundleId);
    }

    private async Task ShowFromTrayThenOpenAsync(string? bundleId)
    {
        await ShowFromTrayAsync();
        OpenNotificationOnIphone(bundleId);
    }

    private void OpenNotificationOnIphone(string? bundleId)
    {
        if (_closingStarted) return;
        if (Controller.IsConnected && !string.IsNullOrWhiteSpace(bundleId))
        {
            _ = Controller.LaunchAppOnIphoneAsync(bundleId);
        }
    }

    private void AutomationOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingSettingsUi || Controller is null)
        {
            return;
        }
        SaveAutomationPreferencesFromUi((int)Math.Round(AudioVolumeSlider.Value));
    }

    private void AudioVolumeSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_syncingSettingsUi || Controller is null)
        {
            return;
        }
        SaveAutomationPreferencesFromUi((int)Math.Round(e.NewValue));
    }

    private void SaveAutomationPreferencesFromUi(int volumePercent)
    {
        int vol = Math.Clamp(volumePercent, 0, 100);
        AudioVolumeHeaderText.Text = $"PC Audio Volume: {vol}%";
        Controller.UpdateAutomationSettings(
            AutoForwardAudioToggle.IsOn,
            AutoDimScreenToggle.IsOn,
            AutoLockOnStopToggle.IsOn,
            ForwardNotificationsToggle.IsOn,
            vol);
    }

    private void TailscaleOption_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingSettingsUi || Controller is null)
        {
            return;
        }

        PreferTailscaleToggle.IsEnabled = TailscaleEnabledToggle.IsOn;
        Controller.UpdateTailscaleSettings(
            TailscaleEnabledToggle.IsOn,
            PreferTailscaleToggle.IsOn,
            GetSelectedTailscaleIp());
    }

    private async void BtnTailscaleLogin_Click(object sender, RoutedEventArgs e)
    {
        bool installed = Controller.TailscaleStatus?.IsInstalled == true;
        _tailscaleAuthBusy = true;
        BtnTailscaleLogin.IsEnabled = false;
        TailscaleAuthBusyText.Text = installed
            ? "Complete authentication in your browser..."
            : "Installing Tailscale on Windows first, then opening login...";
        TailscaleAuthBusyText.Visibility = Visibility.Visible;
        try
        {
            var snap = await Controller.LoginTailscaleAsync(
                forceReauth: false,
                msg => DispatcherQueue.TryEnqueue(() => TailscaleAuthBusyText.Text = msg));

            if (snap.IsLoggedIn)
            {
                ShowBanner($"Tailscale signed in ({snap.AccountLabel ?? snap.SelfIpv4 ?? "Running"}).", IphoneControllerService.InfoBarSeverityKind.Success);
            }
        }
        catch (Exception ex)
        {
            ShowBanner($"Tailscale login interrupted: {ex.Message}", IphoneControllerService.InfoBarSeverityKind.Warning);
        }
        finally
        {
            _tailscaleAuthBusy = false;
            TailscaleAuthBusyText.Visibility = Visibility.Collapsed;
            RefreshTailscaleUi();
        }
    }

    private void TailscalePeerCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSettingsUi || Controller is null)
        {
            return;
        }

        if (TailscalePeerCombo.SelectedItem is TailscalePeerInfo peer)
        {
            Controller.UpdateTailscaleSettings(
                TailscaleEnabledToggle.IsOn,
                PreferTailscaleToggle.IsOn,
                peer.Ipv4);
        }
    }

    private void TailscaleDownloadLink_Click(Hyperlink sender, HyperlinkClickEventArgs args) =>
        LaunchUrl("https://tailscale.com/download");

    private async void BtnDeviceEditPin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is not FrameworkElement { Tag: string udid })
            {
                return;
            }

            var existing = Controller.Vault.LoadDevice(udid);
            string name = existing?.DeviceName ?? "iPhone";
            var res = await ShowSerializedDialogAsync(() =>
                PinPromptDialog.ShowAsync(Content.XamlRoot, name, udid, existing?.Pin, existing?.NoPin ?? false));
            if (res.Saved)
            {
                Controller.UpdateDevicePin(udid, res.Pin, res.NoPin);
            }
        }
        catch (Exception ex)
        {
            ShowBanner($"PIN update failed: {ex.Message}", IphoneControllerService.InfoBarSeverityKind.Warning);
        }
    }

    private async void BtnDeviceForget_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string udid })
        {
            return;
        }

        Control? ctrl = sender as Control;
        if (ctrl is not null) ctrl.IsEnabled = false;
        try
        {
            await Controller.ForgetDeviceAsync(udid);
            RefreshUiFromController();
        }
        catch (Exception ex)
        {
            // async void: an uncaught throw here tears down the process.
            ShowBanner($"Forget device failed: {ex.Message}", IphoneControllerService.InfoBarSeverityKind.Warning);
        }
        finally
        {
            if (!_closingStarted && ctrl is not null)
            {
                ctrl.IsEnabled = true;
            }
        }
    }

    private void BtnGetAppleDriver_Click(object sender, RoutedEventArgs e) => LaunchUrl(AppleDevicesStoreUrl);
    private void BtnGetHevc_Click(object sender, RoutedEventArgs e) => LaunchUrl(HevcStoreUrl);
    private void BtnGetH264_Click(object sender, RoutedEventArgs e) => LaunchUrl(MediaFeaturePackUrl);
    private void BtnGetVcRuntime_Click(object sender, RoutedEventArgs e) => LaunchUrl(VcRedistX64Url);
    private async void BtnRecheckEnv_Click(object sender, RoutedEventArgs e)
    {
        try { await Controller.RefreshEnvironmentAsync(); } catch { }
    }

    private static void LaunchUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private void InstallEndSessionHook()
    {
        try
        {
            _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (_hwnd != 0 && _prevWndProc == 0)
            {
                _wndProcDelegate = WindowProcHook;
                nint ptr = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate);
                _prevWndProc = SetWindowLongPtr(_hwnd, GwlpWndProc, ptr);
            }
            if (_hwnd != 0)
            {
                Controller.AttachClipboardWindowHandle(_hwnd);
                AddTrayIcon();
            }
        }
        catch
        {
        }
    }

    private void UninstallEndSessionHook()
    {
        try
        {
            Controller.DetachClipboardWindowHandle();
            RemoveTrayIcon();
            if (_hwnd != 0 && _prevWndProc != 0)
            {
                SetWindowLongPtr(_hwnd, GwlpWndProc, _prevWndProc);
                _prevWndProc = 0;
            }
        }
        catch
        {
        }
    }

    private nint WindowProcHook(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WmTrayIcon)
        {
            uint mouseMsg = (uint)(lParam & 0xFFFF);
            if (mouseMsg == TrayCallbackLButtonUp)
            {
                _ = ShowFromTrayAsync();
            }
            else if (mouseMsg == TrayCallbackRButtonUp)
            {
                ShowTrayContextMenu();
            }
            return 0;
        }
        if (msg == WmClipboardUpdate)
        {
            Controller.NotifyClipboardUpdatedFromWindowHook();
            return _prevWndProc != 0 ? CallWindowProc(_prevWndProc, hWnd, msg, wParam, lParam) : 0;
        }
        if (msg == WmSize && !_closingStarted && !_exitRequested && !_allowImmediateClose)
        {
            int size = (int)wParam;
            if (size == SizeMinimized)
            {
                if (!_hideToTrayInProgress)
                {
                    _ = Controller.PauseMirrorForMinimizeAsync();
                }
            }
            else
            {
                _ = Controller.ResumeMirrorFromMinimizeAsync();
            }
        }
        if (msg == WmQueryEndSession)
        {
            // Windows may still cancel the shutdown; just mark intent and let WM_ENDSESSION confirm.
            return _prevWndProc != 0 ? CallWindowProc(_prevWndProc, hWnd, msg, wParam, lParam) : 1;
        }
        if (msg == WmEndSession)
        {
            if (wParam != 0)
            {
                _exitRequested = true;
                Controller.ShutdownSynchronouslyOnExit(2200);
            }
            else
            {
                _exitRequested = false;
            }
        }
        return _prevWndProc != 0 ? CallWindowProc(_prevWndProc, hWnd, msg, wParam, lParam) : 0;
    }

    private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowImmediateClose || _exitRequested)
        {
            return;
        }

        // Close button minimizes to tray: stop mirror, hide window, keep notifications alive.
        args.Cancel = true;
        if (_hideToTrayInProgress)
        {
            return;
        }

        _ = HideToTrayAsync();
    }

    private async Task HideToTrayAsync()
    {
        if (_hideToTrayInProgress)
        {
            return;
        }
        _hideToTrayInProgress = true;
        int showGen = Volatile.Read(ref _showFromTrayGeneration);
        try
        {
            await Controller.DisconnectAsync();
        }
        catch
        {
        }
        // If the user clicked Show while disconnect was running, do not hide over that request.
        if (_hwnd != 0 && showGen == Volatile.Read(ref _showFromTrayGeneration))
        {
            ShowWindow(_hwnd, 0);
        }
        _hideToTrayInProgress = false;
    }

    public async Task ShowFromTrayAsync()
    {
        if (_closingStarted) return;
        Interlocked.Increment(ref _showFromTrayGeneration);
        try
        {
            if (_hwnd != 0)
            {
                ShowWindow(_hwnd, SwRestore);
                SetForegroundWindow(_hwnd);
            }
            Activate();
            if (RootNav.MenuItems.Count > 0)
            {
                RootNav.SelectedItem = RootNav.MenuItems[0];
            }
            await Controller.ResumeMirrorAsync();
            await Controller.ResumeMirrorFromMinimizeAsync();
        }
        catch
        {
        }
    }

    private void ShowTrayContextMenu()
    {
        try
        {
            nint menu = CreatePopupMenu();
            AppendMenu(menu, MfString, TrayMenuShow, "Show");
            AppendMenu(menu, MfString, TrayMenuExit, "Exit");
            GetCursorPos(out TrayPoint pt);
            if (_hwnd != 0)
            {
                SetForegroundWindow(_hwnd);
            }
            uint cmd = TrackPopupMenu(menu, TpmReturnCmd, pt.X, pt.Y, 0, _hwnd, nint.Zero);
            DestroyMenu(menu);
            if (cmd == TrayMenuShow)
            {
                _ = ShowFromTrayAsync();
            }
            else if (cmd == TrayMenuExit)
            {
                ExitFromTray();
            }
        }
        catch
        {
        }
    }

    private void ExitFromTray()
    {
        _exitRequested = true;
        RemoveTrayIcon();
        _allowImmediateClose = true;
        Close();
    }

    private void AddTrayIcon()
    {
        if (_trayIconAdded || _hwnd == 0) return;
        try
        {
            var nid = new NotifyIconData
            {
                cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
                hWnd = _hwnd,
                uID = TrayIconId,
                uFlags = NifMessage | NifIcon | NifTip,
                uCallbackMessage = (uint)WmTrayIcon,
                hIcon = _trayIconHandle = LoadImage(nint.Zero, Path.Combine(AppContext.BaseDirectory, "app.ico"), ImageIcon, 16, 16, LrLoadFromFile),
                szTip = "iPhone Fluent"
            };
            if (Shell_NotifyIcon(NimAdd, ref nid))
            {
                _trayIconAdded = true;
            }
            else if (_trayIconHandle != nint.Zero)
            {
                DestroyIcon(_trayIconHandle);
                _trayIconHandle = nint.Zero;
            }
        }
        catch
        {
        }
    }

    private void RemoveTrayIcon()
    {
        if (!_trayIconAdded) return;
        try
        {
            var nid = new NotifyIconData
            {
                cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
                hWnd = _hwnd,
                uID = TrayIconId
            };
            Shell_NotifyIcon(NimDelete, ref nid);
            _trayIconAdded = false;
        }
        catch
        {
        }
        finally
        {
            if (_trayIconHandle != nint.Zero)
            {
                try { DestroyIcon(_trayIconHandle); } catch { }
                _trayIconHandle = nint.Zero;
            }
        }
    }

    private void OnVideoSizeChanged((uint Width, uint Height) size)
    {
        _landscapeMode = size.Width > size.Height;
        _reanchorVerifyBudget = 2;
        FitWindowToVideoAspect();
        RefreshUiFromController();
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        _closingStarted = true;
        SetTailscalePollActive(false);
        CancelActiveTrackpadScroll(sendRelease: false);
        UninstallEndSessionHook();
        Controller.StateChanged -= RefreshUiFromController;
        Controller.PreferencesChanged -= LoadTailscalePreferencesToUi;
        Controller.NotificationActivationRequested -= ShowFromWindowsNotification;
        Controller.VideoSizeChanged -= OnVideoSizeChanged;
        Controller.EnvironmentChecked -= ApplyEnvironmentReport;
        Controller.BannerNotification -= ShowBanner;
        Controller.ShutdownSynchronouslyOnExit(_allowImmediateClose ? 800 : 2200);
        _ = Controller.DisposeAsync();
    }
}

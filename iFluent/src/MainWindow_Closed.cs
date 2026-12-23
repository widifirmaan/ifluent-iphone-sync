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
public partial class MainWindow
{
    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        Trace.Step("src/MainWindow_Closed.cs:23", "enter method");
        _closingStarted = true;
        Controller.StateChanged -= RefreshShellUi;
        Controller.BannerNotification -= ShowBanner;
        Controller.NotificationActivationRequested -= OnWindowsNotificationActivated;
        Controller.OpenNotificationRequested -= OnOpenNotificationRequested;
        SettingsPage.OnHidden();
        try { _tray?.Dispose(); } catch { }
        Controller.Mirror.DetachClipboardWindowHandle();
        Controller.ShutdownSynchronouslyOnExit(_allowImmediateClose ? 800 : 2200);
        _ = Controller.DisposeAsync();
    }
}

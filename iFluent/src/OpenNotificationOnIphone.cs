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
    private void OpenNotificationOnIphone(string? bundleId)
    {
        Trace.Step("src/OpenNotificationOnIphone.cs:23", "enter method");
        Trace.Step("src/OpenNotificationOnIphone.cs:24", "check if");
        if (_closingStarted) return;
        if (Controller.Mirror.IsConnected && !string.IsNullOrWhiteSpace(bundleId))
        {
            Trace.Step("src/OpenNotificationOnIphone.cs:26", "enter if");
            _ = Controller.Mirror.LaunchAppOnIphoneAsync(bundleId);
        }
    }
}

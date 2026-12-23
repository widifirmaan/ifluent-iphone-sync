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
    private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        Trace.Step("src/AppWindow_Closing.cs:23", "enter method");
        if (_allowImmediateClose || _exitRequested)
        {
            Trace.Step("src/AppWindow_Closing.cs:25", "enter if");
            return;
        }

        // Close button minimizes to tray: stop mirror, hide window, keep notifications alive.
        args.Cancel = true;
        Trace.Step("src/AppWindow_Closing.cs:31", "check if");
        if (_hideToTrayInProgress) return;
        _ = HideToTrayAsync();
    }
}

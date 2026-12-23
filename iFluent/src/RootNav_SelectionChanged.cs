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
    private void RootNav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        Trace.Step("src/RootNav_SelectionChanged.cs:23", "enter method");
        if (args.IsSettingsSelected)
        {
            Trace.Step("src/RootNav_SelectionChanged.cs:25", "enter if");
            ShowPage(showMirror: false, showNotifications: false, showSettings: true);
            return;
        }

        if (args.SelectedItemContainer is NavigationViewItem item && item.Tag is string tag)
        {
            Trace.Step("src/RootNav_SelectionChanged.cs:31", "enter if");
            ShowPage(showMirror: tag == "mirror", showNotifications: tag == "notifications", showSettings: false);
        }
    }
}

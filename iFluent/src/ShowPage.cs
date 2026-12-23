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
    private void ShowPage(bool showMirror, bool showNotifications, bool showSettings)
    {
        Trace.Step("src/ShowPage.cs:23", "enter method");
        if (!showMirror)
        {
            Trace.Step("src/ShowPage.cs:25", "enter if");
            MirrorPage.CancelActiveTrackpadScroll();
        }
        MirrorPage.Visibility = showMirror ? Visibility.Visible : Visibility.Collapsed;
        NotificationsPage.Visibility = showNotifications ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = showSettings ? Visibility.Visible : Visibility.Collapsed;

        if (showMirror)
        {
            Trace.Step("src/ShowPage.cs:33", "enter if");
            MirrorPage.OnShown();
        }
        else
        {
            Trace.Step("src/ShowPage.cs:37", "enter else");
            MirrorPage.OnHidden();
        }
        if (showNotifications)
        {
            Trace.Step("src/ShowPage.cs:41", "enter if");
            NotificationsPage.RefreshUi();
        }
        if (showSettings)
        {
            Trace.Step("src/ShowPage.cs:45", "enter if");
            SettingsPage.OnShown();
        }
        else
        {
            Trace.Step("src/ShowPage.cs:49", "enter else");
            SettingsPage.OnHidden();
        }
    }
}

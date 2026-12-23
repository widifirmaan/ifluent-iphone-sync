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
    private void DismissOrAdvanceCenterAlert()
    {
        Trace.Step("src/DismissOrAdvanceCenterAlert.cs:23", "enter method");
        _currentAlertIsConnectionNotice = false;
        _pendingBannerActionUrl = null;
        CenterAlertModal.ShowSecondary = false;

        if (_alertQueue.TryDequeue(out var next))
        {
            Trace.Step("src/DismissOrAdvanceCenterAlert.cs:29", "enter if");
            PresentCenterAlert(next.Message, next.Kind);
            return;
        }

        CenterAlertModal.Visibility = Visibility.Collapsed;
        RefreshShellUi();
        if (_alertQueue.TryDequeue(out var afterRefresh))
        {
            Trace.Step("src/DismissOrAdvanceCenterAlert.cs:37", "enter if");
            PresentCenterAlert(afterRefresh.Message, afterRefresh.Kind);
        }
    }
}

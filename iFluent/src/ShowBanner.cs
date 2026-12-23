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
    private void ShowBanner(string message, BannerKind kind)
    {
        Trace.Step("src/ShowBanner.cs:23", "enter method");
        Trace.Step("src/ShowBanner.cs:24", "check if");
        if (string.IsNullOrWhiteSpace(message)) return;

        // Success/Info never block the UI with a modal: show them in the non-blocking status strip.
        if (kind is BannerKind.Success or BannerKind.Info)
        {
            Trace.Step("src/ShowBanner.cs:28", "enter if");
            StatusInfoBar.Severity = kind == BannerKind.Success ? InfoBarSeverity.Success : InfoBarSeverity.Informational;
            StatusInfoBar.Title = kind == BannerKind.Success ? "Done" : "Info";
            StatusInfoBar.Message = message;
            StatusInfoBar.IsOpen = true;
            return;
        }

        if (_alertQueue.Count >= 16)
        {
            Trace.Step("src/ShowBanner.cs:37", "enter if");
            _alertQueue.Dequeue();
        }
        bool sameVisible = CenterAlertModal.Visibility == Visibility.Visible &&
                           string.Equals(CenterAlertModal.Message, message, StringComparison.Ordinal);
        if (!sameVisible && !_alertQueue.Any(x => string.Equals(x.Message, message, StringComparison.Ordinal)))
        {
            _alertQueue.Enqueue((message, kind));
        }
        if (CenterAlertModal.Visibility != Visibility.Visible && _alertQueue.TryDequeue(out var next))
        {
            Trace.Step("src/ShowBanner.cs:47", "enter if");
            PresentCenterAlert(next.Message, next.Kind);
        }
    }
}

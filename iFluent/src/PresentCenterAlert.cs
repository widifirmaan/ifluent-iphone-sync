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
    private void PresentCenterAlert(string message, BannerKind kind)
    {
        Trace.Step("src/PresentCenterAlert.cs:23", "enter method");
        _currentAlertKind = kind;
        _currentAlertIsConnectionNotice =
            message.Contains("Lost connection", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Could not connect", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Connect failed", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Wi-Fi connect failed", StringComparison.OrdinalIgnoreCase);

        if (kind == BannerKind.Error)
        {
            Trace.Step("src/PresentCenterAlert.cs:32", "enter if");
            CenterAlertModal.Title = "Connection Error";
            CenterAlertModal.Glyph = "\uEA39";
            CenterAlertModal.GlyphBrush = AlertErrorBrush;
        }
        else if (message.Contains("Lost connection", StringComparison.OrdinalIgnoreCase))
        {
            Trace.Step("src/PresentCenterAlert.cs:38", "enter else if");
            CenterAlertModal.Title = "Connection Lost";
            CenterAlertModal.Glyph = "\uE7BA";
            CenterAlertModal.GlyphBrush = AlertWarnBrush;
        }
        else if (message.Contains("Could not connect", StringComparison.OrdinalIgnoreCase))
        {
            Trace.Step("src/PresentCenterAlert.cs:44", "enter else if");
            CenterAlertModal.Title = "Unable to Connect";
            CenterAlertModal.Glyph = "\uE7BA";
            CenterAlertModal.GlyphBrush = AlertWarnBrush;
        }
        else
        {
            Trace.Step("src/PresentCenterAlert.cs:50", "enter else");
            CenterAlertModal.Title = "Alert";
            CenterAlertModal.Glyph = "\uE7BA";
            CenterAlertModal.GlyphBrush = AlertWarnBrush;
        }

        CenterAlertModal.Message = message;
        _pendingBannerActionUrl = null;
        if (message.Contains("usbmuxd", StringComparison.OrdinalIgnoreCase))
        {
            Trace.Step("src/PresentCenterAlert.cs:59", "enter if");
            CenterAlertModal.SecondaryText = "Get Apple Devices";
            _pendingBannerActionUrl = "https://apps.microsoft.com/detail/9np83lwlpz9k";
            CenterAlertModal.ShowSecondary = true;
        }
        else if (message.Contains("HEVC", StringComparison.OrdinalIgnoreCase))
        {
            Trace.Step("src/PresentCenterAlert.cs:65", "enter else if");
            CenterAlertModal.SecondaryText = "Get HEVC Extension";
            _pendingBannerActionUrl = "ms-windows-store://pdp/?ProductId=9n4wgh0z6vhq";
            CenterAlertModal.ShowSecondary = true;
        }
        else
        {
            Trace.Step("src/PresentCenterAlert.cs:71", "enter else");
            CenterAlertModal.ShowSecondary = false;
        }

        CenterAlertModal.PrimaryText = "OK";
        CenterAlertModal.ShowPrimary = true;
        CenterAlertModal.Visibility = Visibility.Visible;
    }
}

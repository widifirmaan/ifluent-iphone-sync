using System.Diagnostics;
using iFluent.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace iFluent.Pages.Settings;

// The settings page view: active session, requirement checks, automation toggles, Tailscale and session log.
public partial class SettingsPage
{
    private async void RailDisconnectBtn_Click(object sender, RoutedEventArgs e)
    {
        Trace.Step("src/Pages/Settings/RailDisconnectBtn_Click.cs:15", "enter method");
        Trace.Step("src/Pages/Settings/RailDisconnectBtn_Click.cs:16", "check if");
        if (_app is null) return;
        try { await _app.Mirror.DisconnectAsync(); }
        catch (Exception ex) { _app.RaiseBanner($"Disconnect error: {ex.Message}", BannerKind.Warning); }
    }
}

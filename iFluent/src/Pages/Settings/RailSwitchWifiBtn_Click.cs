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
    private async void RailSwitchWifiBtn_Click(object sender, RoutedEventArgs e)
    {
        Trace.Step("src/Pages/Settings/RailSwitchWifiBtn_Click.cs:15", "enter method");
        Trace.Step("src/Pages/Settings/RailSwitchWifiBtn_Click.cs:16", "check if");
        if (_app is null) return;
        _host?.ShowMirrorPage();
        string? udid = _app.Mirror.CurrentDevice?.Udid
            ?? _app.SavedDevices.FirstOrDefault(d => d.HasRemotePairing)?.Udid;
        if (udid is not null)
        {
            Trace.Step("src/Pages/Settings/RailSwitchWifiBtn_Click.cs:21", "enter if");
            try { await _app.Mirror.ConnectWifiManualAsync(udid); }
            catch (Exception ex) { _app.RaiseBanner($"Wi-Fi connect failed: {ex.Message}", BannerKind.Warning); }
        }
    }
}

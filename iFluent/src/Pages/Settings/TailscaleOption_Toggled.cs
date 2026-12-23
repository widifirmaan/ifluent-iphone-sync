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
    private void TailscaleOption_Toggled(object sender, RoutedEventArgs e)
    {
        Trace.Step("src/Pages/Settings/TailscaleOption_Toggled.cs:15", "enter method");
        Trace.Step("src/Pages/Settings/TailscaleOption_Toggled.cs:16", "check if");
        if (_syncingUi || _app is null) return;
        PreferTailscaleToggle.IsEnabled = TailscaleEnabledToggle.IsOn;
        _app.UpdateTailscaleSettings(
            TailscaleEnabledToggle.IsOn,
            PreferTailscaleToggle.IsOn,
            GetSelectedTailscaleIp());
    }
}

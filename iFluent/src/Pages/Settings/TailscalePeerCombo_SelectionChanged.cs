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
    private void TailscalePeerCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        Trace.Step("src/Pages/Settings/TailscalePeerCombo_SelectionChanged.cs:15", "enter method");
        Trace.Step("src/Pages/Settings/TailscalePeerCombo_SelectionChanged.cs:16", "check if");
        if (_syncingUi || _app is null) return;
        if (TailscalePeerCombo.SelectedItem is TailscalePeerInfo peer)
        {
            Trace.Step("src/Pages/Settings/TailscalePeerCombo_SelectionChanged.cs:18", "enter if");
            _app.UpdateTailscaleSettings(
                TailscaleEnabledToggle.IsOn,
                PreferTailscaleToggle.IsOn,
                peer.Ipv4);
        }
    }
}

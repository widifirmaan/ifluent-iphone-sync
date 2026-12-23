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
    private void SyncSelectedTailscalePeerCombo()
    {
        Trace.Step("src/Pages/Settings/SyncSelectedTailscalePeerCombo.cs:15", "enter method");
        Trace.Step("src/Pages/Settings/SyncSelectedTailscalePeerCombo.cs:16", "check if");
        if (_app is null) return;
        string? savedIp = _app.Preferences.Current.DefaultTailscaleIp;
        var match = !string.IsNullOrWhiteSpace(savedIp)
            ? _app.TailscalePeers.FirstOrDefault(p => string.Equals(p.Ipv4, savedIp, StringComparison.OrdinalIgnoreCase))
            : null;
        if (!ReferenceEquals(TailscalePeerCombo.SelectedItem, match))
        {
            Trace.Step("src/Pages/Settings/SyncSelectedTailscalePeerCombo.cs:22", "enter if");
            bool prev = _syncingUi;
            _syncingUi = true;
            try { TailscalePeerCombo.SelectedItem = match; }
            finally { _syncingUi = prev; }
        }
    }
}

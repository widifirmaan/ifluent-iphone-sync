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
    private void SetTailscalePollActive(bool active)
    {
        Trace.Step("src/Pages/Settings/SetTailscalePollActive.cs:15", "enter method");
        if (!active)
        {
            Trace.Step("src/Pages/Settings/SetTailscalePollActive.cs:17", "enter if");
            _tailscalePollTimer?.Stop();
            return;
        }
        if (_tailscalePollTimer is null)
        {
            Trace.Step("src/Pages/Settings/SetTailscalePollActive.cs:22", "enter if");
            _tailscalePollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _tailscalePollTimer.Tick += async (_, _) =>
            {
                if (_app is null || !_isVisible || _tailscalePollBusy || _tailscaleAuthBusy)
                {
                    Trace.Step("src/Pages/Settings/SetTailscalePollActive.cs:27", "enter if");
                    return;
                }
                _tailscalePollBusy = true;
                try { await _app.RefreshTailscaleAsync(); }
                catch { }
                finally { _tailscalePollBusy = false; }
            };
        }
        _tailscalePollTimer.Start();
    }
}

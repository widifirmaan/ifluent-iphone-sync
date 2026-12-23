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
    private void RefreshTailscaleUi()
    {
        Trace.Step("src/Pages/Settings/RefreshTailscaleUi.cs:15", "enter method");
        Trace.Step("src/Pages/Settings/RefreshTailscaleUi.cs:16", "check if");
        if (_app is null) return;
        var ts = _app.TailscaleStatus;
        BtnTailscaleLogin.IsEnabled = (ts?.IsLoggedIn != true) && !_tailscaleAuthBusy;
        Trace.Step("src/Pages/Settings/RefreshTailscaleUi.cs:19", "check if");
        if (ts is null) return;
        _lastAppliedTailscale = ts;

        TailscaleAccountSummaryText.Text = ts.SummaryText;
        TailscaleStateBadgeText.Text = ts.BackendState;
        TailscaleStateBadge.Background = !ts.IsInstalled
            ? TailscaleOfflineBrush
            : (ts.IsLoggedIn ? TailscaleConnectedBrush : TailscaleWarnBrush);
        TailscaleStateBadgeText.Foreground = WhiteBrush;
        BtnTailscaleLogin.Content = "Login";
        BtnTailscaleLogin.IsEnabled = !ts.IsLoggedIn && !_tailscaleAuthBusy;
        SyncSelectedTailscalePeerCombo();
    }
}

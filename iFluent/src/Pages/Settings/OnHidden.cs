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
    public void OnHidden()
    {
        Trace.Step("src/Pages/Settings/OnHidden.cs:15", "enter method");
        Trace.Step("src/Pages/Settings/OnHidden.cs:16", "check if");
        if (_app is null) return;
        _isVisible = false;
        _app.StateChanged -= RefreshUi;
        _app.PreferencesChanged -= LoadPreferencesToUi;
        _app.EnvironmentChecked -= ApplyEnvironmentReport;
        SetTailscalePollActive(false);
    }
}

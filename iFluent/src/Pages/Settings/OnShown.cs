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
    public void OnShown()
    {
        Trace.Step("src/Pages/Settings/OnShown.cs:15", "enter method");
        Trace.Step("src/Pages/Settings/OnShown.cs:16", "check if");
        if (_app is null) return;
        _isVisible = true;
        _app.StateChanged += RefreshUi;
        _app.PreferencesChanged += LoadPreferencesToUi;
        _app.EnvironmentChecked += ApplyEnvironmentReport;
        LoadPreferencesToUi();
        RefreshUi();
        _ = _app.RefreshEnvironmentAsync();
        _ = _app.RefreshTailscaleAsync();
        SetTailscalePollActive(true);
    }
}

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
    private void AutomationOption_Changed(object sender, RoutedEventArgs e)
    {
        Trace.Step("src/Pages/Settings/AutomationOption_Changed.cs:15", "enter method");
        Trace.Step("src/Pages/Settings/AutomationOption_Changed.cs:16", "check if");
        if (_syncingUi || _app is null) return;
        SaveAutomationPreferencesFromUi((int)Math.Round(AudioVolumeSlider.Value));
    }
}

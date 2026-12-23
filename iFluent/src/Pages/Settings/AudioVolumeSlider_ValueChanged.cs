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
    private void AudioVolumeSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        Trace.Step("src/Pages/Settings/AudioVolumeSlider_ValueChanged.cs:15", "enter method");
        Trace.Step("src/Pages/Settings/AudioVolumeSlider_ValueChanged.cs:16", "check if");
        if (_syncingUi || _app is null) return;
        SaveAutomationPreferencesFromUi((int)Math.Round(e.NewValue));
    }
}

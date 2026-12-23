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
    private void SaveAutomationPreferencesFromUi(int volumePercent)
    {
        Trace.Step("src/Pages/Settings/SaveAutomationPreferencesFromUi.cs:15", "enter method");
        Trace.Step("src/Pages/Settings/SaveAutomationPreferencesFromUi.cs:16", "check if");
        if (_app is null) return;
        int vol = Math.Clamp(volumePercent, 0, 100);
        AudioVolumeHeaderText.Text = $"PC Audio Volume: {vol}%";
        _app.UpdateAutomationSettings(
            AutoForwardAudioToggle.IsOn,
            AutoDimScreenToggle.IsOn,
            AutoLockOnStopToggle.IsOn,
            ForwardNotificationsToggle.IsOn,
            vol);
    }
}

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
    private async void BtnDeviceEditPin_Click(object sender, RoutedEventArgs e)
    {
        Trace.Step("src/Pages/Settings/BtnDeviceEditPin_Click.cs:15", "enter method");
        if (_app is null || _host is null || sender is not FrameworkElement { Tag: string udid }) return;
        try
        {
            Trace.Step("src/Pages/Settings/BtnDeviceEditPin_Click.cs:18", "enter try");
            var existing = _app.Vault.LoadDevice(udid);
            string name = existing?.DeviceName ?? "iPhone";
            var res = await _host.ShowPinDialogAsync(name, udid, existing?.Pin, existing?.NoPin ?? false);
            if (res.Saved)
            {
                Trace.Step("src/Pages/Settings/BtnDeviceEditPin_Click.cs:23", "enter if");
                _app.UpdateDevicePin(udid, res.Pin, res.NoPin);
            }
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Settings/BtnDeviceEditPin_Click.cs:28", "enter catch");
            _app.RaiseBanner($"PIN update failed: {ex.Message}", BannerKind.Warning);
        }
    }
}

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
    private async void BtnDeviceForget_Click(object sender, RoutedEventArgs e)
    {
        Trace.Step("src/Pages/Settings/BtnDeviceForget_Click.cs:15", "enter method");
        if (_app is null || sender is not FrameworkElement { Tag: string udid }) return;
        Control? ctrl = sender as Control;
        Trace.Step("src/Pages/Settings/BtnDeviceForget_Click.cs:18", "check if");
        if (ctrl is not null) ctrl.IsEnabled = false;
        try
        {
            Trace.Step("src/Pages/Settings/BtnDeviceForget_Click.cs:20", "enter try");
            Trace.Step("src/Pages/Settings/BtnDeviceForget_Click.cs:21", "before await");
            await _app.ForgetDeviceAsync(udid);
            RefreshUi();
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Settings/BtnDeviceForget_Click.cs:25", "enter catch");
            _app.RaiseBanner($"Forget device failed: {ex.Message}", BannerKind.Warning);
        }
        finally
        {
            Trace.Step("src/Pages/Settings/BtnDeviceForget_Click.cs:29", "enter finally");
            if (ctrl is not null)
            {
                Trace.Step("src/Pages/Settings/BtnDeviceForget_Click.cs:31", "enter if");
                ctrl.IsEnabled = true;
            }
        }
    }
}

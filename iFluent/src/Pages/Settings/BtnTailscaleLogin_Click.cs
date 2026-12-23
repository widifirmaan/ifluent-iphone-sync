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
    private async void BtnTailscaleLogin_Click(object sender, RoutedEventArgs e)
    {
        Trace.Step("src/Pages/Settings/BtnTailscaleLogin_Click.cs:15", "enter method");
        Trace.Step("src/Pages/Settings/BtnTailscaleLogin_Click.cs:16", "check if");
        if (_app is null) return;
        bool installed = _app.TailscaleStatus?.IsInstalled == true;
        _tailscaleAuthBusy = true;
        BtnTailscaleLogin.IsEnabled = false;
        TailscaleAuthBusyText.Text = installed
            ? "Complete authentication in your browser..."
            : "Installing Tailscale on Windows first, then opening login...";
        TailscaleAuthBusyText.Visibility = Visibility.Visible;
        try
        {
            Trace.Step("src/Pages/Settings/BtnTailscaleLogin_Click.cs:25", "enter try");
            var snap = await _app.LoginTailscaleAsync(
                forceReauth: false,
                msg => DispatcherQueue.TryEnqueue(() => TailscaleAuthBusyText.Text = msg));
            if (snap.IsLoggedIn)
            {
                Trace.Step("src/Pages/Settings/BtnTailscaleLogin_Click.cs:30", "enter if");
                _app.RaiseBanner($"Tailscale signed in ({snap.AccountLabel ?? snap.SelfIpv4 ?? "Running"}).", BannerKind.Success);
            }
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Settings/BtnTailscaleLogin_Click.cs:35", "enter catch");
            _app.RaiseBanner($"Tailscale login interrupted: {ex.Message}", BannerKind.Warning);
        }
        finally
        {
            Trace.Step("src/Pages/Settings/BtnTailscaleLogin_Click.cs:39", "enter finally");
            _tailscaleAuthBusy = false;
            TailscaleAuthBusyText.Visibility = Visibility.Collapsed;
            RefreshTailscaleUi();
        }
    }
}

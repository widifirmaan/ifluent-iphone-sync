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
    private void BtnGetAppleDriver_Click(object sender, RoutedEventArgs e) => LaunchUrl(AppleDevicesStoreUrl);
}

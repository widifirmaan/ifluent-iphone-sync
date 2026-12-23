using System.Collections.ObjectModel;
using System.Net.NetworkInformation;
using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Usbmux;
using Microsoft.UI.Dispatching;

namespace iFluent.Services;

// Application-level state shared by every page: vault, preferences, Tailscale, log, ANCS server, Bluetooth pairing.
// Owns the USB watcher loop and exposes settings/notification actions to the Settings and Notifications pages.
public partial class AppController
{
    public async Task<EnvironmentReport> RefreshEnvironmentAsync()
    {
        var report = await EnvironmentCheck.ProbeAsync(_lifetimeCts.Token).ConfigureAwait(false);
        UiThread.Post(_ui, () => EnvironmentChecked?.Invoke(report));
        return report;
    }
}

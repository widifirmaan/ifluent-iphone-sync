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
    public async Task<TailscaleStatusSnapshot> RefreshTailscaleAsync()
    {
        var snap = await _tailscale.RefreshStatusAsync(_lifetimeCts.Token).ConfigureAwait(false);
        ApplyTailscaleSnapshot(snap);
        return snap;
    }
}

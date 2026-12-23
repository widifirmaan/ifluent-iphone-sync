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
    public async Task<TailscaleStatusSnapshot> LoginTailscaleAsync(bool forceReauth, Action<string>? onStatus = null)
    {
        var snap = await _tailscale.LoginAsync(forceReauth, onStatus, _lifetimeCts.Token).ConfigureAwait(false);
        ApplyTailscaleSnapshot(snap);
        Log($"[Tailscale] Auth state: {snap.BackendState} ({snap.AccountLabel ?? "none"})");
        return snap;
    }
}

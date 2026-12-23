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
    private void ApplyTailscaleSnapshot(TailscaleStatusSnapshot snap)
    {
        _tailscaleStatus = snap;
        UiThread.Post(_ui, () =>
        {
            if (!TailscalePeers.SequenceEqual(snap.Peers))
            {
                TailscalePeers.Clear();
                foreach (var peer in snap.Peers)
                {
                    TailscalePeers.Add(peer);
                }
            }
            RaiseStateChanged();
        });
    }
}

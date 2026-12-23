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
    public void UpdateDevicePin(string udid, string? pin, bool noPin)
    {
        _vault.SaveDevicePin(udid, pin, noPin);
        RefreshSavedDevices();
        Log($"[Vault] Updated DPAPI PIN preference for {ShortUdid(udid)}.");
    }
}

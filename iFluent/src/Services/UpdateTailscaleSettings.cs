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
    public void UpdateTailscaleSettings(bool enabled, bool preferOverLan, string? tailscaleIp)
    {
        string? cleaned = string.IsNullOrWhiteSpace(tailscaleIp) ? null : tailscaleIp.Trim();
        _preferences.Update(p => p with
        {
            TailscaleEnabled = enabled,
            PreferTailscaleOverLan = preferOverLan,
            DefaultTailscaleIp = cleaned
        });

        if (cleaned is not null)
        {
            foreach (var dev in _vault.ListDevices())
            {
                _vault.UpdateTailscaleEndpoint(dev.Udid, cleaned, preferOverLan);
            }
            RefreshSavedDevices();
        }
        RaisePreferencesChanged();
        RaiseStateChanged();
    }
}

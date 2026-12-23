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
    public async Task ForgetDeviceAsync(string udid)
    {
        var rec = _vault.LoadDevice(udid);
        string? btMac = rec?.BluetoothMac;
        string? devName = !string.IsNullOrWhiteSpace(rec?.DeviceName) ? rec.DeviceName : Mirror.CurrentDevice?.Name;

        bool isActive = string.Equals(Mirror.CurrentDevice?.Udid, udid, StringComparison.OrdinalIgnoreCase);
        if (isActive)
        {
            Onboarding.CancelInFlightFlow(resetDeclinedFlag: true);
            await Mirror.DisconnectAsync().ConfigureAwait(false);
        }

        _vault.DeleteDevice(udid);
        Notifications.SetTargetDeviceHint(null, null);
        await Notifications.ForgetDeviceAsync(btMac, devName, _lifetimeCts.Token).ConfigureAwait(false);
        RefreshSavedDevices();
        Log($"[Vault] Forgot device {ShortUdid(udid)} (credentials, Bluetooth, and notifications cleared).");
        RaiseStateChanged();
    }
}

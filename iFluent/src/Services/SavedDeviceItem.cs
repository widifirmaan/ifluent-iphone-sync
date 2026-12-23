using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Security;

namespace iFluent.Services;

// One saved iPhone as shown in Settings -> Active Session.
public sealed record SavedDeviceItem(
    string Udid,
    string DisplayName,
    string Model,
    string WifiEndpoint,
    string TailscaleEndpoint,
    string PinStatus,
    bool HasRemotePairing)
{
    public static SavedDeviceItem FromRecord(StoredDeviceRecord rec, ConnectedDeviceInfo? activeDevice)
    {
        string pinStatus = rec.NoPin
            ? "No PIN (auto-unlock off)"
            : (!string.IsNullOrEmpty(rec.Pin) ? "Protected (DPAPI)" : "Not configured");

        bool isThisActive = activeDevice is not null &&
            string.Equals(activeDevice.Udid, rec.Udid, StringComparison.OrdinalIgnoreCase);

        string wifi = isThisActive
            ? (activeDevice!.Transport == ConnectionTransportKind.Wifi && !string.IsNullOrWhiteSpace(activeDevice.WifiIp)
                ? activeDevice.WifiIp
                : activeDevice.Transport == ConnectionTransportKind.Usb ? "USB CoreDevice" : "Dynamic")
            : "Dynamic (Wi-Fi Lokal)";

        string ts = isThisActive &&
            activeDevice!.Transport == ConnectionTransportKind.Tailscale &&
            !string.IsNullOrWhiteSpace(activeDevice.WifiIp)
            ? activeDevice.WifiIp
            : "Dynamic (Tailscale)";

        return new SavedDeviceItem(
            rec.Udid,
            string.IsNullOrWhiteSpace(rec.DeviceName) ? "iPhone" : rec.DeviceName,
            string.IsNullOrWhiteSpace(rec.DeviceModel) ? "iPhone" : rec.DeviceModel,
            wifi,
            ts,
            pinStatus,
            rec.RemotePairingIdentity is not null);
    }
}

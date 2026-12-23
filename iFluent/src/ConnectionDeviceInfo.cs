namespace IphoneFluent.AppleProtocol;

public enum ConnectionTransportKind
{
    Usb,
    Wifi,
    Tailscale
}

public sealed record ConnectedDeviceInfo(
    string Udid,
    string Name,
    string Model,
    string ProductVersion,
    ulong Ecid,
    ConnectionTransportKind Transport,
    string? WifiIp,
    bool DeveloperModeEnabled,
    string? BluetoothMac = null);

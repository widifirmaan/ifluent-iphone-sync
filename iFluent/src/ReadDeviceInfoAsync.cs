using IphoneFluent.AppleProtocol.Lockdown;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.RemotePairing;
using IphoneFluent.AppleProtocol.RemoteXpc;
using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Tunnel;
using IphoneFluent.AppleProtocol.Usbmux;

namespace iFluent;

public sealed partial class PairingFlow
{
    private async Task<UsbDeviceInfo> ReadDeviceInfoAsync(LockdownClient lockdown, CancellationToken ct)
    {
        Trace.Step("src/ReadDeviceInfoAsync.cs:14", "enter method");
        // Proses ini membaca key DeviceName, ProductType, ProductVersion, UniqueChipID, dan BluetoothAddress.
        // Jika salah satu key tidak ada, dipakai nilai default (misal "iPhone" / "18.0" / 0).
        Report(PairingStep.DeviceInfo, 20, "Reading iPhone details...");
        async Task<string?> GetAsync(string key) =>
            (await lockdown.TryGetValueAsync(key, null, ct).ConfigureAwait(false))?.AsString();

        return new UsbDeviceInfo(
            Name: await GetAsync("DeviceName").ConfigureAwait(false) ?? "iPhone",
            ProductType: await GetAsync("ProductType").ConfigureAwait(false) ?? "iPhone",
            ProductVersion: await GetAsync("ProductVersion").ConfigureAwait(false) ?? "18.0",
            Ecid: (await lockdown.TryGetValueAsync("UniqueChipID", null, ct).ConfigureAwait(false))?.AsUInt64() ?? 0,
            BluetoothMac: await GetAsync("BluetoothAddress").ConfigureAwait(false));
    }
}

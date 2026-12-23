using System.Globalization;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using IphoneFluent.AppleProtocol.Services.Ancs;

namespace iFluent;

// Windows Bluetooth pairing for an iPhone discovered over USB.
// Handles Classic + BLE AssociationEndpoint pairing, CTKD settle, ANCS GATT readiness check, repair and unpair helpers.
public sealed partial class BluetoothPairing
{
    private static async Task<DeviceInformation?> TryGetBleAepByAddressAsync(ulong btAddr, CancellationToken ct)
    {
        Trace.Step("src/TryGetBleAepByAddressAsync.cs:15", "enter method");
        try
        {
            Trace.Step("src/TryGetBleAepByAddressAsync.cs:17", "enter try");
            using var ble = await BluetoothLEDevice.FromBluetoothAddressAsync(btAddr).AsTask(ct).ConfigureAwait(false);
            if (ble is null || string.IsNullOrWhiteSpace(ble.DeviceId))
            {
                Trace.Step("src/TryGetBleAepByAddressAsync.cs:20", "enter if");
                return null;
            }
            return await DeviceInformation
                .CreateFromIdAsync(ble.DeviceId, Array.Empty<string>(), DeviceInformationKind.AssociationEndpoint)
                .AsTask(ct).ConfigureAwait(false);
        }
        catch
        {
            Trace.Step("src/TryGetBleAepByAddressAsync.cs:28", "enter catch");
            return null;
        }
    }
}

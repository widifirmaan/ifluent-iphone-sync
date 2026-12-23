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
    private static async Task<DeviceInformation?> TryGetClassicAepByAddressAsync(ulong btAddr, CancellationToken ct)
    {
        Trace.Step("src/TryGetClassicAepByAddressAsync.cs:15", "enter method");
        try
        {
            Trace.Step("src/TryGetClassicAepByAddressAsync.cs:17", "enter try");
            using var classic = await BluetoothDevice.FromBluetoothAddressAsync(btAddr).AsTask(ct).ConfigureAwait(false);
            if (classic is null || string.IsNullOrWhiteSpace(classic.DeviceId))
            {
                Trace.Step("src/TryGetClassicAepByAddressAsync.cs:20", "enter if");
                return null;
            }
            return await DeviceInformation
                .CreateFromIdAsync(classic.DeviceId, Array.Empty<string>(), DeviceInformationKind.AssociationEndpoint)
                .AsTask(ct).ConfigureAwait(false);
        }
        catch
        {
            Trace.Step("src/TryGetClassicAepByAddressAsync.cs:28", "enter catch");
            return null;
        }
    }
}

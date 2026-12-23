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
    // Proses ini mengumpulkan AssociationEndpoint Bluetooth (Classic + BLE) yang cocok dengan device id / MAC / nama.
    public static async Task<List<DeviceInformation>> ResolvePairedBluetoothEndpointsAsync(
        string? activeBleDeviceId,
        string? bluetoothMac,
        string? deviceName,
        CancellationToken ct)
    {
        Trace.Step("src/ResolvePairedBluetoothEndpointsAsync.cs:20", "enter method");
        var byId = new Dictionary<string, DeviceInformation>(StringComparer.OrdinalIgnoreCase);

        static async Task TryAddAsync(Dictionary<string, DeviceInformation> map, string? id, CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(id) || map.ContainsKey(id))
            {
                Trace.Step("src/ResolvePairedBluetoothEndpointsAsync.cs:26", "enter if");
                return;
            }
            try
            {
                Trace.Step("src/ResolvePairedBluetoothEndpointsAsync.cs:30", "enter try");
                DeviceInformation? aep = await DeviceInformation
                    .CreateFromIdAsync(id, Array.Empty<string>(), DeviceInformationKind.AssociationEndpoint)
                    .AsTask(token).ConfigureAwait(false);
                if (aep is not null)
                {
                    Trace.Step("src/ResolvePairedBluetoothEndpointsAsync.cs:35", "enter if");
                    map[aep.Id] = aep;
                }
            }
            catch
            {
                Trace.Step("src/ResolvePairedBluetoothEndpointsAsync.cs:40", "enter catch");
            }
        }

        Trace.Step("src/ResolvePairedBluetoothEndpointsAsync.cs:44", "before await");
        await TryAddAsync(byId, activeBleDeviceId, ct).ConfigureAwait(false);

        string? macHex = null;
        string? macColon = null;
        if (TryParseBluetoothAddress(bluetoothMac, out ulong btAddr))
        {
            Trace.Step("src/ResolvePairedBluetoothEndpointsAsync.cs:49", "enter if");
            macHex = btAddr.ToString("x12", CultureInfo.InvariantCulture);
            macColon = string.Join(':', Enumerable.Range(0, 6).Select(i => macHex.Substring(i * 2, 2)));

            try
            {
                Trace.Step("src/ResolvePairedBluetoothEndpointsAsync.cs:54", "enter try");
                using var ble = await BluetoothLEDevice.FromBluetoothAddressAsync(btAddr).AsTask(ct).ConfigureAwait(false);
                Trace.Step("src/ResolvePairedBluetoothEndpointsAsync.cs:56", "before await");
                await TryAddAsync(byId, ble?.DeviceId, ct).ConfigureAwait(false);
            }
            catch
            {
                Trace.Step("src/ResolvePairedBluetoothEndpointsAsync.cs:59", "enter catch");
            }

            try
            {
                Trace.Step("src/ResolvePairedBluetoothEndpointsAsync.cs:63", "enter try");
                using var classic = await BluetoothDevice.FromBluetoothAddressAsync(btAddr).AsTask(ct).ConfigureAwait(false);
                Trace.Step("src/ResolvePairedBluetoothEndpointsAsync.cs:65", "before await");
                await TryAddAsync(byId, classic?.DeviceId, ct).ConfigureAwait(false);
            }
            catch
            {
                Trace.Step("src/ResolvePairedBluetoothEndpointsAsync.cs:68", "enter catch");
            }
        }

        string? trimmedName = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName.Trim();
        string[] selectors =
        [
            BluetoothLEDevice.GetDeviceSelectorFromPairingState(true),
            BluetoothDevice.GetDeviceSelectorFromPairingState(true)
        ];

        foreach (string selector in selectors)
        {
            Trace.Step("src/ResolvePairedBluetoothEndpointsAsync.cs:80", "enter foreach");
            try
            {
                Trace.Step("src/ResolvePairedBluetoothEndpointsAsync.cs:82", "enter try");
                var found = await DeviceInformation.FindAllAsync(selector).AsTask(ct).ConfigureAwait(false);
                foreach (DeviceInformation di in found)
                {
                    Trace.Step("src/ResolvePairedBluetoothEndpointsAsync.cs:85", "enter foreach");
                    bool macMatch = (macColon is not null && di.Id.Contains(macColon, StringComparison.OrdinalIgnoreCase))
                        || (macHex is not null && di.Id.Replace(":", "", StringComparison.Ordinal).Contains(macHex, StringComparison.OrdinalIgnoreCase));
                    bool nameMatch = trimmedName is not null
                        && !string.IsNullOrWhiteSpace(di.Name)
                        && string.Equals(di.Name.Trim(), trimmedName, StringComparison.OrdinalIgnoreCase);

                    if (macMatch || nameMatch)
                    {
                        Trace.Step("src/ResolvePairedBluetoothEndpointsAsync.cs:93", "enter if");
                        Trace.Step("src/ResolvePairedBluetoothEndpointsAsync.cs:94", "before await");
                        await TryAddAsync(byId, di.Id, ct).ConfigureAwait(false);
                    }
                }
            }
            catch
            {
                Trace.Step("src/ResolvePairedBluetoothEndpointsAsync.cs:99", "enter catch");
            }
        }

        return byId.Values.ToList();
    }
}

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
    // Proses ini mencari service GATT ANCS yang sudah terdaftar di Windows untuk iPhone target.
    public static async Task<bool> HasPairedAncsServiceAsync(string? deviceName, string? bluetoothMac = null)
    {
        Trace.Step("src/HasPairedAncsServiceAsync.cs:16", "enter method");
        try
        {
            Trace.Step("src/HasPairedAncsServiceAsync.cs:18", "enter try");
            string ancsSelector = GattDeviceService.GetDeviceSelectorFromUuid(AncsGuids.Service);
            var existingServices = await DeviceInformation.FindAllAsync(ancsSelector);
            if (TryParseBluetoothAddress(bluetoothMac, out ulong btAddr))
            {
                Trace.Step("src/HasPairedAncsServiceAsync.cs:22", "enter if");
                string macHex = btAddr.ToString("x12", CultureInfo.InvariantCulture);
                string macColon = string.Join(':', Enumerable.Range(0, 6).Select(i => macHex.Substring(i * 2, 2)));
                if (existingServices.Any(s =>
                    s.Id.Contains(macColon, StringComparison.OrdinalIgnoreCase) ||
                    s.Id.Replace(":", "", StringComparison.Ordinal).Contains(macHex, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }

                try
                {
                    Trace.Step("src/HasPairedAncsServiceAsync.cs:33", "enter try");
                    using var ble = await BluetoothLEDevice.FromBluetoothAddressAsync(btAddr);
                    if (ble?.DeviceInformation?.Pairing?.IsPaired == true)
                    {
                        Trace.Step("src/HasPairedAncsServiceAsync.cs:36", "enter if");
                        var res = await ble.GetGattServicesForUuidAsync(AncsGuids.Service, BluetoothCacheMode.Cached);
                        if (res?.Status == GattCommunicationStatus.Success && res.Services.Count > 0)
                        {
                            Trace.Step("src/HasPairedAncsServiceAsync.cs:39", "enter if");
                            foreach (var s in res.Services) { s.Dispose(); }
                            return true;
                        }
                    }
                }
                catch
                {
                    Trace.Step("src/HasPairedAncsServiceAsync.cs:46", "enter catch");
                }
                return false;
            }

            return existingServices.Count > 0 &&
                (string.IsNullOrWhiteSpace(deviceName) ||
                 existingServices.Any(s => string.Equals(s.Name.Trim(), deviceName.Trim(), StringComparison.OrdinalIgnoreCase)
                    || s.Name.Contains(deviceName, StringComparison.OrdinalIgnoreCase)));
        }
        catch
        {
            Trace.Step("src/HasPairedAncsServiceAsync.cs:57", "enter catch");
            return false;
        }
    }
}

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
    // Proses ini mengecek apakah Windows masih menyimpan pairing Bluetooth untuk iPhone target.
    public static async Task<bool> HasPairedDeviceRecordInWindowsAsync(string? bluetoothMac, string? deviceName, CancellationToken ct)
    {
        Trace.Step("src/HasPairedDeviceRecordInWindowsAsync.cs:16", "enter method");
        if (await HasPairedAncsServiceAsync(deviceName, bluetoothMac).ConfigureAwait(false))
        {
            Trace.Step("src/HasPairedDeviceRecordInWindowsAsync.cs:18", "enter if");
            return true;
        }

        if (TryParseBluetoothAddress(bluetoothMac, out ulong btAddr))
        {
            Trace.Step("src/HasPairedDeviceRecordInWindowsAsync.cs:23", "enter if");
            DeviceInformation? bleAep = await TryGetBleAepByAddressAsync(btAddr, ct).ConfigureAwait(false);
            if (bleAep?.Pairing?.IsPaired == true)
            {
                Trace.Step("src/HasPairedDeviceRecordInWindowsAsync.cs:26", "enter if");
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(deviceName))
        {
            Trace.Step("src/HasPairedDeviceRecordInWindowsAsync.cs:32", "enter if");
            try
            {
                Trace.Step("src/HasPairedDeviceRecordInWindowsAsync.cs:34", "enter try");
                var foundBle = await DeviceInformation
                    .FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true))
                    .AsTask(ct).ConfigureAwait(false);
                if (foundBle.Any(d =>
                    string.Equals(d.Name.Trim(), deviceName.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    d.Name.Contains(deviceName, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
            catch
            {
                Trace.Step("src/HasPairedDeviceRecordInWindowsAsync.cs:46", "enter catch");
            }
        }

        return false;
    }
}

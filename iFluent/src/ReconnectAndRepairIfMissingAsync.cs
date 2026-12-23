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
    // Proses ini mencoba reconnect ANCS GATT dulu; jika gagal dan Windows sudah tidak menyimpan pairing Bluetooth
    // (misal dihapus dari Windows Settings), pairing diperbaiki otomatis lewat EnsurePairedAsync.
    public async Task<bool> ReconnectAndRepairIfMissingAsync(
        string? bluetoothMac,
        string? deviceName,
        CancellationToken ct = default)
    {
        Trace.Step("src/ReconnectAndRepairIfMissingAsync.cs:19", "enter method");
        if (_disposed || _isPaused?.Invoke() == true)
        {
            Trace.Step("src/ReconnectAndRepairIfMissingAsync.cs:21", "enter if");
            return false;
        }

        Trace.Step("src/ReconnectAndRepairIfMissingAsync.cs:25", "before await");
        await TryReconnectAncsAsync().ConfigureAwait(false);
        if (_isAncsConnected?.Invoke() == true || _disposed)
        {
            Trace.Step("src/ReconnectAndRepairIfMissingAsync.cs:27", "enter if");
            return _isAncsConnected?.Invoke() == true;
        }

        if (string.IsNullOrWhiteSpace(bluetoothMac) && string.IsNullOrWhiteSpace(deviceName))
        {
            Trace.Step("src/ReconnectAndRepairIfMissingAsync.cs:32", "enter if");
            return false;
        }

        if (!await HasPairedDeviceRecordInWindowsAsync(bluetoothMac, deviceName, ct).ConfigureAwait(false))
        {
            Trace.Step("src/ReconnectAndRepairIfMissingAsync.cs:37", "enter if");
            _log($"[BLE Pair] Windows Bluetooth pairing missing for '{deviceName ?? bluetoothMac}'; repairing BLE...");
            return await EnsurePairedAsync(bluetoothMac, deviceName, ct).ConfigureAwait(false);
        }

        return _isAncsConnected?.Invoke() == true;
    }
}

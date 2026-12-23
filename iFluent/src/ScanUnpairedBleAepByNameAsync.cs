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
    private static async Task<DeviceInformation?> ScanUnpairedBleAepByNameAsync(string deviceName, TimeSpan timeout, CancellationToken ct)
    {
        Trace.Step("src/ScanUnpairedBleAepByNameAsync.cs:15", "enter method");
        string target = deviceName.Trim();
        if (string.IsNullOrEmpty(target))
        {
            Trace.Step("src/ScanUnpairedBleAepByNameAsync.cs:18", "enter if");
            return null;
        }

        var foundAddrTcs = new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);
        BluetoothLEAdvertisementWatcher? watcher = null;
        try
        {
            Trace.Step("src/ScanUnpairedBleAepByNameAsync.cs:25", "enter try");
            watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
            watcher.Received += (_, args) =>
            {
                string? local = args.Advertisement?.LocalName;
                if (!string.IsNullOrWhiteSpace(local) &&
                    (string.Equals(local.Trim(), target, StringComparison.OrdinalIgnoreCase) ||
                     local.Contains(target, StringComparison.OrdinalIgnoreCase)))
                {
                    Trace.Step("src/ScanUnpairedBleAepByNameAsync.cs:33", "enter if");
                    foundAddrTcs.TrySetResult(args.BluetoothAddress);
                }
            };
            watcher.Start();

            using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            delayCts.CancelAfter(timeout);
            using (delayCts.Token.Register(() => foundAddrTcs.TrySetCanceled()))
            {
                ulong addr = await foundAddrTcs.Task.ConfigureAwait(false);
                return await TryGetBleAepByAddressAsync(addr, ct).ConfigureAwait(false);
            }
        }
        catch
        {
            Trace.Step("src/ScanUnpairedBleAepByNameAsync.cs:48", "enter catch");
            return null;
        }
        finally
        {
            Trace.Step("src/ScanUnpairedBleAepByNameAsync.cs:52", "enter finally");
            if (watcher is not null)
            {
                Trace.Step("src/ScanUnpairedBleAepByNameAsync.cs:54", "enter if");
                try { watcher.Stop(); } catch { }
            }
        }
    }
}

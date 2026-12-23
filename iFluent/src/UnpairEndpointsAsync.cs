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
    // Proses ini melepas pairing Classic/LE di Windows untuk target iPhone yang diberikan (dipakai saat reset/forget).
    public async Task UnpairEndpointsAsync(
        IEnumerable<(string? BluetoothMac, string? DeviceName)> targets,
        CancellationToken ct = default)
    {
        Trace.Step("src/UnpairEndpointsAsync.cs:17", "enter method");
        var merged = new Dictionary<string, DeviceInformation>(StringComparer.OrdinalIgnoreCase);
        foreach (var (mac, name) in targets)
        {
            Trace.Step("src/UnpairEndpointsAsync.cs:20", "enter foreach");
            foreach (var aep in await ResolvePairedBluetoothEndpointsAsync(null, mac, name, ct).ConfigureAwait(false))
            {
                Trace.Step("src/UnpairEndpointsAsync.cs:22", "enter foreach");
                merged[aep.Id] = aep;
            }
        }

        foreach (DeviceInformation aep in merged.Values)
        {
            Trace.Step("src/UnpairEndpointsAsync.cs:28", "enter foreach");
            if (!aep.Pairing.IsPaired)
            {
                Trace.Step("src/UnpairEndpointsAsync.cs:30", "enter if");
                continue;
            }

            try
            {
                Trace.Step("src/UnpairEndpointsAsync.cs:35", "enter try");
                using var unpairCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                unpairCts.CancelAfter(TimeSpan.FromSeconds(10));
                DeviceUnpairingResult res = await aep.Pairing.UnpairAsync().AsTask(unpairCts.Token).ConfigureAwait(false);
                _log($"[BLE Pair] Unpaired '{aep.Name}' ({aep.Id}): {res.Status}");
            }
            catch (Exception ex)
            {
                Trace.Step("src/UnpairEndpointsAsync.cs:42", "enter catch");
                _log($"[BLE Pair] Unpair error for '{aep.Name}': {ex.Message}");
            }
        }
    }
}

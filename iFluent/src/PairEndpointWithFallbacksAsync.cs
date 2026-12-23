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
    // Proses ini mencoba pairing custom dulu (ConfirmOnly/PIN match) dengan proteksi EncryptionAndAuthentication.
    // Jika proteksi tidak bisa dipenuhi, dicoba lagi dengan Encryption biasa.
    // Jika hasilnya bukan Paired, dicoba pairing OS biasa (PairAsync); bila sedang ada operasi lain, dicoba ulang sekali.
    // Jika iPhone menolak autentikasi, status memberi tahu user untuk Forget This Device di iPhone.
    private async Task<bool> PairEndpointWithFallbacksAsync(
        DeviceInformation aep, ulong btAddr, bool isClassic, string transportLabel, CancellationToken ct)
    {
        Trace.Step("src/PairEndpointWithFallbacksAsync.cs:19", "enter method");
        _log($"[BLE Pair] Initiating {transportLabel} Bluetooth pairing with '{aep.Name}'...");
        var custom = aep.Pairing.Custom;
        custom.PairingRequested += OnCustomPairingRequested;
        try
        {
            Trace.Step("src/PairEndpointWithFallbacksAsync.cs:24", "enter try");
            using var pairCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            pairCts.CancelAfter(TimeSpan.FromSeconds(120));
            const DevicePairingKinds kinds = DevicePairingKinds.ConfirmOnly
                | DevicePairingKinds.ConfirmPinMatch
                | DevicePairingKinds.DisplayPin
                | DevicePairingKinds.ProvidePin;

            DevicePairingResult res = await custom.PairAsync(kinds, DevicePairingProtectionLevel.EncryptionAndAuthentication)
                .AsTask(pairCts.Token).ConfigureAwait(false);

            if (res.Status == DevicePairingResultStatus.ProtectionLevelCouldNotBeMet)
            {
                Trace.Step("src/PairEndpointWithFallbacksAsync.cs:36", "enter if");
                Trace.Step("src/PairEndpointWithFallbacksAsync.cs:37", "before await");
                await Task.Delay(600, pairCts.Token).ConfigureAwait(false);
                res = await custom.PairAsync(kinds, DevicePairingProtectionLevel.Encryption)
                    .AsTask(pairCts.Token).ConfigureAwait(false);
            }

            if (res.Status is DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired)
            {
                Trace.Step("src/PairEndpointWithFallbacksAsync.cs:43", "enter if");
                _log($"[BLE Pair] {transportLabel} pairing succeeded for '{aep.Name}': {res.Status}");
                return true;
            }

            _log($"[BLE Pair] {transportLabel} custom pairing returned {res.Status}; waiting for BT stack settle before OS pairing...");
            Trace.Step("src/PairEndpointWithFallbacksAsync.cs:49", "before await");
            await Task.Delay(950, pairCts.Token).ConfigureAwait(false);

            DeviceInformation? freshAep = btAddr != 0
                ? (isClassic
                    ? await TryGetClassicAepByAddressAsync(btAddr, pairCts.Token).ConfigureAwait(false)
                    : await TryGetBleAepByAddressAsync(btAddr, pairCts.Token).ConfigureAwait(false))
                : aep;
            freshAep ??= aep;

            DevicePairingResult fallback = await freshAep.Pairing.PairAsync()
                .AsTask(pairCts.Token).ConfigureAwait(false);

            if (fallback.Status == DevicePairingResultStatus.OperationAlreadyInProgress)
            {
                Trace.Step("src/PairEndpointWithFallbacksAsync.cs:62", "enter if");
                Trace.Step("src/PairEndpointWithFallbacksAsync.cs:63", "before await");
                await Task.Delay(1200, pairCts.Token).ConfigureAwait(false);
                freshAep = btAddr != 0 && isClassic
                    ? (await TryGetClassicAepByAddressAsync(btAddr, pairCts.Token).ConfigureAwait(false) ?? freshAep)
                    : freshAep;
                fallback = await freshAep.Pairing.PairAsync()
                    .AsTask(pairCts.Token).ConfigureAwait(false);
            }

            if (fallback.Status is DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired)
            {
                Trace.Step("src/PairEndpointWithFallbacksAsync.cs:72", "enter if");
                _log($"[BLE Pair] {transportLabel} OS pairing succeeded for '{freshAep.Name}': {fallback.Status}");
                return true;
            }

            if (fallback.Status == DevicePairingResultStatus.AuthenticationFailure || res.Status == DevicePairingResultStatus.AuthenticationFailure)
            {
                Trace.Step("src/PairEndpointWithFallbacksAsync.cs:78", "enter if");
                _status("Bluetooth auth rejected by iPhone. If this PC is listed under iPhone Settings -> Bluetooth, tap Forget This Device, then Reconnect.");
            }
            _log($"[BLE Pair] {transportLabel} fallback pairing result for '{freshAep.Name}': {fallback.Status}");
            return false;
        }
        finally
        {
            Trace.Step("src/PairEndpointWithFallbacksAsync.cs:85", "enter finally");
            custom.PairingRequested -= OnCustomPairingRequested;
        }
    }
}

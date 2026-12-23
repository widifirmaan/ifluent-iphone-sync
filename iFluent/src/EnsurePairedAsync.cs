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
    // Proses ini memastikan iPhone terpasang di Windows Bluetooth (Classic + BLE) dan ANCS siap dipakai.
    // Jika endpoint ANCS sudah ada, langsung selesai tanpa pairing ulang.
    // Jika belum, endpoint Classic/BLE dicari lewat MAC (dari Lockdown) atau scan BLE berdasarkan nama,
    // lalu pairing dicoba; setelah Classic berhasil, CTKD diberi waktu memunculkan endpoint BLE ANCS.
    // Jika tetap tidak ada endpoint yang bisa dipasangkan, hasilnya false (pemanggil menampilkan Retry).
    public async Task<bool> EnsurePairedAsync(
        string? bluetoothMac,
        string? deviceName,
        CancellationToken ct = default,
        bool connectAfterPair = true)
    {
        Trace.Step("src/EnsurePairedAsync.cs:23", "enter method");
        if (_disposed)
        {
            Trace.Step("src/EnsurePairedAsync.cs:25", "enter if");
            return false;
        }

        Trace.Step("src/EnsurePairedAsync.cs:29", "before await");
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Trace.Step("src/EnsurePairedAsync.cs:31", "enter try");
            if (_disposed)
            {
                Trace.Step("src/EnsurePairedAsync.cs:33", "enter if");
                return false;
            }

            if (await HasPairedAncsServiceAsync(deviceName, bluetoothMac).ConfigureAwait(false))
            {
                Trace.Step("src/EnsurePairedAsync.cs:38", "enter if");
                if (connectAfterPair)
                {
                    Trace.Step("src/EnsurePairedAsync.cs:40", "enter if");
                    Trace.Step("src/EnsurePairedAsync.cs:41", "before await");
                    await TryReconnectAncsAsync().ConfigureAwait(false);
                }
                return true;
            }

            long lastFail = Interlocked.Read(ref _lastFailTickMs);
            if (lastFail > 0 && Environment.TickCount64 - lastFail < 8000)
            {
                Trace.Step("src/EnsurePairedAsync.cs:48", "enter if");
                return false;
            }

            DeviceInformation? classicAep = null;
            DeviceInformation? bleAep = null;
            if (TryParseBluetoothAddress(bluetoothMac, out ulong btAddr))
            {
                Trace.Step("src/EnsurePairedAsync.cs:55", "enter if");
                classicAep = await TryGetClassicAepByAddressAsync(btAddr, ct).ConfigureAwait(false);
                bleAep = await TryGetBleAepByAddressAsync(btAddr, ct).ConfigureAwait(false);
            }

            if (bleAep is null && !string.IsNullOrWhiteSpace(deviceName))
            {
                Trace.Step("src/EnsurePairedAsync.cs:61", "enter if");
                bleAep = await ScanUnpairedBleAepByNameAsync(deviceName, TimeSpan.FromMilliseconds(3500), ct).ConfigureAwait(false);
            }

            bool pairedAny = false;
            if (bleAep is not null)
            {
                Trace.Step("src/EnsurePairedAsync.cs:67", "enter if");
                if (bleAep.Pairing.IsPaired)
                {
                    Trace.Step("src/EnsurePairedAsync.cs:69", "enter if");
                    pairedAny = true;
                }
                else if (bleAep.Pairing.CanPair)
                {
                    Trace.Step("src/EnsurePairedAsync.cs:73", "enter else if");
                    pairedAny = await PairEndpointWithFallbacksAsync(bleAep, btAddr: 0, isClassic: false, "BLE", ct).ConfigureAwait(false);
                }
            }

            bool needClassic = !pairedAny || !await HasPairedAncsServiceAsync(deviceName, bluetoothMac).ConfigureAwait(false);
            if (needClassic && classicAep is not null)
            {
                Trace.Step("src/EnsurePairedAsync.cs:80", "enter if");
                if (classicAep.Pairing.IsPaired)
                {
                    Trace.Step("src/EnsurePairedAsync.cs:82", "enter if");
                    _log($"[BLE Pair] Classic Bluetooth already paired to {classicAep.Name}.");
                    pairedAny = true;
                }
                else if (classicAep.Pairing.CanPair)
                {
                    Trace.Step("src/EnsurePairedAsync.cs:87", "enter else if");
                    TryParseBluetoothAddress(bluetoothMac, out ulong parsedAddr);
                    if (await PairEndpointWithFallbacksAsync(classicAep, parsedAddr, isClassic: true, "Classic", ct).ConfigureAwait(false))
                    {
                        Trace.Step("src/EnsurePairedAsync.cs:90", "enter if");
                        pairedAny = true;
                    }
                }
            }

            if (!pairedAny)
            {
                Trace.Step("src/EnsurePairedAsync.cs:97", "enter if");
                Interlocked.Exchange(ref _lastFailTickMs, Environment.TickCount64);
                _log("[BLE Pair] No pairable Bluetooth endpoint reached yet (ensure Bluetooth is ON on iPhone and Windows).");
                return false;
            }

            Interlocked.Exchange(ref _lastFailTickMs, 0);

            // Allow Windows CTKD up to ~2.8s to materialize the companion BLE ANCS endpoint after Classic pairing.
            for (int i = 0; i < 7; i++)
            {
                Trace.Step("src/EnsurePairedAsync.cs:107", "enter for");
                if (await HasPairedAncsServiceAsync(deviceName, bluetoothMac).ConfigureAwait(false))
                {
                    Trace.Step("src/EnsurePairedAsync.cs:109", "enter if");
                    if (connectAfterPair)
                    {
                        Trace.Step("src/EnsurePairedAsync.cs:111", "enter if");
                        Trace.Step("src/EnsurePairedAsync.cs:112", "before await");
                        await TryReconnectAncsAsync().ConfigureAwait(false);
                    }
                    return true;
                }
                Trace.Step("src/EnsurePairedAsync.cs:116", "before await");
                await Task.Delay(400, ct).ConfigureAwait(false);
            }

            // Classic paired via CTKD did not expose LE yet: scan LE and pair explicitly if still unpaired.
            if (!string.IsNullOrWhiteSpace(deviceName))
            {
                Trace.Step("src/EnsurePairedAsync.cs:121", "enter if");
                DeviceInformation? lateBle = await ScanUnpairedBleAepByNameAsync(deviceName, TimeSpan.FromMilliseconds(3200), ct).ConfigureAwait(false);
                if (lateBle is { Pairing: { IsPaired: false, CanPair: true } })
                {
                    Trace.Step("src/EnsurePairedAsync.cs:125", "before await");
                    await PairEndpointWithFallbacksAsync(lateBle, btAddr: 0, isClassic: false, "BLE", ct).ConfigureAwait(false);
                    Trace.Step("src/EnsurePairedAsync.cs:126", "before await");
                    await Task.Delay(500, ct).ConfigureAwait(false);
                }
            }

            if (connectAfterPair)
            {
                Trace.Step("src/EnsurePairedAsync.cs:131", "enter if");
                Trace.Step("src/EnsurePairedAsync.cs:132", "before await");
                await TryReconnectAncsAsync().ConfigureAwait(false);
                return _isAncsConnected?.Invoke() == true ||
                    await HasPairedAncsServiceAsync(deviceName, bluetoothMac).ConfigureAwait(false);
            }
            return pairedAny || await HasPairedAncsServiceAsync(deviceName, bluetoothMac).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Trace.Step("src/EnsurePairedAsync.cs:139", "enter catch");
            return false;
        }
        catch (Exception ex)
        {
            Trace.Step("src/EnsurePairedAsync.cs:143", "enter catch");
            _log($"[BLE Pair] Automatic pairing skipped: {ex.Message}");
            return false;
        }
        finally
        {
            Trace.Step("src/EnsurePairedAsync.cs:148", "enter finally");
            if (!_disposed)
            {
                Trace.Step("src/EnsurePairedAsync.cs:150", "enter if");
                try { _lock.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }
}

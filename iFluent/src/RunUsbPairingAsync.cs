using IphoneFluent.AppleProtocol.Lockdown;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.RemotePairing;
using IphoneFluent.AppleProtocol.RemoteXpc;
using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Tunnel;
using IphoneFluent.AppleProtocol.Usbmux;

namespace iFluent;

public sealed partial class PairingFlow
{
    // <summary>Runs every USB pairing step in order and returns the verified device facts.</summary> <param name="pairBluetoothAsync">Windows Bluetooth pairing step, supplied by the app layer.</param>
    public async Task<PairedUsbDevice> RunUsbPairingAsync(
        uint usbDeviceId,
        string udid,
        Func<string?, string?, CancellationToken, Task<bool>> pairBluetoothAsync,
        bool forceFreshRemotePairing = false,
        CancellationToken ct = default)
    {
        Trace.Step("src/RunUsbPairingAsync.cs:20", "enter method");
        ArgumentNullException.ThrowIfNull(pairBluetoothAsync);

        // 1. Pairing record
        // Proses ini mencari identitas pairing (sertifikat + host key) antara PC dan iPhone.
        // Jika record sudah ada di usbmuxd / folder Lockdown Windows, dipakai langsung (fromCache = true).
        // Jika belum ada, iPhone diminta memunculkan dialog "Trust" dan record baru disimpan.
        var (buid, record, fromCache) = await AcquirePairingRecordAsync(usbDeviceId, udid, ct, forceFreshPairing: forceFreshRemotePairing).ConfigureAwait(false);

        // 2. Lockdown session
        // Proses ini membuka sesi terautentikasi ke lockdownd (port 62078) memakai pairing record.
        // Jika record dari cache ditolak iPhone (misal iPhone sudah di-reset / "Forget This Device"),
        // maka record lama dihapus dan pairing ulang lewat dialog Trust dijalankan otomatis.
        var (lockStream, lockdown, effectiveRecord) = await OpenAuthenticatedLockdownAsync(
            usbDeviceId, udid, buid, record, fromCache, ct).ConfigureAwait(false);
        record = effectiveRecord;

        await using (lockStream)
        using (lockdown)
        {
            Trace.Step("src/RunUsbPairingAsync.cs:39", "enter using");
            // 3. Device info
            // Proses ini membaca data dasar iPhone (nama, model, versi iOS, ECID, MAC Bluetooth).
            // Jika ada field yang tidak tersedia, dipakai nilai default agar langkah berikutnya tetap jalan.
            var info = await ReadDeviceInfoAsync(lockdown, ct).ConfigureAwait(false);
            var device = new UsbDevice(usbDeviceId, udid, info, lockdown, record);

            // 4. Wi-Fi sync
            // Proses ini menyalakan "Sync with this iPhone over Wi-Fi" di iPhone.
            // Jika gagal, setup dihentikan karena iPhone tidak akan bisa dihubungi setelah kabel dicabut.
            await EnableWifiSyncAsync(device, ct).ConfigureAwait(false);

            // 5. Developer Mode
            // Proses ini memastikan Developer Mode iPhone aktif; jika belum, dicoba diaktifkan lewat AMFI.
            // Jika iPhone tetap menolak / perlu restart manual, user diminta menyalakannya sendiri lalu Retry.
            await EnsureDeveloperModeAsync(device, ct).ConfigureAwait(false);

            // 6. RemotePairing keys
            // Proses ini menukar kunci RemotePairing (identitas Ed25519 + AltIrk) untuk koneksi Wi-Fi nanti.
            // Jika identity lama masih tersimpan, diverifikasi dulu; jika ditolak, Pair-Setup baru dijalankan.
            await ProvisionRemotePairingAsync(device, forceFreshRemotePairing, ct).ConfigureAwait(false);

            // 7-8. DDI + USB tunnel
            // Proses ini memasang Developer Disk Image bila perlu, lalu membuka tunnel CoreDevice lewat USB
            // dan memverifikasi RSD (Remote Service Discovery).
            // Jika tunnel gagal dibuka, stack dibersihkan dan user diminta memeriksa koneksi internet untuk DDI.
            var (stack, rsd) = await OpenUsbTunnelAsync(device, ct).ConfigureAwait(false);
            try
            {
                Trace.Step("src/RunUsbPairingAsync.cs:67", "enter try");
                // Simpan MAC Bluetooth ke vault supaya langkah Bluetooth dan koneksi ulang bisa memakainya.
                if (!string.IsNullOrWhiteSpace(info.BluetoothMac))
                {
                    Trace.Step("src/RunUsbPairingAsync.cs:70", "enter if");
                    _vault.UpdateBluetoothMac(udid, info.BluetoothMac);
                }

                // 9. Bluetooth pairing (Classic + BLE + ANCS GATT ready)
                // Proses ini memasangkan iPhone ke Windows lewat Classic + BLE dan menunggu endpoint ANCS siap.
                // Jika gagal (Bluetooth mati, iPhone menolak, dsb), user diminta mengikuti langkah lalu Retry.
                Report(PairingStep.Bluetooth, 96, "Pairing Windows Bluetooth...");
                bool bluetoothReady = await pairBluetoothAsync(info.BluetoothMac, info.Name, ct).ConfigureAwait(false);
                if (!bluetoothReady)
                {
                    Trace.Step("src/RunUsbPairingAsync.cs:80", "enter if");
                    throw new ActionRequiredException(
                        "Bluetooth Pairing Required",
                        $"Could not complete Bluetooth pairing for \"{info.Name}\".\n\n" +
                        "1. Keep this app open and the USB cable connected during pairing.\n" +
                        "2. Ensure Bluetooth is turned ON on both this PC and your iPhone.\n" +
                        "3. If this PC already appears under iPhone Settings -> Bluetooth, tap (i) -> Forget This Device.\n" +
                        "4. Keep your iPhone unlocked and accept the Bluetooth 'Pair' confirmation.\n\n" +
                        "Then click Retry.");
                }

                Report(PairingStep.Bluetooth, 100, "USB pairing complete. Unplug the cable to go wireless.");
                return new PairedUsbDevice(
                    udid, info.Name, info.ProductType, info.ProductVersion, info.Ecid,
                    info.BluetoothMac, stack, rsd);
            }
            catch
            {
                Trace.Step("src/RunUsbPairingAsync.cs:96", "enter catch");
                Trace.Step("src/RunUsbPairingAsync.cs:97", "before await");
                await stack.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
    }
}

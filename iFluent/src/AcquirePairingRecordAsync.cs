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
    private async Task<(string Buid, PairingRecord Record, bool FromCache)> AcquirePairingRecordAsync(
        uint usbDeviceId, string udid, CancellationToken ct, bool forceFreshPairing = false)
    {
        Trace.Step("src/AcquirePairingRecordAsync.cs:15", "enter method");
        // Proses ini membuka koneksi ke usbmuxd lalu membaca BUID host dan pairing record iPhone.
        // Jika record ditemukan di usbmuxd atau folder Lockdown Windows, langsung dipakai.
        // Jika tidak ditemukan, Pair (dialog Trust) dijalankan lalu record disimpan ke usbmuxd.
        // Jika usbmuxd tidak bisa dihubungi, user diminta unlock iPhone dan tap Trust lalu Retry.
        Report(PairingStep.PairingRecord, 5, "Connecting to Apple usbmuxd...");
        try
        {
            Trace.Step("src/AcquirePairingRecordAsync.cs:22", "enter try");
            await using var mux = await UsbmuxClient.ConnectAsync(ct: ct).ConfigureAwait(false);
            string buid = await mux.ReadBuidAsync(ct).ConfigureAwait(false);

            // Record dari usbmuxd (biasanya hasil pairing sebelumnya).
            // Trust record dipakai ulang: Unpair di lockdownd membuat Pair berikutnya gagal sampai iPhone di-unlock ulang.
            byte[]? cached = await mux.TryReadPairRecordAsync(udid, ct).ConfigureAwait(false);
            if (cached is not null)
            {
                Trace.Step("src/AcquirePairingRecordAsync.cs:29", "enter if");
                return (buid, PairingRecord.Parse(cached), true);
            }

            // Fallback: record yang dibuat iTunes / Apple Devices di folder Lockdown Windows.
            if (PairingRecord.TryLoadFromSystemLockdownDir(udid) is { } sysRecord)
            {
                return (buid, sysRecord, true);
            }

            // Belum pernah pairing: minta iPhone menampilkan dialog Trust lalu simpan record baru.
            PairingRecord fresh = await PairViaUsbLockdownAsync(usbDeviceId, udid, buid, ct).ConfigureAwait(false);
            Trace.Step("src/AcquirePairingRecordAsync.cs:41", "before await");
            await mux.SavePairRecordAsync(udid, usbDeviceId, fresh.ToXmlBytes(), ct).ConfigureAwait(false);
            return (buid, fresh, false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ActionRequiredException)
        {
            Trace.Step("src/AcquirePairingRecordAsync.cs:45", $"enter catch: {ex.GetType().Name}: {ex.Message}");
            // Semua kegagalan dianggap butuh aksi user: unlock iPhone dan tap Trust.
            throw new ActionRequiredException(
                "Authorize PC on iPhone",
                "Keep the USB cable connected. If your iPhone shows a pairing code, tap Pair to confirm, then click Retry.",
                ex);
        }
    }
}

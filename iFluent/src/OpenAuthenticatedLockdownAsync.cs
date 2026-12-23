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
    private async Task<(Stream Stream, LockdownClient Lockdown, PairingRecord Record)> OpenAuthenticatedLockdownAsync(
        uint usbDeviceId, string udid, string buid, PairingRecord record, bool fromCache,
        CancellationToken ct)
    {
        Trace.Step("src/OpenAuthenticatedLockdownAsync.cs:16", "enter method");
        // Proses ini membuka port 62078 dan memanggil StartSession dengan pairing record.
        // Jika berhasil, sesi Lockdown siap dipakai untuk GetValue / StartService.
        // Jika record dari cache ditolak (stale), record dihapus lalu pairing ulang lewat Trust.
        // Jika gagal karena alasan lain, user diminta unlock iPhone dan tap Trust lalu Retry.
        Report(PairingStep.LockdownSession, 15, "Verifying USB Trust & Lockdown session...");
        Stream? stream = null;
        LockdownClient? lockdown = null;
        try
        {
            Trace.Step("src/OpenAuthenticatedLockdownAsync.cs:25", "enter try");
            stream = await OpenUsbPortAsync(usbDeviceId, LockdownClient.LockdownPort, ct).ConfigureAwait(false);
            lockdown = new LockdownClient(stream);
            Trace.Step("src/OpenAuthenticatedLockdownAsync.cs:28", "before await");
            await lockdown.StartSessionAsync(record, ct).ConfigureAwait(false);
            return (stream, lockdown, record);
        }
        catch (Exception ex) when (fromCache && IsStalePairingError(ex))
        {
            Trace.Step("src/OpenAuthenticatedLockdownAsync.cs:32", "enter catch");
            // Record lama tidak lagi dipercaya iPhone: tutup koneksi lalu repair pairing.
            await DisposeQuietlyAsync(lockdown, stream).ConfigureAwait(false);
            return await RepairPairingAsync(usbDeviceId, udid, buid, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ActionRequiredException)
        {
            Trace.Step("src/OpenAuthenticatedLockdownAsync.cs:38", "enter catch");
            Trace.Step("src/OpenAuthenticatedLockdownAsync.cs:39", "before await");
            await DisposeQuietlyAsync(lockdown, stream).ConfigureAwait(false);
            throw new ActionRequiredException(
                "Authorize PC on iPhone",
                "Could not open Lockdown session over USB. Keep the USB cable connected, tap Pair on your iPhone if a pairing code is shown, then click Retry.",
                ex);
        }

        // Record dianggap stale jika error-nya soal Pair/HostID dan bukan dialog Trust yang masih menunggu.
        static bool IsStalePairingError(Exception ex) =>
            ex is LockdownException lx &&
            !lx.IsPairingDialogPending &&
            lx.ErrorKey is not null &&
            (lx.ErrorKey.Contains("Pair", StringComparison.OrdinalIgnoreCase) ||
             lx.ErrorKey.Contains("HostID", StringComparison.OrdinalIgnoreCase));
    }
}

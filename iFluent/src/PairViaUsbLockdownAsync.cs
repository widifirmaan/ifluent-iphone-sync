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
    private async Task<PairingRecord> PairViaUsbLockdownAsync(
        uint usbDeviceId, string udid, string systemBuid, CancellationToken ct)
    {
        Trace.Step("src/PairViaUsbLockdownAsync.cs:15", "enter method");
        // Proses ini membuka port Lockdown (62078) lewat USB lalu menjalankan Pair berulang kali.
        // Jika iPhone masih terkunci atau belum menekan Trust, Pair akan dicoba lagi tiap ~1.2 detik.
        // Jika user menolak atau waktu habis, LockdownException dilempar ke pemanggil.
        Report(PairingStep.PairingRecord, 10, "Look at your iPhone: if a pairing code is shown, tap Pair to confirm.");
        await using var stream = await OpenUsbPortAsync(usbDeviceId, LockdownClient.LockdownPort, ct).ConfigureAwait(false);
        using var lockdown = new LockdownClient(stream);
        string hostId = AppleCrypto.CreateUuidV3DnsUpper(_hostName);

        // App-side retry loop (lib LockdownClient.PairOnceAsync stays untouched): wait for the user
        // to tap Pair on the iPhone for as long as the flow is not cancelled.
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await lockdown.PairOnceAsync(hostId, systemBuid, udid, ct).ConfigureAwait(false);
            }
            catch (LockdownException ex) when (ex.IsPairingDialogPending || ex.IsPasswordProtected)
            {
                string text = ex.IsPasswordProtected
                    ? "Unlock your iPhone with your passcode. If a pairing code is shown, tap Pair to confirm."
                    : "If your iPhone shows a pairing code, tap Pair to confirm the pairing.";
                Report(PairingStep.PairingRecord, 12, text);
                await Task.Delay(TimeSpan.FromSeconds(1.2), ct).ConfigureAwait(false);
            }
        }
    }
}

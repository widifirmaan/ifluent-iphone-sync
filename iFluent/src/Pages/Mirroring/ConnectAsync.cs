using System.Net;
using System.Net.Sockets;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Discovery;
using IphoneFluent.AppleProtocol.RemotePairing;
using IphoneFluent.AppleProtocol.RemoteXpc;
using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Tunnel;

namespace iFluent.Pages.Mirroring;

// Wireless connect: pick local Wi-Fi or Tailscale, run RemotePairing Pair-Verify, open a TLS-PSK CDTunnel and RSD handshake.
public static partial class ConnectionWireless
{
    // Proses ini membuka sesi wireless ke iPhone: pilih jalur (Tailscale dulu atau Wi-Fi Lokal dulu),
    // cari endpoint, lalu bangun tunnel. Jika jalur pertama gagal karena timeout/IO, jalur kedua dicoba.
    // Jika keduanya gagal, TimeoutException dilempar ke pemanggil.
    public static async Task<IphoneSession> ConnectAsync(
        DeviceSecretVault vault,
        string hostName,
        StoredDeviceRecord record,
        ConnectWirelessOptions options,
        Action<int, string>? onProgress,
        CancellationToken ct)
    {
        Trace.Step("src/Pages/Mirroring/ConnectAsync.cs:25", "enter method");
        if (record.RemotePairingIdentity is not { AltIrk.Length: 16 } rpId)
        {
            throw new InvalidOperationException($"Device '{record.Udid}' lacks RemotePairing credentials. Plug via USB first.");
        }

        using var overallCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        overallCts.CancelAfter(TimeSpan.FromSeconds(22));
        CancellationToken attemptCt = overallCts.Token;

        var plan = BuildPlan(record, options);

        try
        {
            Trace.Step("src/Pages/Mirroring/ConnectAsync.cs:38", "enter try");
            var (target, viaTailscale) = await FindTargetAsync(record, rpId, plan, onProgress, attemptCt).ConfigureAwait(false);
            if (target is null)
            {
                Trace.Step("src/Pages/Mirroring/ConnectAsync.cs:41", "enter if");
                throw new TimeoutException(plan.TailscaleIp is not null
                    ? "iPhone not found on Wi-Fi Lokal or Tailscale (ensure Wi-Fi/Tailscale is active and iPhone is awake)."
                    : "iPhone not found on Wi-Fi Lokal (check same Wi-Fi network or log in Tailscale for fallback).");
            }

            try
            {
                Trace.Step("src/Pages/Mirroring/ConnectAsync.cs:48", "enter try");
                return await EstablishSessionAsync(vault, hostName, record, rpId, target, viaTailscale, onProgress, attemptCt).ConfigureAwait(false);
            }
            catch (Exception ex) when (!viaTailscale && plan.CanFallbackToTailscale &&
                                       ex is IOException or SocketException or TimeoutException)
            {
                Trace.Step("src/Pages/Mirroring/ConnectAsync.cs:53", "enter catch");
                var tsTarget = await TailscaleConnection.FindAsync(plan.TailscaleIp!, record, rpId.AltIrk, onProgress, attemptCt).ConfigureAwait(false);
                if (tsTarget is null)
                {
                    Trace.Step("src/Pages/Mirroring/ConnectAsync.cs:56", "enter if");
                    throw;
                }
                return await EstablishSessionAsync(vault, hostName, record, rpId, tsTarget, usingTailscale: true, onProgress, attemptCt).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && overallCts.IsCancellationRequested)
        {
            Trace.Step("src/Pages/Mirroring/ConnectAsync.cs:63", "enter catch");
            throw new TimeoutException("Connection timed out while searching or pairing with iPhone.");
        }
    }
}

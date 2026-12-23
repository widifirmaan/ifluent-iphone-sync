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
    // Proses ini mencoba jalur pencarian sesuai urutan di WirelessPlan.
    // Jika Tailscale didahulukan lalu gagal, Wi-Fi Lokal dicoba; sebaliknya jika Wi-Fi Lokal gagal, Tailscale dicoba.
    private static async Task<(MdnsDiscoveredEndpoint? Target, bool ViaTailscale)> FindTargetAsync(
        StoredDeviceRecord record, RemotePairingIdentity rpId, WirelessPlan plan,
        Action<int, string>? onProgress, CancellationToken ct)
    {
        Trace.Step("src/Pages/Mirroring/FindTargetAsync.cs:20", "enter method");
        onProgress?.Invoke(10, plan.TryTailscaleFirst ? "Searching via Tailscale..." : "Searching via Wi-Fi Lokal...");

        if (plan.TryTailscaleFirst)
        {
            Trace.Step("src/Pages/Mirroring/FindTargetAsync.cs:24", "enter if");
            var ts = await TailscaleConnection.FindAsync(plan.TailscaleIp!, record, rpId.AltIrk, onProgress, ct).ConfigureAwait(false);
            if (ts is not null)
            {
                Trace.Step("src/Pages/Mirroring/FindTargetAsync.cs:27", "enter if");
                return (ts, true);
            }
        }

        if (!plan.TailscaleOnly)
        {
            Trace.Step("src/Pages/Mirroring/FindTargetAsync.cs:33", "enter if");
            if (plan.TryTailscaleFirst)
            {
                Trace.Step("src/Pages/Mirroring/FindTargetAsync.cs:35", "enter if");
                onProgress?.Invoke(20, "Tailscale unreachable. Searching via Wi-Fi Lokal...");
            }
            var lan = await LocalWifiConnection.FindAsync(plan.LanHintIp, record, rpId.AltIrk, onProgress, ct).ConfigureAwait(false);
            if (lan is not null)
            {
                Trace.Step("src/Pages/Mirroring/FindTargetAsync.cs:40", "enter if");
                return (lan, false);
            }
        }

        if (!plan.TryTailscaleFirst && plan.TailscaleIp is not null)
        {
            Trace.Step("src/Pages/Mirroring/FindTargetAsync.cs:46", "enter if");
            onProgress?.Invoke(20, "Wi-Fi Lokal unreachable. Searching via Tailscale...");
            var ts = await TailscaleConnection.FindAsync(plan.TailscaleIp, record, rpId.AltIrk, onProgress, ct).ConfigureAwait(false);
            if (ts is not null)
            {
                Trace.Step("src/Pages/Mirroring/FindTargetAsync.cs:50", "enter if");
                return (ts, true);
            }
        }

        return (null, false);
    }
}

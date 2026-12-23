using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using IphoneFluent.AppleProtocol.Discovery;
using IphoneFluent.AppleProtocol.Security;

namespace iFluent.Pages.Mirroring;

// Local Wi-Fi discovery for a paired iPhone: mDNS _remotepairing._tcp with the saved AltIrk,
// plus a direct TCP probe of the last known LAN IP (same subnet only).
public static partial class LocalWifiConnection
{
    // Proses ini mengirim query mDNS beberapa ronde dengan jendela waktu bertambah.
    // Jika endpoint ditemukan dan portnya bisa dihubungi TCP, endpoint itu dikembalikan.
    private static async Task<MdnsDiscoveredEndpoint?> RunMdnsLanProbeAsync(IPAddress? lanHintIp, byte[] altIrk, CancellationToken ct)
    {
        Trace.Step("src/Pages/Mirroring/RunMdnsLanProbeAsync.cs:17", "enter method");
        int[] windowMs = [900, 1200, 1500];
        for (int round = 0; round < windowMs.Length; round++)
        {
            Trace.Step("src/Pages/Mirroring/RunMdnsLanProbeAsync.cs:20", "enter for");
            if (ct.IsCancellationRequested)
            {
                Trace.Step("src/Pages/Mirroring/RunMdnsLanProbeAsync.cs:22", "enter if");
                break;
            }

            var eps = await MdnsDiscovery.DiscoverRemotePairingAsync(
                lanHintIp, altIrk, TimeSpan.FromMilliseconds(windowMs[round]), ct).ConfigureAwait(false);

            foreach (var ep in eps)
            {
                Trace.Step("src/Pages/Mirroring/RunMdnsLanProbeAsync.cs:30", "enter foreach");
                if (MdnsDiscovery.IsVirtualOrTailscaleIpv4(ep.IpAddress))
                {
                    Trace.Step("src/Pages/Mirroring/RunMdnsLanProbeAsync.cs:32", "enter if");
                    continue;
                }
                using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                probeCts.CancelAfter(TimeSpan.FromMilliseconds(1400));
                if (await RemotePairingProbe.ProbeSinglePortAsync(ep.IpAddress, ep.Port, probeCts.Token).ConfigureAwait(false) is not null)
                {
                    Trace.Step("src/Pages/Mirroring/RunMdnsLanProbeAsync.cs:38", "enter if");
                    return ep;
                }
            }

            if (round + 1 < windowMs.Length)
            {
                Trace.Step("src/Pages/Mirroring/RunMdnsLanProbeAsync.cs:44", "enter if");
                try { await Task.Delay(250, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            }
        }
        return null;
    }
}

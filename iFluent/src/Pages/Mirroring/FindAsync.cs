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
    // Proses ini mencari iPhone di Wi-Fi lokal yang sama dengan PC.
    // Jika IP terakhir diketahui dan masih satu subnet, mDNS dan probe langsung dijalankan paralel;
    // hasil pertama yang menjawab dipakai. Jika tidak ada yang menjawab, hasilnya null (pemanggil lanjut ke Tailscale).
    public static async Task<MdnsDiscoveredEndpoint?> FindAsync(
        IPAddress? lanHintIp,
        StoredDeviceRecord record,
        byte[] altIrk,
        Action<int, string>? onProgress,
        CancellationToken ct)
    {
        Trace.Step("src/Pages/Mirroring/FindAsync.cs:23", "enter method");
        onProgress?.Invoke(15, "Searching via Wi-Fi Lokal (mDNS)...");
        using var lanWinCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        bool hintOnSameSubnet = lanHintIp is not null && IsOnActiveLocalSubnet(lanHintIp);
        Task<MdnsDiscoveredEndpoint?> mdnsTask = RunMdnsLanProbeAsync(lanHintIp, altIrk, lanWinCts.Token);
        Task<MdnsDiscoveredEndpoint?> directHintTask = hintOnSameSubnet
            ? RunDirectLanHintProbeAsync(lanHintIp!, record, lanWinCts.Token)
            : Task.FromResult<MdnsDiscoveredEndpoint?>(null);

        var pending = new List<Task<MdnsDiscoveredEndpoint?>> { mdnsTask };
        if (hintOnSameSubnet)
        {
            Trace.Step("src/Pages/Mirroring/FindAsync.cs:35", "enter if");
            pending.Add(directHintTask);
        }

        try
        {
            Trace.Step("src/Pages/Mirroring/FindAsync.cs:40", "enter try");
            while (pending.Count > 0)
            {
                Trace.Step("src/Pages/Mirroring/FindAsync.cs:42", "enter while");
                Task<MdnsDiscoveredEndpoint?> done = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(done);
                MdnsDiscoveredEndpoint? found = await done.ConfigureAwait(false);
                if (found is not null)
                {
                    Trace.Step("src/Pages/Mirroring/FindAsync.cs:47", "enter if");
                    return found;
                }
            }
            return null;
        }
        finally
        {
            Trace.Step("src/Pages/Mirroring/FindAsync.cs:54", "enter finally");
            lanWinCts.Cancel();
        }
    }
}

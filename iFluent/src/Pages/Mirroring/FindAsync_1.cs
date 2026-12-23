using System.Net;
using IphoneFluent.AppleProtocol.Discovery;
using IphoneFluent.AppleProtocol.Security;

namespace iFluent.Pages.Mirroring;

// Tailscale discovery for a paired iPhone: unicast mDNS to its 100.x address, then a port scan
// because mDNS does not cross Tailscale tailnets on iOS.
public static partial class TailscaleConnection
{
    // Proses ini mencari iPhone lewat alamat Tailscale-nya.
    // Jika unicast mDNS menjawab, endpoint itu dipakai; jika tidak, port RemotePairing dipindai.
    // Jika tetap tidak ada, hasilnya null (iPhone dianggap offline di Tailnet).
    public static async Task<MdnsDiscoveredEndpoint?> FindAsync(
        IPAddress tailscaleIp,
        StoredDeviceRecord record,
        byte[] altIrk,
        Action<int, string>? onProgress,
        CancellationToken ct)
    {
        Trace.Step("src/Pages/Mirroring/FindAsync_1.cs:20", "enter method");
        onProgress?.Invoke(26, "Searching via Tailscale...");
        var eps = await MdnsDiscovery.DiscoverRemotePairingUnicastAsync(
            tailscaleIp, altIrk, TimeSpan.FromMilliseconds(1200), ct).ConfigureAwait(false);
        if (eps.Count > 0)
        {
            Trace.Step("src/Pages/Mirroring/FindAsync_1.cs:25", "enter if");
            return eps[0];
        }

        onProgress?.Invoke(34, "Scanning Tailscale RemotePairing ports...");
        ushort? openPort = await RemotePairingProbe.ScanOpenPortAsync(tailscaleIp, record.LastWifiPort, ct).ConfigureAwait(false);
        if (openPort is > 0)
        {
            Trace.Step("src/Pages/Mirroring/FindAsync_1.cs:32", "enter if");
            return new MdnsDiscoveredEndpoint(
                tailscaleIp, openPort.Value, string.Empty, string.Empty, null, null, record.DeviceModel, record.DeviceName);
        }

        return null;
    }
}

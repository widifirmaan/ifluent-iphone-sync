using System.Net;
using System.Net.Sockets;

namespace iFluent.Pages.Mirroring;

// TCP probes for the dynamic RemotePairing port an iPhone opens on Wi-Fi (49152-49172 range).
public static partial class RemotePairingProbe
{
    // Proses ini mencari port RemotePairing yang terbuka di alamat iPhone.
    // Jika port terakhir yang diketahui (preferredPort) masih terbuka, langsung dipakai;
    // jika tidak, seluruh rentang 49152-49172 dipindai paralel dengan batas waktu ~2.8 detik.
    public static async Task<ushort?> ScanOpenPortAsync(IPAddress targetIp, int? preferredPort, CancellationToken ct)
    {
        Trace.Step("src/Pages/Mirroring/ScanOpenPortAsync.cs:13", "enter method");
        var candidates = new List<ushort>(24);
        if (preferredPort is > 0 and <= 65535)
        {
            Trace.Step("src/Pages/Mirroring/ScanOpenPortAsync.cs:16", "enter if");
            candidates.Add((ushort)preferredPort.Value);
        }
        for (ushort p = 49152; p <= 49172; p++)
        {
            Trace.Step("src/Pages/Mirroring/ScanOpenPortAsync.cs:20", "enter for");
            if (preferredPort != p)
            {
                Trace.Step("src/Pages/Mirroring/ScanOpenPortAsync.cs:22", "enter if");
                candidates.Add(p);
            }
        }

        using var scanCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        scanCts.CancelAfter(TimeSpan.FromMilliseconds(2800));

        var probeTasks = candidates.Select(port => ProbeSinglePortAsync(targetIp, port, scanCts.Token)).ToList();
        while (probeTasks.Count > 0)
        {
            Trace.Step("src/Pages/Mirroring/ScanOpenPortAsync.cs:32", "enter while");
            Task<ushort?> finished = await Task.WhenAny(probeTasks).ConfigureAwait(false);
            probeTasks.Remove(finished);
            ushort? open = await finished.ConfigureAwait(false);
            if (open.HasValue)
            {
                Trace.Step("src/Pages/Mirroring/ScanOpenPortAsync.cs:37", "enter if");
                scanCts.Cancel();
                return open.Value;
            }
        }

        return null;
    }
}

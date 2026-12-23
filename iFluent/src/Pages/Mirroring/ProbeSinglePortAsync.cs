using System.Net;
using System.Net.Sockets;

namespace iFluent.Pages.Mirroring;

// TCP probes for the dynamic RemotePairing port an iPhone opens on Wi-Fi (49152-49172 range).
public static partial class RemotePairingProbe
{
    public static async Task<ushort?> ProbeSinglePortAsync(IPAddress ip, ushort port, CancellationToken ct)
    {
        Trace.Step("src/Pages/Mirroring/ProbeSinglePortAsync.cs:10", "enter method");
        using var tcp = new TcpClient(ip.AddressFamily) { NoDelay = true };
        try
        {
            Trace.Step("src/Pages/Mirroring/ProbeSinglePortAsync.cs:13", "enter try");
            Trace.Step("src/Pages/Mirroring/ProbeSinglePortAsync.cs:14", "before await");
            await tcp.ConnectAsync(ip, port, ct).ConfigureAwait(false);
            return tcp.Connected ? port : null;
        }
        catch
        {
            Trace.Step("src/Pages/Mirroring/ProbeSinglePortAsync.cs:18", "enter catch");
            return null;
        }
    }
}

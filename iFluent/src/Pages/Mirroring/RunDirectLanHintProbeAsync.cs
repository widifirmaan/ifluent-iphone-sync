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
    // Proses ini mencoba IP terakhir iPhone secara langsung (tanpa mDNS).
    // Jika port RemotePairing terbuka (port lama atau hasil scan), endpoint dibuat dari IP tersebut.
    private static async Task<MdnsDiscoveredEndpoint?> RunDirectLanHintProbeAsync(
        IPAddress lanHintIp, StoredDeviceRecord record, CancellationToken ct)
    {
        Trace.Step("src/Pages/Mirroring/RunDirectLanHintProbeAsync.cs:18", "enter method");
        try
        {
            Trace.Step("src/Pages/Mirroring/RunDirectLanHintProbeAsync.cs:20", "enter try");
            using var scanBudgetCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            scanBudgetCts.CancelAfter(TimeSpan.FromMilliseconds(2200));
            ushort? openPort = await RemotePairingProbe.ScanOpenPortAsync(lanHintIp, record.LastWifiPort, scanBudgetCts.Token).ConfigureAwait(false);
            if (openPort is > 0)
            {
                Trace.Step("src/Pages/Mirroring/RunDirectLanHintProbeAsync.cs:25", "enter if");
                return new MdnsDiscoveredEndpoint(
                    lanHintIp, openPort.Value, string.Empty, string.Empty, null, null, record.DeviceModel, record.DeviceName);
            }
        }
        catch
        {
            Trace.Step("src/Pages/Mirroring/RunDirectLanHintProbeAsync.cs:31", "enter catch");
        }
        return null;
    }
}

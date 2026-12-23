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
    // Proses ini membangun sesi ke endpoint yang ditemukan: koneksi kontrol RemotePairing (Pair-Verify),
    // minta listener tunnel, koneksi data TLS-PSK, handshake CDTunnel, lalu handshake RSD.
    // Jika salah satu langkah gagal, socket/tunnel yang sudah terbuka dibersihkan.
    private static async Task<IphoneSession> EstablishSessionAsync(
        DeviceSecretVault vault,
        string hostName,
        StoredDeviceRecord record,
        RemotePairingIdentity rpId,
        MdnsDiscoveredEndpoint target,
        bool usingTailscale,
        Action<int, string>? onProgress,
        CancellationToken ct)
    {
        Trace.Step("src/Pages/Mirroring/EstablishSessionAsync.cs:27", "enter method");
        string transportLabel = usingTailscale ? "Tailscale" : "Wi-Fi Lokal";
        onProgress?.Invoke(45, $"Pairing via {transportLabel} ({target.IpAddress}:{target.Port})...");

        ushort tunnelPort;
        byte[] tunnelPsk;
        using (var controlTcp = new TcpClient { NoDelay = true })
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(TimeSpan.FromSeconds(4));
            Trace.Step("src/Pages/Mirroring/EstablishSessionAsync.cs:37", "before await");
            await controlTcp.ConnectAsync(target.IpAddress, target.Port, connectCts.Token).ConfigureAwait(false);

            using var rp = new RemotePairingClient(controlTcp.GetStream(), hostName);
            Trace.Step("src/Pages/Mirroring/EstablishSessionAsync.cs:40", "before await");
            await rp.AttemptPairVerifyAsync(ct).ConfigureAwait(false);
            if (!await rp.TryValidatePairingAsync(rpId, ct).ConfigureAwait(false))
            {
                Trace.Step("src/Pages/Mirroring/EstablishSessionAsync.cs:42", "enter if");
                throw new UnauthorizedAccessException("Wireless Pair-Verify rejected by iPhone. Re-connect via USB to refresh trust.");
            }

            tunnelPsk = rp.EncryptionKey;
            tunnelPort = await rp.CreateTcpTunnelListenerAsync(ct).ConfigureAwait(false);
        }

        onProgress?.Invoke(65, $"Opening {transportLabel} TLS-PSK CDTunnel on port {tunnelPort}...");
        var dataTcp = new TcpClient { NoDelay = true };
        UserspaceIpv6TunnelStack? stack = null;
        try
        {
            Trace.Step("src/Pages/Mirroring/EstablishSessionAsync.cs:54", "enter try");
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                Trace.Step("src/Pages/Mirroring/EstablishSessionAsync.cs:56", "enter using");
                connectCts.CancelAfter(TimeSpan.FromSeconds(4));
                Trace.Step("src/Pages/Mirroring/EstablishSessionAsync.cs:58", "before await");
                await dataTcp.ConnectAsync(target.IpAddress, tunnelPort, connectCts.Token).ConfigureAwait(false);
            }

            var tlsStream = await TlsPskStream.AuthenticateAsClientAsync(dataTcp.GetStream(), tunnelPsk, ct).ConfigureAwait(false);
            CdTunnel cdTunnel;
            try
            {
                Trace.Step("src/Pages/Mirroring/EstablishSessionAsync.cs:64", "enter try");
                cdTunnel = await CdTunnel.HandshakeAsync(tlsStream, ct).ConfigureAwait(false);
            }
            catch
            {
                Trace.Step("src/Pages/Mirroring/EstablishSessionAsync.cs:68", "enter catch");
                Trace.Step("src/Pages/Mirroring/EstablishSessionAsync.cs:69", "before await");
                await tlsStream.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            stack = new UserspaceIpv6TunnelStack(cdTunnel);

            onProgress?.Invoke(82, "Performing Wireless RemoteXPC RSD handshake...");
            await using var rsdStream = await stack.OpenTcpStreamAsync(cdTunnel.Info.ServerRsdPort, ct).ConfigureAwait(false);
            var rsd = await RsdHandshake.PerformAsync(rsdStream, ct).ConfigureAwait(false);

            if (usingTailscale)
            {
                Trace.Step("src/Pages/Mirroring/EstablishSessionAsync.cs:80", "enter if");
                vault.UpdateTailscaleEndpoint(record.Udid, target.IpAddress.ToString());
            }
            else
            {
                Trace.Step("src/Pages/Mirroring/EstablishSessionAsync.cs:84", "enter else");
                vault.UpdateLastWifiEndpoint(record.Udid, target.IpAddress.ToString(), target.Port);
            }

            var info = new ConnectedDeviceInfo(
                record.Udid,
                target.Name ?? record.DeviceName ?? "iPhone",
                target.Model ?? record.DeviceModel ?? "iPhone",
                string.Empty,
                0,
                usingTailscale ? ConnectionTransportKind.Tailscale : ConnectionTransportKind.Wifi,
                target.IpAddress.ToString(),
                DeveloperModeEnabled: true,
                BluetoothMac: record.BluetoothMac);

            onProgress?.Invoke(100, $"Connected via {transportLabel}.");
            return new IphoneSession(info, stack, rsd);
        }
        catch
        {
            Trace.Step("src/Pages/Mirroring/EstablishSessionAsync.cs:103", "enter catch");
            dataTcp.Dispose();
            if (stack is not null)
            {
                Trace.Step("src/Pages/Mirroring/EstablishSessionAsync.cs:106", "enter if");
                Trace.Step("src/Pages/Mirroring/EstablishSessionAsync.cs:107", "before await");
                await stack.DisposeAsync().ConfigureAwait(false);
            }
            throw;
        }
    }
}

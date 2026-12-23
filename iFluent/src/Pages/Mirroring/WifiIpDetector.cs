using System.Net;
using System.Net.Sockets;
using IphoneFluent.AppleProtocol.Discovery;
using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Usbmux;

namespace iFluent.Pages.Mirroring;

// Detects the iPhone Wi-Fi IP right after USB pairing so the first wireless connect can use a direct hint.
public static class WifiIpDetector
{
    // Proses ini mencari IP Wi-Fi iPhone setelah setup USB selesai.
    // Jika usbmuxd sudah melaporkan koneksi Network untuk UDID ini, IP itu dipakai;
    // jika belum, mDNS _remotepairing._tcp dicoba singkat; jika tetap tidak ketemu, IP terakhir di vault dikembalikan.
    public static async Task<string?> TryDetectAsync(DeviceSecretVault vault, string udid, CancellationToken ct)
    {
        Trace.Step("src/Pages/Mirroring/WifiIpDetector.cs:16", "enter method");
        try
        {
            Trace.Step("src/Pages/Mirroring/WifiIpDetector.cs:18", "enter try");
            await using var mux = await UsbmuxClient.ConnectAsync(ct: ct).ConfigureAwait(false);
            var list = await mux.ListDevicesAsync(ct).ConfigureAwait(false);
            var netDev = list.FirstOrDefault(d =>
                string.Equals(d.Udid, udid, StringComparison.OrdinalIgnoreCase) &&
                d.ConnectionKind == UsbmuxConnectionKind.Network &&
                d.NetworkAddress is { AddressFamily: AddressFamily.InterNetwork });
            if (netDev?.NetworkAddress is { } v4)
            {
                return v4.ToString();
            }

            if (vault.LoadDevice(udid)?.RemotePairingIdentity is { AltIrk.Length: 16 } rp)
            {
                var eps = await MdnsDiscovery.DiscoverRemotePairingAsync(null, rp.AltIrk, TimeSpan.FromMilliseconds(550), ct).ConfigureAwait(false);
                if (eps.Count > 0)
                {
                    Trace.Step("src/Pages/Mirroring/WifiIpDetector.cs:34", "enter if");
                    vault.UpdateLastWifiEndpoint(udid, eps[0].IpAddress.ToString(), eps[0].Port);
                    return eps[0].IpAddress.ToString();
                }
            }
        }
        catch
        {
            Trace.Step("src/Pages/Mirroring/WifiIpDetector.cs:41", "enter catch");
        }
        return vault.LoadDevice(udid)?.LastWifiIp;
    }
}

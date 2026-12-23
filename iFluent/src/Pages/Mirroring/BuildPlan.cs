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
    // Proses ini menentukan jalur koneksi dari preferensi: apakah Tailscale aktif, IP Tailscale mana yang dipakai,
    // dan apakah Tailscale harus dicoba lebih dulu.
    private static WirelessPlan BuildPlan(StoredDeviceRecord record, ConnectWirelessOptions options)
    {
        string? tsIpStr = options.TailscaleEnabled
            ? (string.IsNullOrWhiteSpace(options.OverrideTailscaleIp) ? record.TailscaleIp : options.OverrideTailscaleIp.Trim())
            : null;
        IPAddress? tsIp = IPAddress.TryParse(tsIpStr, out var parsedTs) ? parsedTs : null;
        IPAddress? lanHintIp = IPAddress.TryParse(record.LastWifiIp, out var parsedLan) ? parsedLan : null;
        bool tryTailscaleFirst = tsIp is not null && (options.PreferTailscale || record.PreferTailscale || options.TailscaleOnly);
        return new WirelessPlan(lanHintIp, tsIp, tryTailscaleFirst, options.TailscaleOnly);
    }
}

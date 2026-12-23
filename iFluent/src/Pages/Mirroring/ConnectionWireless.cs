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
    private sealed record WirelessPlan(IPAddress? LanHintIp, IPAddress? TailscaleIp, bool TryTailscaleFirst, bool TailscaleOnly)
    {
        public bool CanFallbackToTailscale => !TailscaleOnly && TailscaleIp is not null;
    }
}

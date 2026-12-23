using System.Net;
using IphoneFluent.AppleProtocol.Discovery;
using IphoneFluent.AppleProtocol.Security;

namespace iFluent.Pages.Mirroring;

// Tailscale discovery for a paired iPhone: unicast mDNS to its 100.x address, then a port scan
// because mDNS does not cross Tailscale tailnets on iOS.
public static partial class TailscaleConnection
{

}

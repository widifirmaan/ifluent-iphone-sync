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
    // Proses ini mengecek apakah IP target berada di subnet salah satu adapter LAN aktif PC.
    // Jika IP itu milik Tailscale/virtual/APIPA, atau tidak cocok mask adapter mana pun, hasilnya false.
    public static bool IsOnActiveLocalSubnet(IPAddress targetIp)
    {
        Trace.Step("src/Pages/Mirroring/IsOnActiveLocalSubnet.cs:17", "enter method");
        if (targetIp.AddressFamily != AddressFamily.InterNetwork || MdnsDiscovery.IsVirtualOrTailscaleIpv4(targetIp))
        {
            Trace.Step("src/Pages/Mirroring/IsOnActiveLocalSubnet.cs:19", "enter if");
            return false;
        }

        try
        {
            Trace.Step("src/Pages/Mirroring/IsOnActiveLocalSubnet.cs:24", "enter try");
            uint targetVal = BinaryPrimitives.ReadUInt32BigEndian(targetIp.GetAddressBytes());
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                Trace.Step("src/Pages/Mirroring/IsOnActiveLocalSubnet.cs:27", "enter foreach");
                Trace.Step("src/Pages/Mirroring/IsOnActiveLocalSubnet.cs:28", "check if");
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                Trace.Step("src/Pages/Mirroring/IsOnActiveLocalSubnet.cs:29", "check if");
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                Trace.Step("src/Pages/Mirroring/IsOnActiveLocalSubnet.cs:30", "check if");
                if (MdnsDiscovery.IsVirtualOrTunnelAdapter(nic.Name, nic.Description)) continue;

                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    Trace.Step("src/Pages/Mirroring/IsOnActiveLocalSubnet.cs:33", "enter foreach");
                    Trace.Step("src/Pages/Mirroring/IsOnActiveLocalSubnet.cs:34", "check if");
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    Trace.Step("src/Pages/Mirroring/IsOnActiveLocalSubnet.cs:35", "check if");
                    if (MdnsDiscovery.IsVirtualOrTailscaleIpv4(ua.Address)) continue;
                    Trace.Step("src/Pages/Mirroring/IsOnActiveLocalSubnet.cs:36", "check if");
                    if (ua.IPv4Mask is null) continue;

                    uint localVal = BinaryPrimitives.ReadUInt32BigEndian(ua.Address.GetAddressBytes());
                    uint maskVal = BinaryPrimitives.ReadUInt32BigEndian(ua.IPv4Mask.GetAddressBytes());
                    if ((localVal & maskVal) == (targetVal & maskVal))
                    {
                        Trace.Step("src/Pages/Mirroring/IsOnActiveLocalSubnet.cs:41", "enter if");
                        return true;
                    }
                }
            }
        }
        catch
        {
            Trace.Step("src/Pages/Mirroring/IsOnActiveLocalSubnet.cs:48", "enter catch");
        }
        return false;
    }
}

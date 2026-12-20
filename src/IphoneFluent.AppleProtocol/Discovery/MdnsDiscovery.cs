using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using IphoneFluent.AppleProtocol.Security;

namespace IphoneFluent.AppleProtocol.Discovery;

public sealed record MdnsDiscoveredEndpoint(
    IPAddress IpAddress,
    ushort Port,
    string InstanceName,
    string TargetHost,
    string? Identifier,
    string? AuthTag,
    string? Model,
    string? Name);

/// <summary>
/// Pure C# DNS-SD / mDNS client for discovering paired iPhones on Wi-Fi without Bonjour / mDNSResponder.
/// Supports both multicast (224.0.0.251:5353) and unicast (cached-IP:5353, QU bit) queries plus authTag validation.
/// </summary>
public static class MdnsDiscovery
{
    public const string RemotePairingService = "_remotepairing._tcp.local.";
    public const string AppleMobDev2Service = "_apple-mobdev2._tcp.local.";
    public const int MdnsPort = 5353;
    private static readonly IPAddress MdnsMulticastV4 = IPAddress.Parse("224.0.0.251");

    public static async Task<IReadOnlyList<MdnsDiscoveredEndpoint>> DiscoverRemotePairingAsync(
        IPAddress? cachedWifiIp = null,
        byte[]? expectedAltIrk = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        var window = timeout ?? TimeSpan.FromMilliseconds(1200);
        byte[] queryUnicast = BuildDnsPtrQuery(RemotePairingService, transactionId: 0x4150, unicastResponse: true);
        byte[] queryMulticast = BuildDnsPtrQuery(RemotePairingService, transactionId: 0x4151, unicastResponse: false);

        var discovered = new List<MdnsDiscoveredEndpoint>();
        var dedup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var bindIps = GetMulticastBindIpv4Addresses();
        using var matchCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var tasks = new List<Task<List<MdnsDiscoveredEndpoint>>>();

        // Listen for multicast 224.0.0.251:5353 responses on real LAN interfaces in case iOS
        // answers via multicast rather than unicast QU back to our ephemeral port.
        tasks.Add(ListenMulticastResponsesAsync(bindIps, window, matchCts.Token));

        foreach (var localIp in bindIps)
        {
            tasks.Add(QueryInterfaceAsync(localIp, queryUnicast, null, window, expectedAltIrk, matchCts, forceEndpointIp: null));
            tasks.Add(QueryInterfaceAsync(localIp, queryMulticast, null, window, expectedAltIrk, matchCts, forceEndpointIp: null));
        }

        if (cachedWifiIp is { AddressFamily: AddressFamily.InterNetwork } &&
            !IPAddress.IsLoopback(cachedWifiIp))
        {
            tasks.Add(QueryInterfaceAsync(IPAddress.Any, queryUnicast, new IPEndPoint(cachedWifiIp, MdnsPort), window, expectedAltIrk, matchCts, forceEndpointIp: null));
        }

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        foreach (var batch in results)
        {
            foreach (var ep in batch)
            {
                if (!MatchesAltIrk(ep, expectedAltIrk))
                {
                    continue;
                }

                string key = $"{ep.IpAddress}:{ep.Port}";
                if (dedup.Add(key))
                {
                    discovered.Add(ep);
                }
            }
        }

        return discovered;
    }

    private static bool MatchesAltIrk(MdnsDiscoveredEndpoint ep, byte[]? expectedAltIrk)
    {
        if (expectedAltIrk is not { Length: 16 })
        {
            return true;
        }
        return !string.IsNullOrEmpty(ep.Identifier) &&
               !string.IsNullOrEmpty(ep.AuthTag) &&
               SipHash24.ValidateRemotePairingAuthTag(expectedAltIrk, ep.Identifier, ep.AuthTag);
    }

    /// <summary>
    /// Queries a remote peer directly over UDP port 5353 (e.g., across a Tailscale VPN IP)
    /// and binds returned service endpoints to the routable <paramref name="peerIp"/>.
    /// </summary>
    public static async Task<IReadOnlyList<MdnsDiscoveredEndpoint>> DiscoverRemotePairingUnicastAsync(
        IPAddress peerIp,
        byte[]? expectedAltIrk = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        var window = timeout ?? TimeSpan.FromMilliseconds(1400);
        byte[] query = BuildDnsPtrQuery(RemotePairingService, transactionId: 0x5453, unicastResponse: true);
        var bindAddr = peerIp.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any;
        using var dummyCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var batch = await QueryInterfaceAsync(
            bindAddr,
            query,
            new IPEndPoint(peerIp, MdnsPort),
            window,
            expectedAltIrk,
            dummyCts,
            forceEndpointIp: peerIp).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        var discovered = new List<MdnsDiscoveredEndpoint>();
        var dedup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ep in batch)
        {
            if (expectedAltIrk is { Length: 16 })
            {
                if (string.IsNullOrEmpty(ep.Identifier) || string.IsNullOrEmpty(ep.AuthTag) ||
                    !SipHash24.ValidateRemotePairingAuthTag(expectedAltIrk, ep.Identifier, ep.AuthTag))
                {
                    continue;
                }
            }

            if (dedup.Add($"{ep.IpAddress}:{ep.Port}"))
            {
                discovered.Add(ep);
            }
        }
        return discovered;
    }

    public static bool ValidateAppleMobDev2AuthTag(string hostId, string serviceIdentifier, string base64AuthTag)
    {
        try
        {
            byte[] decoded = Convert.FromBase64String(base64AuthTag.Trim());
            if (decoded.Length < 8) return false;

            byte[] key = AppleCrypto.HkdfSha512(
                Encoding.UTF8.GetBytes(hostId),
                ReadOnlySpan<byte>.Empty,
                ReadOnlySpan<byte>.Empty,
                32);

            byte[] hmac = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(serviceIdentifier));
            return CryptographicOperations.FixedTimeEquals(hmac.AsSpan(0, 8), decoded.AsSpan(0, 8));
        }
        catch
        {
            return false;
        }
    }

    public static byte[] BuildDnsPtrQuery(string serviceName, ushort transactionId = 0, bool unicastResponse = true)
    {
        using var ms = new MemoryStream(64);
        Span<byte> hdr = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(hdr[..2], transactionId);
        // Flags=0, QDCOUNT=1
        BinaryPrimitives.WriteUInt16BigEndian(hdr.Slice(4, 2), 1);
        ms.Write(hdr);

        foreach (string label in serviceName.TrimEnd('.').Split('.'))
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(label);
            ms.WriteByte((byte)utf8.Length);
            ms.Write(utf8);
        }
        ms.WriteByte(0x00);

        Span<byte> qTail = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(qTail[..2], 12); // QTYPE = PTR
        BinaryPrimitives.WriteUInt16BigEndian(qTail.Slice(2, 2), unicastResponse ? (ushort)0x8001 : (ushort)0x0001);
        ms.Write(qTail);
        return ms.ToArray();
    }

    public static IReadOnlyList<MdnsDiscoveredEndpoint> ParseDnsResponse(
        byte[] packet,
        IPAddress senderIp,
        IPAddress? forceEndpointIp = null)
    {
        if (packet.Length < 12) return Array.Empty<MdnsDiscoveredEndpoint>();

        ushort qdCount = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(4, 2));
        ushort anCount = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(6, 2));
        ushort nsCount = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(8, 2));
        ushort arCount = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(10, 2));

        int offset = 12;
        for (int i = 0; i < qdCount; i++)
        {
            ReadDnsName(packet, ref offset);
            if (offset + 4 > packet.Length) return Array.Empty<MdnsDiscoveredEndpoint>();
            offset += 4;
        }

        int totalRr = anCount + nsCount + arCount;
        var srvRecords = new Dictionary<string, (ushort Port, string Target)>(StringComparer.OrdinalIgnoreCase);
        var txtRecords = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var hostIpv4s = new Dictionary<string, List<IPAddress>>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < totalRr && offset < packet.Length; i++)
        {
            string rrName = ReadDnsName(packet, ref offset);
            if (offset + 10 > packet.Length) break;

            ushort rrType = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset, 2));
            offset += 8; // type(2) + class(2) + ttl(4)
            ushort rdLen = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset, 2));
            offset += 2;

            if (offset + rdLen > packet.Length) break;
            int rdataEnd = offset + rdLen;

            switch (rrType)
            {
                case 33: // SRV
                    if (rdLen >= 6)
                    {
                        offset += 4; // priority + weight
                        ushort port = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset, 2));
                        offset += 2;
                        string target = ReadDnsName(packet, ref offset, rdataEnd);
                        if (port > 0)
                        {
                            srvRecords[rrName] = (port, target);
                        }
                    }
                    break;

                case 16: // TXT
                    var kv = ParseTxtRdata(packet.AsSpan(offset, rdLen));
                    if (kv.Count > 0)
                    {
                        txtRecords[rrName] = kv;
                    }
                    break;

                case 1: // A
                    if (rdLen == 4)
                    {
                        if (!hostIpv4s.TryGetValue(rrName, out var list))
                        {
                            list = [];
                            hostIpv4s[rrName] = list;
                        }
                        list.Add(new IPAddress(packet.AsSpan(offset, 4)));
                    }
                    break;
            }

            offset = rdataEnd;
        }

        var result = new List<MdnsDiscoveredEndpoint>(srvRecords.Count);
        foreach (var (instanceName, (port, target)) in srvRecords)
        {
            txtRecords.TryGetValue(instanceName, out var txt);

            string? identifier = txt is not null && txt.TryGetValue("identifier", out var id) ? id : null;
            string? authTag = txt is not null && txt.TryGetValue("authTag", out var tag) ? tag : null;
            string? model = txt is not null && txt.TryGetValue("model", out var mdl) ? mdl : null;
            string? name = txt is not null && txt.TryGetValue("name", out var nm) ? nm : null;

            if (forceEndpointIp is not null)
            {
                result.Add(new MdnsDiscoveredEndpoint(forceEndpointIp, port, instanceName, target, identifier, authTag, model, name));
                continue;
            }

            // A host can publish several A records (e.g. Wi-Fi plus a second interface). Prefer the
            // address on the responder's subnet, then emit the rest as fallbacks so a stale or
            // unreachable first record does not hide the working one.
            if (!hostIpv4s.TryGetValue(target, out var mapped) || mapped.Count == 0)
            {
                result.Add(new MdnsDiscoveredEndpoint(senderIp, port, instanceName, target, identifier, authTag, model, name));
                continue;
            }

            IEnumerable<IPAddress> ordered = mapped
                .OrderByDescending(ip => SameSubnet24(ip, senderIp))
                .ThenBy(ip => ip.Equals(senderIp) ? 0 : 1);
            foreach (IPAddress ip in ordered)
            {
                result.Add(new MdnsDiscoveredEndpoint(ip, port, instanceName, target, identifier, authTag, model, name));
            }
        }
        return result;
    }

    private static async Task<List<MdnsDiscoveredEndpoint>> ListenMulticastResponsesAsync(
        IReadOnlyList<IPAddress> bindIps,
        TimeSpan window,
        CancellationToken ct)
    {
        var results = new List<MdnsDiscoveredEndpoint>();
        try
        {
            using var udp = new UdpClient();
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, MdnsPort));
            foreach (var localIp in bindIps)
            {
                if (localIp.Equals(IPAddress.Any)) continue;
                try { udp.JoinMulticastGroup(MdnsMulticastV4, localIp); } catch { }
            }

            using var deadlineCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadlineCts.CancelAfter(window);
            while (!deadlineCts.IsCancellationRequested)
            {
                var recv = await udp.ReceiveAsync(deadlineCts.Token).ConfigureAwait(false);
                results.AddRange(ParseDnsResponse(recv.Buffer, recv.RemoteEndPoint.Address));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
        return results;
    }

    private static async Task<List<MdnsDiscoveredEndpoint>> QueryInterfaceAsync(
        IPAddress bindIp,
        byte[] queryPacket,
        IPEndPoint? unicastTarget,
        TimeSpan window,
        byte[]? expectedAltIrk,
        CancellationTokenSource sharedMatchCts,
        IPAddress? forceEndpointIp = null)
    {
        var results = new List<MdnsDiscoveredEndpoint>();
        try
        {
            using var udp = new UdpClient(new IPEndPoint(bindIp, 0));
            if (unicastTarget is null && bindIp.AddressFamily == AddressFamily.InterNetwork && !bindIp.Equals(IPAddress.Any))
            {
                try
                {
                    udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, bindIp.GetAddressBytes());
                }
                catch
                {
                }
            }

            var target = unicastTarget ?? new IPEndPoint(MdnsMulticastV4, MdnsPort);
            await udp.SendAsync(queryPacket, target, sharedMatchCts.Token).ConfigureAwait(false);

            using var deadlineCts = CancellationTokenSource.CreateLinkedTokenSource(sharedMatchCts.Token);
            deadlineCts.CancelAfter(window);

            while (!deadlineCts.IsCancellationRequested)
            {
                var recv = await udp.ReceiveAsync(deadlineCts.Token).ConfigureAwait(false);
                var parsed = ParseDnsResponse(recv.Buffer, recv.RemoteEndPoint.Address, forceEndpointIp);
                results.AddRange(parsed);
                if (parsed.Any(ep => MatchesAltIrk(ep, expectedAltIrk)))
                {
                    // Short grace pause so any companion multicast/unicast packet lands before early exit.
                    sharedMatchCts.CancelAfter(80);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
        return results;
    }

    private static List<IPAddress> GetMulticastBindIpv4Addresses()
    {
        var ips = new List<IPAddress>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            if (IsVirtualOrTunnelAdapter(nic.Name, nic.Description)) continue;

            foreach (var ua in nic.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                if (IsVirtualOrTailscaleIpv4(ua.Address)) continue;
                ips.Add(ua.Address);
            }
        }
        if (ips.Count == 0)
        {
            ips.Add(IPAddress.Any);
        }
        return ips;
    }

    internal static bool IsVirtualOrTunnelAdapter(string name, string description)
    {
        string combined = $"{name} {description}";
        return combined.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Wintun", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("WireGuard", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("WSL", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("vEthernet", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsVirtualOrTailscaleIpv4(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        if (IPAddress.IsLoopback(ip)) return true;
        byte[] oct = ip.GetAddressBytes();
        if (oct[0] == 169 && oct[1] == 254) return true; // APIPA link-local
        // Tailscale CGNAT range 100.64.0.0/10 (100.64.0.0 - 100.127.255.255)
        if (oct[0] == 100 && oct[1] >= 64 && oct[1] <= 127) return true;
        return false;
    }

    private static Dictionary<string, string> ParseTxtRdata(ReadOnlySpan<byte> rdata)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int i = 0;
        while (i < rdata.Length)
        {
            int len = rdata[i++];
            if (i + len > rdata.Length) break;
            string entry = Encoding.UTF8.GetString(rdata.Slice(i, len));
            i += len;
            int eq = entry.IndexOf('=');
            if (eq > 0)
            {
                dict[entry[..eq]] = entry[(eq + 1)..];
            }
        }
        return dict;
    }

    private static bool SameSubnet24(IPAddress a, IPAddress b)
    {
        if (a.AddressFamily != AddressFamily.InterNetwork || b.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }
        byte[] x = a.GetAddressBytes();
        byte[] y = b.GetAddressBytes();
        return x[0] == y[0] && x[1] == y[1] && x[2] == y[2];
    }

    private static string ReadDnsName(byte[] packet, ref int offset, int? limit = null)
    {
        int end = limit ?? packet.Length;
        var labels = new List<string>();
        int current = offset;
        bool jumped = false;
        int safety = 0;

        while (current < end && safety++ < 64)
        {
            byte len = packet[current];
            if (len == 0)
            {
                current++;
                if (!jumped) offset = current;
                break;
            }
            if ((len & 0xC0) == 0xC0)
            {
                if (current + 1 >= end) break;
                int ptr = ((len & 0x3F) << 8) | packet[current + 1];
                if (!jumped) offset = current + 2;
                jumped = true;
                current = ptr;
                end = packet.Length;
                continue;
            }

            current++;
            if (current + len > end) break;
            labels.Add(Encoding.UTF8.GetString(packet, current, len));
            current += len;
            if (!jumped) offset = current;
        }

        return labels.Count == 0 ? string.Empty : string.Join('.', labels) + ".";
    }
}

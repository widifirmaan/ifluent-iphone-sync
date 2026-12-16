using System.Buffers.Binary;
using System.Net;
using System.Text;
using IphoneFluent.AppleProtocol.Ddi;
using IphoneFluent.AppleProtocol.Discovery;
using IphoneFluent.AppleProtocol.Tunnel;

namespace IphoneFluent.Protocol.Tests;

public sealed class TunnelAndDiscoveryTests
{
    [Fact]
    public void TunnelPacketCodec_BuildsValidIpv6TcpAndUdpWithChecksums()
    {
        byte[] srcIp = IPAddress.Parse("fd00::1").GetAddressBytes();
        byte[] dstIp = IPAddress.Parse("fd00::2").GetAddressBytes();

        byte[] tcpPkt = TunnelPacketCodec.BuildIpv6TcpPacket(
            srcIp, dstIp, 50000, 60000, 1234, 5678, TcpHeaderFlags.Ack | TcpHeaderFlags.Psh, 65535, "hi"u8);
        Assert.True(TunnelPacketCodec.TryParseIpv6(tcpPkt, out var parsedV6));
        Assert.Equal(TunnelPacketCodec.ProtoTcp, parsedV6.NextHeader);
        Assert.True(TunnelPacketCodec.TryParseTcp(parsedV6.Payload, out var parsedTcp));
        Assert.Equal(50000, parsedTcp.SourcePort);
        Assert.Equal(60000, parsedTcp.DestinationPort);
        Assert.Equal(1234u, parsedTcp.SequenceNumber);
        Assert.Equal("hi", Encoding.UTF8.GetString(parsedTcp.Payload.Span));

        byte[] udpPkt = TunnelPacketCodec.BuildIpv6UdpPacket(srcIp, dstIp, 51000, 52000, [0x11, 0x22, 0x33]);
        Assert.True(TunnelPacketCodec.TryParseIpv6(udpPkt, out var udpV6));
        Assert.Equal(TunnelPacketCodec.ProtoUdp, udpV6.NextHeader);
        Assert.True(TunnelPacketCodec.TryParseUdp(udpV6.Payload, out var parsedUdp));
        Assert.Equal([0x11, 0x22, 0x33], parsedUdp.Payload.ToArray());
        ushort udpChecksum = BinaryPrimitives.ReadUInt16BigEndian(udpV6.Payload.Span.Slice(6, 2));
        Assert.NotEqual(0, udpChecksum);
    }

    [Fact]
    public void MdnsDiscovery_ParsesCompressedSrvTxtAndARecords_AndBuildsQuery()
    {
        byte[] query = MdnsDiscovery.BuildDnsPtrQuery(MdnsDiscovery.RemotePairingService, 0x4150, unicastResponse: true);
        Assert.Equal(0x41, query[0]);
        Assert.Equal(0x50, query[1]);
        Assert.Equal(0x80, query[^2]);
        Assert.Equal(0x01, query[^1]);

        byte[] mockResp = BuildMockMdnsResponse(
            "device1._remotepairing._tcp.local",
            "iphone.local",
            IPAddress.Parse("192.168.1.77"),
            51234,
            ["identifier=ID-1", "authTag=kXjlTr2l", "model=iPhone17,1"]);

        var endpoints = MdnsDiscovery.ParseDnsResponse(mockResp, IPAddress.Parse("192.168.1.77"));
        Assert.Single(endpoints);
        Assert.Equal(IPAddress.Parse("192.168.1.77"), endpoints[0].IpAddress);
        Assert.Equal(51234, endpoints[0].Port);
        Assert.Equal("ID-1", endpoints[0].Identifier);
        Assert.Equal("kXjlTr2l", endpoints[0].AuthTag);
        Assert.Equal("iPhone17,1", endpoints[0].Model);
    }

    [Fact]
    public void MdnsDiscovery_ValidatesAppleMobDev2AuthTag()
    {
        const string hostId = "HOST-UUID-TEST";
        const string identifier = "AABBCCDDEEFF";
        byte[] key = AppleProtocol.Security.AppleCrypto.HkdfSha512(
            Encoding.UTF8.GetBytes(hostId), ReadOnlySpan<byte>.Empty, ReadOnlySpan<byte>.Empty, 32);
        byte[] mac = System.Security.Cryptography.HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(identifier))[..8];
        string b64 = Convert.ToBase64String(mac);

        Assert.True(MdnsDiscovery.ValidateAppleMobDev2AuthTag(hostId, identifier, b64));
        Assert.False(MdnsDiscovery.ValidateAppleMobDev2AuthTag(hostId, "OTHER", b64));
    }

    [Fact]
    public void DdiManager_MapsIosVersionsToCorrectDdiKind()
    {
        Assert.Null(DdiManager.SelectKindForIosVersion("16.7.8"));
        Assert.Equal(DdiKind.Personalized, DdiManager.SelectKindForIosVersion("17.5.1"));
        Assert.Equal(DdiKind.Personalized, DdiManager.SelectKindForIosVersion("26.4"));
        Assert.Equal(DdiKind.Cryptex, DdiManager.SelectKindForIosVersion("27.0"));
        Assert.Equal(DdiKind.Cryptex, DdiManager.SelectKindForIosVersion("28.1"));
    }

    private static byte[] BuildMockMdnsResponse(
        string instanceName,
        string hostTarget,
        IPAddress ipv4,
        ushort port,
        string[] txtItems)
    {
        using var ms = new MemoryStream();
        Span<byte> hdr = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(hdr[2..4], 0x8400);
        BinaryPrimitives.WriteUInt16BigEndian(hdr[6..8], 3); // ANCOUNT=3 (SRV, TXT, A)
        ms.Write(hdr);

        void WriteName(string name)
        {
            foreach (string part in name.Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                byte[] b = Encoding.UTF8.GetBytes(part);
                ms.WriteByte((byte)b.Length);
                ms.Write(b);
            }
            ms.WriteByte(0);
        }

        // SRV
        WriteName(instanceName);
        byte[] srvMeta = new byte[10];
        BinaryPrimitives.WriteUInt16BigEndian(srvMeta.AsSpan(0, 2), 33);
        BinaryPrimitives.WriteUInt16BigEndian(srvMeta.AsSpan(2, 2), 1);
        using var srvData = new MemoryStream();
        srvData.Write([0, 0, 0, 0]);
        Span<byte> pBytes = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(pBytes, port);
        srvData.Write(pBytes);
        foreach (string part in hostTarget.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            byte[] b = Encoding.UTF8.GetBytes(part);
            srvData.WriteByte((byte)b.Length);
            srvData.Write(b);
        }
        srvData.WriteByte(0);
        byte[] srvBytes = srvData.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(srvMeta.AsSpan(8, 2), (ushort)srvBytes.Length);
        ms.Write(srvMeta);
        ms.Write(srvBytes);

        // TXT
        WriteName(instanceName);
        byte[] txtMeta = new byte[10];
        BinaryPrimitives.WriteUInt16BigEndian(txtMeta.AsSpan(0, 2), 16);
        BinaryPrimitives.WriteUInt16BigEndian(txtMeta.AsSpan(2, 2), 1);
        using var txtData = new MemoryStream();
        foreach (string t in txtItems)
        {
            byte[] b = Encoding.UTF8.GetBytes(t);
            txtData.WriteByte((byte)b.Length);
            txtData.Write(b);
        }
        byte[] txtBytes = txtData.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(txtMeta.AsSpan(8, 2), (ushort)txtBytes.Length);
        ms.Write(txtMeta);
        ms.Write(txtBytes);

        // A
        WriteName(hostTarget);
        byte[] aMeta = new byte[10];
        BinaryPrimitives.WriteUInt16BigEndian(aMeta.AsSpan(0, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(aMeta.AsSpan(2, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(aMeta.AsSpan(8, 2), 4);
        ms.Write(aMeta);
        ms.Write(ipv4.GetAddressBytes());

        return ms.ToArray();
    }
}

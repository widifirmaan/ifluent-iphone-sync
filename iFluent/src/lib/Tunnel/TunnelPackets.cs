using System.Buffers.Binary;

namespace IphoneFluent.AppleProtocol.Tunnel;

[Flags]
public enum TcpHeaderFlags : byte
{
    None = 0,
    Fin = 0x01,
    Syn = 0x02,
    Rst = 0x04,
    Psh = 0x08,
    Ack = 0x10
}

// Minimal IPv6/TCP/UDP packet codec for the userspace CDTunnel stack. RFC 8200 (IPv6 + upper-layer checksum), RFC 793 (TCP header/flags), RFC 768 (UDP). Upstream pymobiledevice3 uses pmd-pytcp (doronz88/pmd-pytcp) for the same job.
public static class TunnelPacketCodec
{
    public const int Ipv6HeaderSize = 40;
    public const byte ProtoTcp = 6;
    public const byte ProtoUdp = 17;

    public readonly record struct ParsedIpv6(
        byte NextHeader,
        ReadOnlyMemory<byte> Payload);

    public readonly record struct ParsedTcp(
        ushort SourcePort,
        ushort DestinationPort,
        uint SequenceNumber,
        uint AckNumber,
        TcpHeaderFlags Flags,
        ushort Window,
        ReadOnlyMemory<byte> Payload);

    public readonly record struct ParsedUdp(
        ushort SourcePort,
        ushort DestinationPort,
        ReadOnlyMemory<byte> Payload);

    public static bool TryParseIpv6(byte[] packet, out ParsedIpv6 ipv6)
    {
        ipv6 = default;
        if (packet.Length < Ipv6HeaderSize) return false;
        if ((packet[0] >> 4) != 6) return false;

        ushort payloadLen = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(4, 2));
        if (Ipv6HeaderSize + payloadLen > packet.Length) return false;

        byte nextHeader = packet[6];
        ipv6 = new ParsedIpv6(nextHeader, packet.AsMemory(Ipv6HeaderSize, payloadLen));
        return true;
    }

    public static bool TryParseTcp(ReadOnlyMemory<byte> segment, out ParsedTcp tcp)
    {
        tcp = default;
        if (segment.Length < 20) return false;
        var s = segment.Span;

        ushort srcPort = BinaryPrimitives.ReadUInt16BigEndian(s[..2]);
        ushort dstPort = BinaryPrimitives.ReadUInt16BigEndian(s.Slice(2, 2));
        uint seq = BinaryPrimitives.ReadUInt32BigEndian(s.Slice(4, 4));
        uint ack = BinaryPrimitives.ReadUInt32BigEndian(s.Slice(8, 4));
        int dataOffset = (s[12] >> 4) * 4;
        if (dataOffset < 20 || dataOffset > segment.Length) return false;

        var flags = (TcpHeaderFlags)(s[13] & 0x3F);
        ushort window = BinaryPrimitives.ReadUInt16BigEndian(s.Slice(14, 2));
        tcp = new ParsedTcp(srcPort, dstPort, seq, ack, flags, window, segment[dataOffset..]);
        return true;
    }

    public static bool TryParseUdp(ReadOnlyMemory<byte> datagram, out ParsedUdp udp)
    {
        udp = default;
        if (datagram.Length < 8) return false;
        var s = datagram.Span;

        ushort srcPort = BinaryPrimitives.ReadUInt16BigEndian(s[..2]);
        ushort dstPort = BinaryPrimitives.ReadUInt16BigEndian(s.Slice(2, 2));
        ushort len = BinaryPrimitives.ReadUInt16BigEndian(s.Slice(4, 2));
        if (len < 8 || len > datagram.Length) return false;

        udp = new ParsedUdp(srcPort, dstPort, datagram.Slice(8, len - 8));
        return true;
    }

    public static byte[] BuildIpv6TcpPacket(
        ReadOnlySpan<byte> srcIp16,
        ReadOnlySpan<byte> dstIp16,
        ushort srcPort,
        ushort dstPort,
        uint seq,
        uint ack,
        TcpHeaderFlags flags,
        ushort window,
        ReadOnlySpan<byte> payload,
        ushort? synMss = null)
    {
        int tcpHeaderLen = synMss.HasValue ? 24 : 20;
        int tcpTotalLen = tcpHeaderLen + payload.Length;
        if (tcpTotalLen > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(payload), "IPv6 TCP segment exceeds the 65535-byte maximum length.");
        }
        byte[] packet = new byte[Ipv6HeaderSize + tcpTotalLen];

        WriteIpv6Header(packet, srcIp16, dstIp16, ProtoTcp, (ushort)tcpTotalLen);

        var tcp = packet.AsSpan(Ipv6HeaderSize, tcpTotalLen);
        BinaryPrimitives.WriteUInt16BigEndian(tcp[..2], srcPort);
        BinaryPrimitives.WriteUInt16BigEndian(tcp.Slice(2, 2), dstPort);
        BinaryPrimitives.WriteUInt32BigEndian(tcp.Slice(4, 4), seq);
        BinaryPrimitives.WriteUInt32BigEndian(tcp.Slice(8, 4), ack);
        tcp[12] = (byte)((tcpHeaderLen / 4) << 4);
        tcp[13] = (byte)flags;
        BinaryPrimitives.WriteUInt16BigEndian(tcp.Slice(14, 2), window);
        // Checksum [16..18] = 0, Urgent [18..20] = 0
        if (synMss.HasValue)
        {
            tcp[20] = 0x02; // MSS option kind
            tcp[21] = 0x04; // length
            BinaryPrimitives.WriteUInt16BigEndian(tcp.Slice(22, 2), synMss.Value);
        }
        payload.CopyTo(tcp[tcpHeaderLen..]);

        ushort checksum = ComputeIpv6UpperChecksum(srcIp16, dstIp16, ProtoTcp, tcp);
        BinaryPrimitives.WriteUInt16BigEndian(tcp.Slice(16, 2), checksum);
        return packet;
    }

    public static byte[] BuildIpv6UdpPacket(
        ReadOnlySpan<byte> srcIp16,
        ReadOnlySpan<byte> dstIp16,
        ushort srcPort,
        ushort dstPort,
        ReadOnlySpan<byte> payload)
    {
        int udpTotalLen = 8 + payload.Length;
        if (udpTotalLen > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(payload), "IPv6 UDP datagram exceeds the 65535-byte maximum length.");
        }
        byte[] packet = new byte[Ipv6HeaderSize + udpTotalLen];

        WriteIpv6Header(packet, srcIp16, dstIp16, ProtoUdp, (ushort)udpTotalLen);

        var udp = packet.AsSpan(Ipv6HeaderSize, udpTotalLen);
        BinaryPrimitives.WriteUInt16BigEndian(udp[..2], srcPort);
        BinaryPrimitives.WriteUInt16BigEndian(udp.Slice(2, 2), dstPort);
        BinaryPrimitives.WriteUInt16BigEndian(udp.Slice(4, 2), (ushort)udpTotalLen);
        payload.CopyTo(udp[8..]);

        ushort checksum = ComputeIpv6UpperChecksum(srcIp16, dstIp16, ProtoUdp, udp);
        if (checksum == 0) checksum = 0xFFFF; // RFC 8200 mandatory for IPv6 UDP
        BinaryPrimitives.WriteUInt16BigEndian(udp.Slice(6, 2), checksum);
        return packet;
    }

    private static void WriteIpv6Header(
        Span<byte> packet,
        ReadOnlySpan<byte> srcIp16,
        ReadOnlySpan<byte> dstIp16,
        byte nextHeader,
        ushort payloadLen)
    {
        packet[0] = 0x60; // version=6
        BinaryPrimitives.WriteUInt16BigEndian(packet.Slice(4, 2), payloadLen);
        packet[6] = nextHeader;
        packet[7] = 64;   // Hop Limit
        srcIp16.CopyTo(packet.Slice(8, 16));
        dstIp16.CopyTo(packet.Slice(24, 16));
    }

    public static ushort ComputeIpv6UpperChecksum(
        ReadOnlySpan<byte> srcIp16,
        ReadOnlySpan<byte> dstIp16,
        byte protocol,
        ReadOnlySpan<byte> upperSegment)
    {
        uint sum = 0;
        for (int i = 0; i < 16; i += 2)
        {
            sum += BinaryPrimitives.ReadUInt16BigEndian(srcIp16.Slice(i, 2));
            sum += BinaryPrimitives.ReadUInt16BigEndian(dstIp16.Slice(i, 2));
        }

        uint len = (uint)upperSegment.Length;
        sum += (len >> 16) & 0xFFFF;
        sum += len & 0xFFFF;
        sum += protocol;

        int off = 0;
        while (off + 1 < upperSegment.Length)
        {
            sum += BinaryPrimitives.ReadUInt16BigEndian(upperSegment.Slice(off, 2));
            off += 2;
        }
        if (off < upperSegment.Length)
        {
            sum += (uint)(upperSegment[off] << 8);
        }

        while ((sum >> 16) != 0)
        {
            sum = (sum & 0xFFFF) + (sum >> 16);
        }
        return (ushort)(~sum & 0xFFFF);
    }
}

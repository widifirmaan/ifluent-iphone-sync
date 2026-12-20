using System.Buffers.Binary;
using System.Text;

namespace IphoneFluent.AppleProtocol.Services.DisplayStream;

public readonly record struct RtpPacket(
    bool Marker,
    byte PayloadType,
    ushort SequenceNumber,
    uint Timestamp,
    uint Ssrc,
    ReadOnlyMemory<byte> Payload)
{
    public static bool TryParse(byte[] buffer, out RtpPacket packet)
    {
        packet = default;
        if (buffer.Length < 12) return false;
        byte b0 = buffer[0];
        if ((b0 >> 6) != 2) return false;

        bool padding = (b0 & 0x20) != 0;
        bool extension = (b0 & 0x10) != 0;
        int csrcCount = b0 & 0x0F;

        byte b1 = buffer[1];
        bool marker = (b1 & 0x80) != 0;
        byte payloadType = (byte)(b1 & 0x7F);
        ushort seq = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(2, 2));
        uint ts = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(4, 4));
        uint ssrc = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(8, 4));

        int offset = 12 + csrcCount * 4;
        if (offset > buffer.Length) return false;

        if (extension)
        {
            if (offset + 4 > buffer.Length) return false;
            int extWords = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(offset + 2, 2));
            offset += 4 + extWords * 4;
            if (offset > buffer.Length) return false;
        }

        int end = buffer.Length;
        if (padding)
        {
            int padLen = buffer[^1];
            if (padLen == 0 || padLen > end - offset) return false;
            end -= padLen;
        }

        packet = new RtpPacket(marker, payloadType, seq, ts, ssrc, buffer.AsMemory(offset, end - offset));
        return true;
    }
}

public static class RtcpCodec
{
    public const byte PtSenderReport = 200;
    public const byte PtReceiverReport = 201;
    public const byte PtSdes = 202;
    public const byte PtApp = 204;
    public const byte PtPsfb = 206;

    private static readonly byte[] AppNameFrameAck = [0x00, 0x00, 0x00, 0x05];

    public static bool IsRtcp(ReadOnlySpan<byte> buf) =>
        buf.Length >= 4 && (buf[0] >> 6) == 2 && buf[1] >= PtSenderReport && buf[1] <= PtPsfb;

    public static (uint Ssrc, uint NtpMiddle)? ParseFirstSenderReport(ReadOnlySpan<byte> buf)
    {
        int off = 0;
        while (off + 4 <= buf.Length)
        {
            byte pt = buf[off + 1];
            int words = BinaryPrimitives.ReadUInt16BigEndian(buf.Slice(off + 2, 2));
            int pktLen = (words + 1) * 4;
            if (pktLen == 0 || off + pktLen > buf.Length) break;

            if (pt == PtSenderReport && pktLen >= 16)
            {
                uint ssrc = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(off + 4, 4));
                uint ntpMsw = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(off + 8, 4));
                uint ntpLsw = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(off + 12, 4));
                uint ntpMid = (ntpMsw << 16) | (ntpLsw >> 16);
                return (ssrc, ntpMid);
            }
            off += pktLen;
        }
        return null;
    }

    public static byte[] BuildFrameAck(uint ourSsrc, uint rtpTimestamp)
    {
        byte[] pkt = new byte[16];
        pkt[0] = 0x80;
        pkt[1] = PtApp;
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(2, 2), 3); // 16 / 4 - 1
        BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(4, 4), ourSsrc);
        AppNameFrameAck.CopyTo(pkt.AsSpan(8, 4));
        BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(12, 4), rtpTimestamp);
        return pkt;
    }

    public static byte[] BuildRctl(uint ourSsrc, ushort clockMs, ushort frames, ushort highestSeqRelative)
    {
        byte[] pkt = new byte[32];
        pkt[0] = 0x80;
        pkt[1] = PtApp;
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(2, 2), 7); // 32 / 4 - 1
        BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(4, 4), ourSsrc);
        "RCTL"u8.CopyTo(pkt.AsSpan(8, 4));
        pkt[12] = 0x85; pkt[13] = 0x00; pkt[14] = 0x00; pkt[15] = 0x04;
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(16, 2), frames);
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(24, 2), clockMs);
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(28, 2), highestSeqRelative);
        return pkt;
    }

    public static byte[] BuildPli(uint ourSsrc, uint mediaSsrc)
    {
        byte[] pkt = new byte[12];
        pkt[0] = 0x81; // V=2, FMT=1 (PLI)
        pkt[1] = PtPsfb;
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(2, 2), 2);
        BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(4, 4), ourSsrc);
        BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(8, 4), mediaSsrc);
        return pkt;
    }

    public static byte[] BuildFir(uint ourSsrc, uint mediaSsrc, byte seqNr)
    {
        // RFC 5104 §4.3.1: common header (sender SSRC, media SSRC=0) + FCI (SSRC, seq, 3 reserved).
        byte[] pkt = new byte[20];
        pkt[0] = 0x84; // V=2, FMT=4 (FIR)
        pkt[1] = PtPsfb;
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(2, 2), 4);
        BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(4, 4), ourSsrc);
        // [8..12] media SSRC = 0 per spec
        BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(12, 4), mediaSsrc);
        pkt[16] = seqNr;
        return pkt;
    }

    public static byte[] BuildReceiverReport(uint ourSsrc, uint mediaSsrc, uint highestSeq, uint lsr = 0, uint dlsr = 0)
    {
        byte[] pkt = new byte[32];
        pkt[0] = 0x81; // V=2, RC=1
        pkt[1] = PtReceiverReport;
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(2, 2), 7);
        BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(4, 4), ourSsrc);
        BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(8, 4), mediaSsrc);
        BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(16, 4), highestSeq);
        BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(24, 4), lsr);
        BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(28, 4), dlsr);
        return pkt;
    }

    public static byte[] BuildSdes(uint ourSsrc, string cname)
    {
        byte[] nameBytes = Encoding.UTF8.GetBytes(cname);
        if (nameBytes.Length > 255) nameBytes = nameBytes[..255];

        using var ms = new MemoryStream(32);
        ms.WriteByte(0x81);
        ms.WriteByte(PtSdes);
        ms.Write([0, 0]);
        Span<byte> ssrcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(ssrcBytes, ourSsrc);
        ms.Write(ssrcBytes);
        ms.WriteByte(1); // CNAME item
        ms.WriteByte((byte)nameBytes.Length);
        ms.Write(nameBytes);
        ms.WriteByte(0);
        while (ms.Length % 4 != 0) ms.WriteByte(0);

        byte[] pkt = ms.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(2, 2), (ushort)(pkt.Length / 4 - 1));
        return pkt;
    }

    public static byte[] BuildRemb(uint ourSsrc, uint mediaSsrc, ulong bitrateBps)
    {
        byte exp = 0;
        ulong mantissa = bitrateBps;
        while (mantissa > 0x3FFFF && exp < 63)
        {
            mantissa >>= 1;
            exp++;
        }
        uint brField = (((uint)exp & 0x3F) << 18) | ((uint)mantissa & 0x3FFFF);

        byte[] pkt = new byte[24];
        pkt[0] = 0x8F; // V=2, FMT=15
        pkt[1] = PtPsfb;
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(2, 2), 5);
        BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(4, 4), ourSsrc);
        "REMB"u8.CopyTo(pkt.AsSpan(12, 4));
        pkt[16] = 1;
        pkt[17] = (byte)((brField >> 16) & 0xFF);
        pkt[18] = (byte)((brField >> 8) & 0xFF);
        pkt[19] = (byte)(brField & 0xFF);
        BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(20, 4), mediaSsrc);
        return pkt;
    }

    public static byte[] BuildKeyframeRequest(uint ourSsrc, uint mediaSsrc, uint highestSeq, byte firSeq, string cname) =>
        [
            .. BuildReceiverReport(ourSsrc, mediaSsrc, highestSeq),
            .. BuildSdes(ourSsrc, cname),
            .. BuildPli(ourSsrc, mediaSsrc),
            .. BuildFir(ourSsrc, mediaSsrc, firSeq)
        ];

    public static byte[] BuildLivenessAndRemb(uint ourSsrc, uint mediaSsrc, uint highestSeq, uint lsr, uint dlsr, ulong bitrateBps, string cname) =>
        [
            .. BuildReceiverReport(ourSsrc, mediaSsrc, highestSeq, lsr, dlsr),
            .. BuildSdes(ourSsrc, cname),
            .. BuildRemb(ourSsrc, mediaSsrc, bitrateBps)
        ];

    public static byte[] BuildReceiverReportAndSdes(uint ourSsrc, uint mediaSsrc, uint highestSeq, uint lsr, uint dlsr, string cname) =>
        [
            .. BuildReceiverReport(ourSsrc, mediaSsrc, highestSeq, lsr, dlsr),
            .. BuildSdes(ourSsrc, cname)
        ];
}

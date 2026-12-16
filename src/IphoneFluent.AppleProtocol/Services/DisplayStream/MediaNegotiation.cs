using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using IphoneFluent.AppleProtocol.Plist;

namespace IphoneFluent.AppleProtocol.Services.DisplayStream;

public sealed class ProtoEncoder
{
    private readonly List<byte> _buf = new(256);

    public void WriteUInt(uint fieldNumber, ulong value)
    {
        WriteTag(fieldNumber, 0);
        WriteVarint(value);
    }

    public void WriteBytes(uint fieldNumber, ReadOnlySpan<byte> bytes)
    {
        WriteTag(fieldNumber, 2);
        WriteVarint((ulong)bytes.Length);
        _buf.AddRange(bytes);
    }

    public void WriteString(uint fieldNumber, string text) =>
        WriteBytes(fieldNumber, Encoding.UTF8.GetBytes(text));

    public void WriteMessage(uint fieldNumber, Action<ProtoEncoder> build)
    {
        var child = new ProtoEncoder();
        build(child);
        WriteBytes(fieldNumber, child.ToArray());
    }

    public byte[] ToArray() => [.. _buf];

    private void WriteTag(uint field, uint wireType) => WriteVarint(((ulong)field << 3) | wireType);

    private void WriteVarint(ulong value)
    {
        while (true)
        {
            byte b = (byte)(value & 0x7F);
            value >>= 7;
            if (value != 0)
            {
                _buf.Add((byte)(b | 0x80));
            }
            else
            {
                _buf.Add(b);
                break;
            }
        }
    }
}

public static class MediaNegotiation
{
    public const int NegotiatorModeCoreDeviceScreen = 5;
    public const int NegotiatorModeCoreDeviceAudio = 6;
    private const string HevcScreenFls = "FLS;MS:-1;LF:-1;LTR;CABAC;POS:0;EOD:1;HTS:2;RR:3;AR:16/9,5/8;XR:16/9,5/8;";

    public static byte[] BuildScreenVideoOffer(string callIdUuid, uint sessionSsrc)
    {
        byte[] blob = BuildScreenMediaBlob(sessionSsrc, GetNtpNow());
        return WrapOfferPlist(callIdUuid, blob, NegotiatorModeCoreDeviceScreen);
    }

    public static byte[] BuildScreenAudioOffer(string callIdUuid, uint sessionSsrc)
    {
        var e = new ProtoEncoder();
        e.WriteUInt(1, 1);
        e.WriteUInt(2, 1);
        e.WriteMessage(3, m =>
        {
            m.WriteUInt(1, sessionSsrc);
            m.WriteUInt(2, 0);
            m.WriteUInt(3, 0);
            m.WriteUInt(4, 24191);
            m.WriteUInt(5, 0);
            m.WriteUInt(6, 0);
        });
        WriteBlobTail(e, GetNtpNow());
        return WrapOfferPlist(callIdUuid, e.ToArray(), NegotiatorModeCoreDeviceAudio);
    }

    public static (ushort RemoteRtcpPort, uint OurSsrc, uint TheirSsrc) ParseStartMediaStreamReply(
        PlistValue replyOutput,
        uint fallbackOurSsrc)
    {
        var sc = replyOutput.Get("connection")?.Get("streamConfig") ?? FindKeyRecursive(replyOutput, "streamConfig");
        if (sc is null)
        {
            return (0, fallbackOurSsrc, 0);
        }

        ushort port = (ushort)(ExtractLosslessUInt(FindKeyRecursive(sc, "SourcePort")) ?? 0);
        uint ours = ExtractLosslessUInt(FindKeyRecursive(sc, "RemoteSSRC")) ?? fallbackOurSsrc;
        if (ours == 0) ours = fallbackOurSsrc;
        uint theirs = ExtractLosslessUInt(FindKeyRecursive(sc, "LocalSSRC")) ?? 0;
        return (port, ours, theirs);
    }

    private static byte[] WrapOfferPlist(string callIdUuid, byte[] rawProtobufBlob, int mode)
    {
        byte[] compressedBlob;
        using (var ms = new MemoryStream())
        {
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            {
                z.Write(rawProtobufBlob);
            }
            compressedBlob = ms.ToArray();
        }

        byte[] remoteEndpoint = BuildCallInfoBlob();
        var dict = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["avcMediaStreamNegotiatorMediaBlob"] = PlistValue.Data(compressedBlob),
            ["avcMediaStreamNegotiatorMode"] = PlistValue.Integer(mode),
            ["avcMediaStreamOptionCallID"] = PlistValue.String(callIdUuid),
            ["avcMediaStreamOptionRemoteEndpointInfo"] = PlistValue.Data(remoteEndpoint)
        });
        return PlistCodec.ToBinaryBytes(dict);
    }

    private static byte[] BuildScreenMediaBlob(uint sessionId, ulong ntpTime)
    {
        static void WriteFormatDesc(ProtoEncoder enc, ulong variant)
        {
            enc.WriteMessage(2, m =>
            {
                m.WriteUInt(1, 1);
                m.WriteUInt(2, variant);
                m.WriteUInt(3, 0xC3C3);
                m.WriteUInt(4, 0);
            });
        }

        var e = new ProtoEncoder();
        e.WriteUInt(1, 1);
        e.WriteUInt(2, 1);
        e.WriteMessage(5, m =>
        {
            m.WriteUInt(1, sessionId);
            m.WriteUInt(2, 0);

            // H.264 PT 123 fallback descriptor
            m.WriteMessage(3, c =>
            {
                c.WriteUInt(1, 123);
                WriteFormatDesc(c, 1);
                WriteFormatDesc(c, 2);
                WriteFormatDesc(c, 1);
                WriteFormatDesc(c, 2);
                c.WriteString(3, "FLS;SW:1;");
                c.WriteUInt(4, 1);
            });

            // HEVC PT 100 primary descriptor
            m.WriteMessage(3, c =>
            {
                c.WriteUInt(1, 100);
                WriteFormatDesc(c, 1);
                WriteFormatDesc(c, 2);
                c.WriteString(3, HevcScreenFls);
                c.WriteUInt(4, 14);
            });

            m.WriteUInt(7, 1);
            m.WriteUInt(8, 63);
            m.WriteUInt(12, 1);
        });
        WriteBlobTail(e, ntpTime);
        return e.ToArray();
    }

    private static byte[] BuildCallInfoBlob()
    {
        var e = new ProtoEncoder();
        e.WriteUInt(1, 0);
        e.WriteUInt(2, 1);
        e.WriteString(3, "Mac15,9");
        e.WriteString(4, "2205.3.1");
        e.WriteString(5, "25F80");
        return e.ToArray();
    }

    private static void WriteBlobTail(ProtoEncoder e, ulong ntpTime)
    {
        static void WriteParam(ProtoEncoder enc, ulong id, ulong val, ulong? flags = null)
        {
            enc.WriteMessage(9, m =>
            {
                m.WriteUInt(1, id);
                m.WriteUInt(2, val);
                if (flags.HasValue) m.WriteUInt(3, flags.Value);
            });
        }

        e.WriteString(6, "Viceroy 1.7.0");
        e.WriteUInt(8, 0);
        WriteParam(e, 0, 20_000_000, 0x18000);
        WriteParam(e, 4074, 0, 0x4000);
        WriteParam(e, 0, 60_000_000, 0x40000);
        WriteParam(e, 0, 40_000_000, 0x3000);
        WriteParam(e, 16, 4100);
        WriteParam(e, 0, 6_000_000, 0x20000);
        WriteParam(e, 4, 6500);
        WriteParam(e, 0, 100_000_000, 0x100000);
        WriteParam(e, 1, 299);
        WriteParam(e, 0, 75_000_000, 0x80000);
        e.WriteUInt(13, ntpTime);
        e.WriteUInt(14, 2);
        e.WriteUInt(16, 0);
        e.WriteUInt(18, 1);
    }

    private static ulong GetNtpNow()
    {
        const ulong UnixToNtpSeconds = 2_208_988_800UL;
        var sinceEpoch = DateTimeOffset.UtcNow - DateTimeOffset.UnixEpoch;
        ulong secs = (ulong)Math.Max(0, (long)sinceEpoch.TotalSeconds) + UnixToNtpSeconds;
        ulong subsecNanos = (ulong)(sinceEpoch.Ticks % TimeSpan.TicksPerSecond) * 100UL;
        ulong frac = (subsecNanos << 32) / 1_000_000_000UL;
        return (secs << 32) | frac;
    }

    private static PlistValue? FindKeyRecursive(PlistValue node, string targetKey)
    {
        if (node.AsDict() is { } dict)
        {
            if (dict.TryGetValue(targetKey, out var direct)) return direct;
            foreach (var v in dict.Values)
            {
                if (FindKeyRecursive(v, targetKey) is { } found) return found;
            }
        }
        else if (node.AsArray() is { } arr)
        {
            foreach (var item in arr)
            {
                if (FindKeyRecursive(item, targetKey) is { } found) return found;
            }
        }
        return null;
    }

    private static uint? ExtractLosslessUInt(PlistValue? val)
    {
        if (val is null) return null;
        if (val.AsUInt64() is { } u) return unchecked((uint)u);
        if (val.AsInt64() is { } i) return unchecked((uint)i);
        return null;
    }
}

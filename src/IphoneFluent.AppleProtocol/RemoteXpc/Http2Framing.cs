using System.Buffers.Binary;
using System.Text;

namespace IphoneFluent.AppleProtocol.RemoteXpc;

public enum Http2FrameType : byte
{
    Data = 0x00,
    Headers = 0x01,
    RstStream = 0x03,
    Settings = 0x04,
    Ping = 0x06,
    GoAway = 0x07,
    WindowUpdate = 0x08
}

public enum Http2SettingId : ushort
{
    MaxConcurrentStreams = 0x03,
    InitialWindowSize = 0x04
}

public readonly record struct Http2Setting(Http2SettingId Id, uint Value);

public abstract record Http2Frame(uint StreamId)
{
    public sealed record DataFrame(uint StreamId, byte[] Payload, bool EndStream) : Http2Frame(StreamId);
    public sealed record HeadersFrame(uint StreamId) : Http2Frame(StreamId);
    public sealed record IgnoredFrame(uint StreamId, Http2FrameType Type) : Http2Frame(StreamId);
    public sealed record RstStreamFrame(uint StreamId, uint ErrorCode) : Http2Frame(StreamId);
    public sealed record SettingsFrame(uint StreamId, byte Flags, IReadOnlyList<Http2Setting> Settings) : Http2Frame(StreamId);
    public sealed record PingFrame(uint StreamId, byte Flags, byte[] OpaqueData) : Http2Frame(StreamId);
    public sealed record WindowUpdateFrame(uint StreamId, uint IncrementSize) : Http2Frame(StreamId);
    public sealed record GoAwayFrame(uint StreamId, uint LastStreamId, uint ErrorCode, string DebugData) : Http2Frame(StreamId);
}

public static class Http2Codec
{
    public const int FrameHeaderSize = 9;
    public static readonly byte[] ClientPreface = "PRI * HTTP/2.0\r\n\r\nSM\r\n\r\n"u8.ToArray();

    public static bool TryParseFrame(ReadOnlySpan<byte> buffer, out Http2Frame? frame, out int consumed)
    {
        frame = null;
        consumed = 0;

        if (buffer.Length < FrameHeaderSize)
        {
            return false;
        }

        int payloadLen = (buffer[0] << 16) | (buffer[1] << 8) | buffer[2];
        var type = (Http2FrameType)buffer[3];
        byte flags = buffer[4];
        uint streamId = BinaryPrimitives.ReadUInt32BigEndian(buffer.Slice(5, 4)) & 0x7FFF_FFFF;

        int total = FrameHeaderSize + payloadLen;
        if (buffer.Length < total)
        {
            return false;
        }

        var body = buffer.Slice(FrameHeaderSize, payloadLen);
        switch (type)
        {
            case Http2FrameType.Data:
                frame = new Http2Frame.DataFrame(streamId, body.ToArray(), (flags & 0x01) != 0);
                break;

            case Http2FrameType.Headers:
                frame = new Http2Frame.HeadersFrame(streamId);
                break;

            case Http2FrameType.RstStream:
                uint rstErr = body.Length >= 4 ? BinaryPrimitives.ReadUInt32BigEndian(body[..4]) : 0;
                frame = new Http2Frame.RstStreamFrame(streamId, rstErr);
                break;

            case Http2FrameType.Settings:
                var settings = new List<Http2Setting>();
                for (int i = 0; i + 6 <= body.Length; i += 6)
                {
                    var id = (Http2SettingId)BinaryPrimitives.ReadUInt16BigEndian(body.Slice(i, 2));
                    uint val = BinaryPrimitives.ReadUInt32BigEndian(body.Slice(i + 2, 4));
                    settings.Add(new Http2Setting(id, val));
                }
                frame = new Http2Frame.SettingsFrame(streamId, flags, settings);
                break;

            case Http2FrameType.Ping:
                if (body.Length != 8)
                {
                    throw new FormatException("Malformed HTTP/2 PING body length.");
                }
                frame = new Http2Frame.PingFrame(streamId, flags, body.ToArray());
                break;

            case Http2FrameType.GoAway:
                uint lastId = body.Length >= 4 ? BinaryPrimitives.ReadUInt32BigEndian(body[..4]) : 0;
                uint errCode = body.Length >= 8 ? BinaryPrimitives.ReadUInt32BigEndian(body.Slice(4, 4)) : 0;
                string debug = body.Length > 8 ? Encoding.UTF8.GetString(body[8..]) : string.Empty;
                frame = new Http2Frame.GoAwayFrame(streamId, lastId, errCode, debug);
                break;

            case Http2FrameType.WindowUpdate:
                if (body.Length != 4)
                {
                    throw new FormatException("Malformed HTTP/2 WINDOW_UPDATE body length.");
                }
                uint inc = BinaryPrimitives.ReadUInt32BigEndian(body);
                frame = new Http2Frame.WindowUpdateFrame(streamId, inc);
                break;

            default:
                // Ignore non-critical unknown HTTP/2 frames (e.g. PRIORITY) without fabricating Headers.
                frame = new Http2Frame.IgnoredFrame(streamId, type);
                break;
        }

        consumed = total;
        return true;
    }

    public static byte[] SerializeSettings(IReadOnlyList<Http2Setting> settings, byte flags = 0, uint streamId = 0)
    {
        int bodyLen = settings.Count * 6;
        byte[] buf = new byte[FrameHeaderSize + bodyLen];
        WriteHeader(buf, bodyLen, Http2FrameType.Settings, flags, streamId);
        int off = FrameHeaderSize;
        foreach (var s in settings)
        {
            BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(off, 2), (ushort)s.Id);
            BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(off + 2, 4), s.Value);
            off += 6;
        }
        return buf;
    }

    public static byte[] SerializePing(ReadOnlySpan<byte> opaqueData, byte flags = 0)
    {
        byte[] buf = new byte[FrameHeaderSize + 8];
        WriteHeader(buf, 8, Http2FrameType.Ping, flags, 0);
        opaqueData[..Math.Min(8, opaqueData.Length)].CopyTo(buf.AsSpan(FrameHeaderSize));
        return buf;
    }

    public static byte[] SerializeWindowUpdate(uint streamId, uint incrementSize)
    {
        byte[] buf = new byte[FrameHeaderSize + 4];
        WriteHeader(buf, 4, Http2FrameType.WindowUpdate, 0, streamId);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(FrameHeaderSize, 4), incrementSize);
        return buf;
    }

    public static byte[] SerializeHeaders(uint streamId, byte flags = 0x04)
    {
        byte[] buf = new byte[FrameHeaderSize];
        WriteHeader(buf, 0, Http2FrameType.Headers, flags, streamId);
        return buf;
    }

    public static byte[] SerializeData(uint streamId, ReadOnlySpan<byte> payload, bool endStream)
    {
        byte[] buf = new byte[FrameHeaderSize + payload.Length];
        WriteHeader(buf, payload.Length, Http2FrameType.Data, endStream ? (byte)0x01 : (byte)0x00, streamId);
        payload.CopyTo(buf.AsSpan(FrameHeaderSize));
        return buf;
    }

    private static void WriteHeader(Span<byte> buf, int len, Http2FrameType type, byte flags, uint streamId)
    {
        buf[0] = (byte)((len >> 16) & 0xFF);
        buf[1] = (byte)((len >> 8) & 0xFF);
        buf[2] = (byte)(len & 0xFF);
        buf[3] = (byte)type;
        buf[4] = flags;
        BinaryPrimitives.WriteUInt32BigEndian(buf.Slice(5, 4), streamId);
    }
}

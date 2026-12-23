using System.Buffers.Binary;

namespace IphoneFluent.AppleProtocol.RemoteXpc;

[Flags]
public enum XpcFlags : uint
{
    None = 0,
    AlwaysSet = 0x00000001,
    DataFlag = 0x00000100,
    InitPostData = 0x00000201,
    WantingReply = 0x00010000,
    Reply = 0x00020000,
    FileTxStreamRequest = 0x00100000,
    FileTxStreamResponse = 0x00200000,
    InitHandshake = 0x00400000
}

public sealed record XpcMessage(XpcFlags Flags, ulong MessageId, XpcObject? Body)
{
    public const uint Magic = 0x29B00B92;
    public const int HeaderSize = 24;
    public const int MaxBodyBytes = 64 * 1024 * 1024;

    public byte[] Encode()
    {
        byte[]? bodyBytes = Body?.Encode();
        int bodyLen = bodyBytes?.Length ?? 0;
        byte[] outBuf = new byte[HeaderSize + bodyLen];

        BinaryPrimitives.WriteUInt32LittleEndian(outBuf.AsSpan(0, 4), Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(outBuf.AsSpan(4, 4), (uint)Flags);
        BinaryPrimitives.WriteUInt64LittleEndian(outBuf.AsSpan(8, 8), (ulong)bodyLen);
        BinaryPrimitives.WriteUInt64LittleEndian(outBuf.AsSpan(16, 8), MessageId);

        if (bodyBytes is not null)
        {
            Buffer.BlockCopy(bodyBytes, 0, outBuf, HeaderSize, bodyLen);
        }
        return outBuf;
    }

    public static bool TryDecode(ReadOnlySpan<byte> buf, out XpcMessage? message, out int consumedBytes)
    {
        message = null;
        consumedBytes = 0;

        if (buf.Length < HeaderSize)
        {
            return false;
        }

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(buf[..4]);
        if (magic != Magic)
        {
            throw new FormatException($"Invalid XPCMessage magic 0x{magic:X8}.");
        }

        var flags = (XpcFlags)BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(4, 4));
        ulong bodyLen = BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice(8, 8));
        ulong msgId = BinaryPrimitives.ReadUInt64LittleEndian(buf.Slice(16, 8));

        if (bodyLen > (ulong)MaxBodyBytes)
        {
            throw new FormatException($"XPCMessage body length {bodyLen} exceeds limit.");
        }

        int total = HeaderSize + (int)bodyLen;
        if (buf.Length < total)
        {
            return false;
        }

        XpcObject? obj = bodyLen > 0 ? XpcObject.Decode(buf.Slice(HeaderSize, (int)bodyLen)) : null;
        message = new XpcMessage(flags, msgId, obj);
        consumedBytes = total;
        return true;
    }
}

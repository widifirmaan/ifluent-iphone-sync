using System.Buffers.Binary;
using System.Text;
using IphoneFluent.AppleProtocol.Plist;

namespace IphoneFluent.AppleProtocol.RemoteXpc;

public enum XpcKind : uint
{
    Null = 0x00001000,
    Bool = 0x00002000,
    Int64 = 0x00003000,
    UInt64 = 0x00004000,
    Double = 0x00005000,
    Date = 0x00007000,
    Data = 0x00008000,
    String = 0x00009000,
    Uuid = 0x0000A000,
    Array = 0x0000E000,
    Dictionary = 0x0000F000,
    FileTransfer = 0x0001A000
}

/// <summary>
/// Apple RemoteXPC binary object serialization (magic 0x42133742, version 5).
/// </summary>
public sealed class XpcObject
{
    public const uint Magic = 0x42133742;
    public const uint Version = 5;

    public XpcKind Kind { get; }
    public bool BoolValue { get; }
    public long Int64Value { get; }
    public ulong UInt64Value { get; }
    public double DoubleValue { get; }
    public DateTimeOffset DateValue { get; }
    public string? StringValue { get; }
    public byte[]? DataValue { get; }
    public Guid UuidValue { get; }
    public List<XpcObject>? ArrayValue { get; }
    public Dictionary<string, XpcObject>? DictValue { get; }
    public ulong TransferMsgId { get; }
    public XpcObject? TransferPayload { get; }

    private XpcObject(
        XpcKind kind,
        bool boolVal = false,
        long int64 = 0,
        ulong uint64 = 0,
        double dbl = 0,
        DateTimeOffset dateVal = default,
        string? str = null,
        byte[]? data = null,
        Guid uuid = default,
        List<XpcObject>? array = null,
        Dictionary<string, XpcObject>? dict = null,
        ulong transferId = 0,
        XpcObject? transferPayload = null)
    {
        Kind = kind;
        BoolValue = boolVal;
        Int64Value = int64;
        UInt64Value = uint64;
        DoubleValue = dbl;
        DateValue = dateVal;
        StringValue = str;
        DataValue = data;
        UuidValue = uuid;
        ArrayValue = array;
        DictValue = dict;
        TransferMsgId = transferId;
        TransferPayload = transferPayload;
    }

    public static XpcObject Null() => new(XpcKind.Null);
    public static XpcObject Bool(bool v) => new(XpcKind.Bool, boolVal: v);
    public static XpcObject Int64(long v) => new(XpcKind.Int64, int64: v);
    public static XpcObject UInt64(ulong v) => new(XpcKind.UInt64, uint64: v);
    public static XpcObject Double(double v) => new(XpcKind.Double, dbl: v);
    public static XpcObject Date(DateTimeOffset v) => new(XpcKind.Date, dateVal: v);
    public static XpcObject String(string v) => new(XpcKind.String, str: v);
    public static XpcObject Data(byte[] v) => new(XpcKind.Data, data: v);
    public static XpcObject Uuid(Guid v) => new(XpcKind.Uuid, uuid: v);
    public static XpcObject Array(List<XpcObject>? items = null) => new(XpcKind.Array, array: items ?? []);
    public static XpcObject Dict(Dictionary<string, XpcObject>? dict = null) =>
        new(XpcKind.Dictionary, dict: dict ?? new Dictionary<string, XpcObject>(StringComparer.Ordinal));
    public static XpcObject FileTransfer(ulong msgId, XpcObject inner) =>
        new(XpcKind.FileTransfer, transferId: msgId, transferPayload: inner);

    public static XpcObject FromPlist(PlistValue value) => value.Kind switch
    {
        PlistKind.Dictionary => Dict(value.DictValue!.ToDictionary(
            kv => kv.Key,
            kv => FromPlist(kv.Value),
            StringComparer.Ordinal)),
        PlistKind.Array => Array(value.ArrayValue!.Select(FromPlist).ToList()),
        PlistKind.String => String(value.StringValue!),
        PlistKind.Integer => Int64(value.IntValue),
        PlistKind.UInteger => UInt64(value.UIntValue),
        PlistKind.Real => Double(value.RealValue),
        PlistKind.Boolean => Bool(value.BoolValue),
        PlistKind.Data => Data(value.DataValue!),
        PlistKind.Date => Date(value.DateValue),
        _ => Null()
    };

    public PlistValue ToPlist() => Kind switch
    {
        XpcKind.Null => PlistValue.String(string.Empty),
        XpcKind.Bool => PlistValue.Boolean(BoolValue),
        XpcKind.Int64 => PlistValue.Integer(Int64Value),
        XpcKind.UInt64 => UInt64Value <= long.MaxValue
            ? PlistValue.Integer((long)UInt64Value)
            : PlistValue.UInteger(UInt64Value),
        XpcKind.Double => PlistValue.Real(DoubleValue),
        XpcKind.Date => PlistValue.Date(DateValue),
        XpcKind.String => PlistValue.String(StringValue!),
        XpcKind.Data => PlistValue.Data(DataValue!),
        XpcKind.Uuid => PlistValue.String(UuidValue.ToString("D")),
        XpcKind.Array => PlistValue.Array(ArrayValue!.Select(item => item.ToPlist()).ToList()),
        XpcKind.Dictionary => PlistValue.Dict(DictValue!.ToDictionary(
            kv => kv.Key,
            kv => kv.Value.ToPlist(),
            StringComparer.Ordinal)),
        XpcKind.FileTransfer => PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["msg_id"] = PlistValue.UInteger(TransferMsgId),
            ["data"] = TransferPayload?.ToPlist() ?? PlistValue.Dict()
        }),
        _ => PlistValue.String(string.Empty)
    };

    public byte[] Encode()
    {
        using var ms = new MemoryStream();
        Span<byte> hdr = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[..4], Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[4..8], Version);
        ms.Write(hdr);
        EncodeObject(ms);
        return ms.ToArray();
    }

    private void EncodeObject(MemoryStream ms)
    {
        Span<byte> buf4 = stackalloc byte[4];
        Span<byte> buf8 = stackalloc byte[8];

        BinaryPrimitives.WriteUInt32LittleEndian(buf4, (uint)Kind);
        ms.Write(buf4);

        switch (Kind)
        {
            case XpcKind.Null:
                break;

            case XpcKind.Bool:
                ms.WriteByte(BoolValue ? (byte)1 : (byte)0);
                ms.Write([0, 0, 0]);
                break;

            case XpcKind.Int64:
                BinaryPrimitives.WriteInt64LittleEndian(buf8, Int64Value);
                ms.Write(buf8);
                break;

            case XpcKind.UInt64:
                BinaryPrimitives.WriteUInt64LittleEndian(buf8, UInt64Value);
                ms.Write(buf8);
                break;

            case XpcKind.Double:
                BinaryPrimitives.WriteDoubleLittleEndian(buf8, DoubleValue);
                ms.Write(buf8);
                break;

            case XpcKind.Date:
                long ticksSinceUnix = (DateValue.ToUniversalTime() - DateTimeOffset.UnixEpoch).Ticks;
                ulong nanos = ticksSinceUnix <= 0 ? 0UL : (ulong)ticksSinceUnix * 100UL;
                BinaryPrimitives.WriteUInt64LittleEndian(buf8, nanos);
                ms.Write(buf8);
                break;

            case XpcKind.String:
                byte[] utf8 = Encoding.UTF8.GetBytes(StringValue!);
                int strLen = utf8.Length + 1;
                BinaryPrimitives.WriteUInt32LittleEndian(buf4, (uint)strLen);
                ms.Write(buf4);
                ms.Write(utf8);
                ms.WriteByte(0);
                WritePadding(ms, strLen);
                break;

            case XpcKind.Data:
                byte[] data = DataValue!;
                BinaryPrimitives.WriteUInt32LittleEndian(buf4, (uint)data.Length);
                ms.Write(buf4);
                ms.Write(data);
                WritePadding(ms, data.Length);
                break;

            case XpcKind.Uuid:
                ms.Write(UuidValue.ToByteArray(bigEndian: true));
                break;

            case XpcKind.Array:
                using (var content = new MemoryStream())
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(buf4, (uint)ArrayValue!.Count);
                    content.Write(buf4);
                    foreach (var item in ArrayValue)
                    {
                        item.EncodeObject(content);
                    }
                    byte[] contentBytes = content.ToArray();
                    BinaryPrimitives.WriteUInt32LittleEndian(buf4, (uint)contentBytes.Length);
                    ms.Write(buf4);
                    ms.Write(contentBytes);
                }
                break;

            case XpcKind.Dictionary:
                using (var content = new MemoryStream())
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(buf4, (uint)DictValue!.Count);
                    content.Write(buf4);
                    foreach (var (k, v) in DictValue)
                    {
                        byte[] keyUtf8 = Encoding.UTF8.GetBytes(k);
                        int keyLenWithNul = keyUtf8.Length + 1;
                        content.Write(keyUtf8);
                        content.WriteByte(0);
                        WritePadding(content, keyLenWithNul);
                        v.EncodeObject(content);
                    }
                    byte[] contentBytes = content.ToArray();
                    BinaryPrimitives.WriteUInt32LittleEndian(buf4, (uint)contentBytes.Length);
                    ms.Write(buf4);
                    ms.Write(contentBytes);
                }
                break;

            case XpcKind.FileTransfer:
                BinaryPrimitives.WriteUInt64LittleEndian(buf8, TransferMsgId);
                ms.Write(buf8);
                (TransferPayload ?? Dict()).EncodeObject(ms);
                break;

            default:
                throw new InvalidOperationException($"Unsupported XPC kind: {Kind}");
        }
    }

    public static XpcObject Decode(ReadOnlySpan<byte> buf)
    {
        if (buf.Length < 8)
        {
            throw new FormatException("XPCObject payload too short.");
        }
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(buf[..4]);
        if (magic != Magic)
        {
            throw new FormatException($"Invalid XPCObject magic 0x{magic:X8}.");
        }
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(buf[4..8]);
        if (version != Version)
        {
            throw new FormatException($"Unexpected XPCObject version {version}.");
        }
        int offset = 8;
        return DecodeObject(buf, ref offset, 0);
    }

    private const int MaxNestingDepth = 64;

    private static XpcObject DecodeObject(ReadOnlySpan<byte> buf, ref int offset, int depth)
    {
        if (depth > MaxNestingDepth)
        {
            throw new FormatException("XPCObject nesting is too deep.");
        }
        var kind = (XpcKind)ReadU32(buf, ref offset);
        switch (kind)
        {
            case XpcKind.Null:
                return Null();

            case XpcKind.Bool:
                var b = ReadSlice(buf, ref offset, 4);
                return Bool(b[0] != 0);

            case XpcKind.Int64:
                long i64 = BinaryPrimitives.ReadInt64LittleEndian(ReadSlice(buf, ref offset, 8));
                return Int64(i64);

            case XpcKind.UInt64:
                ulong u64 = BinaryPrimitives.ReadUInt64LittleEndian(ReadSlice(buf, ref offset, 8));
                return UInt64(u64);

            case XpcKind.Double:
                double dbl = BinaryPrimitives.ReadDoubleLittleEndian(ReadSlice(buf, ref offset, 8));
                return Double(dbl);

            case XpcKind.Date:
                ulong nanos = BinaryPrimitives.ReadUInt64LittleEndian(ReadSlice(buf, ref offset, 8));
                // XPC dates are ns since 1970; clamp hostile/out-of-range values instead of faulting the stream.
                long ticks = (long)Math.Min(nanos / 100UL, (ulong)(DateTimeOffset.MaxValue.Ticks - DateTimeOffset.UnixEpoch.Ticks - 1));
                return Date(DateTimeOffset.UnixEpoch.AddTicks(ticks));

            case XpcKind.String:
                int strLen = checked((int)ReadU32(buf, ref offset));
                if (strLen < 1) throw new FormatException("Invalid XPC string length 0.");
                var strSlice = ReadSlice(buf, ref offset, strLen);
                string s = Encoding.UTF8.GetString(strSlice[..^1]);
                offset += Padding(strLen);
                return String(s);

            case XpcKind.Data:
                int dataLen = checked((int)ReadU32(buf, ref offset));
                byte[] data = ReadSlice(buf, ref offset, dataLen).ToArray();
                offset += Padding(dataLen);
                return Data(data);

            case XpcKind.Uuid:
                var uuidBytes = ReadSlice(buf, ref offset, 16);
                return Uuid(new Guid(uuidBytes, bigEndian: true));

            case XpcKind.Array:
                _ = ReadU32(buf, ref offset); // byte length
                int arrCount = checked((int)ReadU32(buf, ref offset));
                if (arrCount < 0 || arrCount > buf.Length)
                {
                    throw new FormatException("Invalid XPCObject array count.");
                }
                var arr = new List<XpcObject>(Math.Min(arrCount, 1024));
                for (int i = 0; i < arrCount; i++)
                {
                    arr.Add(DecodeObject(buf, ref offset, depth + 1));
                }
                return Array(arr);

            case XpcKind.Dictionary:
                _ = ReadU32(buf, ref offset); // byte length
                int dictCount = checked((int)ReadU32(buf, ref offset));
                if (dictCount < 0 || dictCount > buf.Length)
                {
                    throw new FormatException("Invalid XPCObject dictionary count.");
                }
                var dict = new Dictionary<string, XpcObject>(Math.Min(dictCount, 1024), StringComparer.Ordinal);
                for (int i = 0; i < dictCount; i++)
                {
                    if (offset < 0 || offset >= buf.Length)
                    {
                        throw new FormatException("Unexpected EOF in XPCObject.");
                    }
                    // Cap key scan so a hostile peer cannot force O(n^2) scanning on a huge body.
                    int maxKeyScan = Math.Min(buf.Length - offset, 4096);
                    int nulIdx = buf.Slice(offset, maxKeyScan).IndexOf((byte)0);
                    if (nulIdx < 0)
                    {
                        throw new FormatException("Unterminated C-string dictionary key in XPCObject.");
                    }
                    string key = Encoding.UTF8.GetString(buf.Slice(offset, nulIdx));
                    int consumedWithNul = nulIdx + 1;
                    offset += consumedWithNul + Padding(consumedWithNul);
                    dict[key] = DecodeObject(buf, ref offset, depth + 1);
                }
                return Dict(dict);

            case XpcKind.FileTransfer:
                ulong msgId = BinaryPrimitives.ReadUInt64LittleEndian(ReadSlice(buf, ref offset, 8));
                XpcObject inner = DecodeObject(buf, ref offset, depth + 1);
                return FileTransfer(msgId, inner);

            default:
                throw new FormatException($"Unknown XPCObject type 0x{(uint)kind:X8}.");
        }
    }

    private static uint ReadU32(ReadOnlySpan<byte> buf, ref int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(ReadSlice(buf, ref offset, 4));

    private static ReadOnlySpan<byte> ReadSlice(ReadOnlySpan<byte> buf, ref int offset, int len)
    {
        if (len < 0 || offset < 0 || offset > buf.Length || len > buf.Length - offset)
        {
            throw new FormatException("Unexpected EOF in XPCObject.");
        }
        var slice = buf.Slice(offset, len);
        offset += len;
        return slice;
    }

    private static int Padding(int len) => (4 - (len & 3)) & 3;

    private static void WritePadding(MemoryStream ms, int len)
    {
        int pad = Padding(len);
        for (int i = 0; i < pad; i++)
        {
            ms.WriteByte(0);
        }
    }
}

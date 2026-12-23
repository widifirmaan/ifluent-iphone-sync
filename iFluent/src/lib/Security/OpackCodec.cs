using System.Buffers.Binary;
using System.Text;
using IphoneFluent.AppleProtocol.Plist;

namespace IphoneFluent.AppleProtocol.Security;

// Apple OPACK binary codec used in RemotePairing peer device info records.
public static class OpackCodec
{
    public static byte[] Encode(PlistValue node)
    {
        using var ms = new MemoryStream();
        EncodeInner(node, ms);
        return ms.ToArray();
    }

    public static PlistValue Decode(ReadOnlySpan<byte> bytes)
    {
        int offset = 0;
        var interned = new List<PlistValue>();
        PlistValue value = DecodeInner(bytes, ref offset, interned);
        if (offset != bytes.Length)
        {
            throw new FormatException($"Unexpected trailing bytes after OPACK payload: {bytes.Length - offset}");
        }
        return value;
    }

    private static void EncodeInner(PlistValue node, MemoryStream ms)
    {
        switch (node.Kind)
        {
            case PlistKind.Dictionary:
                var dict = node.DictValue!;
                ms.WriteByte(dict.Count < 15 ? (byte)((dict.Count - 32) & 0xFF) : (byte)0xEF);
                foreach (var (k, v) in dict)
                {
                    EncodeInner(PlistValue.String(k), ms);
                    EncodeInner(v, ms);
                }
                if (dict.Count > 14)
                {
                    // opack2 _build: a terminated dictionary ends with TerminatorObject as key AND as value.
                    ms.WriteByte(0x03);
                    ms.WriteByte(0x03);
                }
                break;

            case PlistKind.Array:
                var arr = node.ArrayValue!;
                ms.WriteByte(arr.Count < 15 ? (byte)((arr.Count - 48) & 0xFF) : (byte)0xDF);
                foreach (var item in arr)
                {
                    EncodeInner(item, ms);
                }
                if (arr.Count > 14)
                {
                    ms.WriteByte(0x03);
                }
                break;

            case PlistKind.Boolean:
                ms.WriteByte(node.BoolValue ? (byte)0x01 : (byte)0x02);
                break;

            case PlistKind.Integer:
            case PlistKind.UInteger:
                ulong u = node.AsUInt64() ?? 0;
                if (u <= 0xFF)
                {
                    if (u > 0x27)
                    {
                        ms.WriteByte(0x30);
                        ms.WriteByte((byte)u);
                    }
                    else
                    {
                        ms.WriteByte((byte)(u + 8));
                    }
                }
                else if (u <= uint.MaxValue)
                {
                    ms.WriteByte(0x32);
                    Span<byte> b4 = stackalloc byte[4];
                    BinaryPrimitives.WriteUInt32LittleEndian(b4, (uint)u);
                    ms.Write(b4);
                }
                else
                {
                    ms.WriteByte(0x33);
                    Span<byte> b8 = stackalloc byte[8];
                    BinaryPrimitives.WriteUInt64LittleEndian(b8, u);
                    ms.Write(b8);
                }
                break;

            case PlistKind.Real:
                double d = node.RealValue;
                float f = (float)d;
                if (f == d)
                {
                    ms.WriteByte(0x35);
                    Span<byte> bf = stackalloc byte[4];
                    BinaryPrimitives.WriteSingleLittleEndian(bf, f);
                    ms.Write(bf);
                }
                else
                {
                    ms.WriteByte(0x36);
                    Span<byte> bd = stackalloc byte[8];
                    BinaryPrimitives.WriteDoubleLittleEndian(bd, d);
                    ms.Write(bd);
                }
                break;

            case PlistKind.String:
                byte[] utf8 = Encoding.UTF8.GetBytes(node.StringValue!);
                WriteSizedPrefix(ms, utf8.Length, 0x40, 0x61);
                ms.Write(utf8);
                break;

            case PlistKind.Data:
                byte[] data = node.DataValue!;
                WriteSizedPrefix(ms, data.Length, 0x70, 0x91);
                ms.Write(data);
                break;

            default:
                throw new NotSupportedException($"OPACK encoding is not supported for plist kind {node.Kind}.");
        }
    }

    private static void WriteSizedPrefix(MemoryStream ms, int len, byte inlineBase, byte u8Tag)
    {
        if (len <= 0x20)
        {
            ms.WriteByte((byte)(inlineBase + len));
        }
        else if (len <= 0xFF)
        {
            ms.WriteByte(u8Tag);
            ms.WriteByte((byte)len);
        }
        else if (len <= 0xFFFF)
        {
            ms.WriteByte((byte)(u8Tag + 1));
            Span<byte> b2 = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(b2, (ushort)len);
            ms.Write(b2);
        }
        else
        {
            ms.WriteByte((byte)(u8Tag + 2));
            Span<byte> b4 = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(b4, (uint)len);
            ms.Write(b4);
        }
    }

    private static PlistValue DecodeInner(ReadOnlySpan<byte> bytes, ref int offset, List<PlistValue> interned)
    {
        byte tag = ReadByte(bytes, ref offset);
        if (tag == 0x01) return PlistValue.Boolean(true);
        if (tag == 0x02) return PlistValue.Boolean(false);
        if (tag is >= 0x08 and <= 0x2F) return PlistValue.UInteger((ulong)(tag - 8));
        if (tag == 0x30) return Remember(interned, PlistValue.UInteger(ReadByte(bytes, ref offset)));
        // Ported from doronz88/opack2 (commit 0449bf4): 0x31 is a signed 16-bit little-endian int.
        if (tag == 0x31) return Remember(interned, PlistValue.Integer(BinaryPrimitives.ReadInt16LittleEndian(ReadSlice(bytes, ref offset, 2))));
        if (tag == 0x32) return Remember(interned, PlistValue.UInteger(BinaryPrimitives.ReadUInt32LittleEndian(ReadSlice(bytes, ref offset, 4))));
        if (tag == 0x33) return Remember(interned, PlistValue.UInteger(BinaryPrimitives.ReadUInt64LittleEndian(ReadSlice(bytes, ref offset, 8))));
        if (tag == 0x35) return Remember(interned, PlistValue.Real(BinaryPrimitives.ReadSingleLittleEndian(ReadSlice(bytes, ref offset, 4))));
        if (tag == 0x36) return Remember(interned, PlistValue.Real(BinaryPrimitives.ReadDoubleLittleEndian(ReadSlice(bytes, ref offset, 8))));

        if (tag is >= 0x40 and <= 0x64)
        {
            int len = ReadSizedLength(tag, 0x40, 0x61, bytes, ref offset);
            return Remember(interned, PlistValue.String(Encoding.UTF8.GetString(ReadSlice(bytes, ref offset, len))));
        }
        if (tag is >= 0x70 and <= 0x94)
        {
            int len = ReadSizedLength(tag, 0x70, 0x91, bytes, ref offset);
            return Remember(interned, PlistValue.Data(ReadSlice(bytes, ref offset, len).ToArray()));
        }
        if (tag is >= 0xA0 and <= 0xC0)
        {
            return Lookup(interned, tag - 0xA0);
        }
        if (tag is >= 0xC1 and <= 0xC4)
        {
            ulong idx = tag switch
            {
                0xC1 => ReadByte(bytes, ref offset),
                0xC2 => BinaryPrimitives.ReadUInt16LittleEndian(ReadSlice(bytes, ref offset, 2)),
                0xC3 => BinaryPrimitives.ReadUInt32LittleEndian(ReadSlice(bytes, ref offset, 4)),
                _ => BinaryPrimitives.ReadUInt64LittleEndian(ReadSlice(bytes, ref offset, 8))
            };
            return Lookup(interned, checked((int)idx));
        }
        if (tag is >= 0xD0 and <= 0xDE)
        {
            return DecodeArray(bytes, ref offset, interned, tag - 0xD0);
        }
        if (tag == 0xDF)
        {
            return DecodeArray(bytes, ref offset, interned, null);
        }
        if (tag is >= 0xE0 and <= 0xEE)
        {
            return DecodeDict(bytes, ref offset, interned, tag - 0xE0);
        }
        if (tag == 0xEF)
        {
            return DecodeDict(bytes, ref offset, interned, null);
        }
        throw new FormatException($"Unsupported OPACK tag 0x{tag:X2}");
    }

    private static PlistValue Remember(List<PlistValue> interned, PlistValue val)
    {
        // opack2 _is_referenceable: ints outside -1..0x27, floats, timestamps, non-empty strings,
        // data of at least two bytes. Booleans and containers never enter the table.
        bool referenceable = val.Kind switch
        {
            PlistKind.Integer => val.IntValue is < -1 or > 0x27,
            PlistKind.UInteger => val.UIntValue > 0x27,
            PlistKind.Real => true,
            PlistKind.Date => true,
            PlistKind.String => val.StringValue is { Length: > 0 },
            PlistKind.Data => val.DataValue is { Length: > 1 },
            _ => false
        };
        if (referenceable)
        {
            interned.Add(val);
        }
        return val;
    }

    private static PlistValue Lookup(List<PlistValue> interned, int index)
    {
        if ((uint)index >= (uint)interned.Count)
        {
            throw new FormatException($"OPACK back-reference {index} out of range ({interned.Count} objects).");
        }
        return interned[index];
    }

    private static int ReadSizedLength(byte tag, byte inlineBase, byte u8Tag, ReadOnlySpan<byte> bytes, ref int offset)
    {
        if (tag < u8Tag)
        {
            return tag - inlineBase;
        }
        return (tag - u8Tag) switch
        {
            0 => ReadByte(bytes, ref offset),
            1 => BinaryPrimitives.ReadUInt16LittleEndian(ReadSlice(bytes, ref offset, 2)),
            2 => checked((int)BinaryPrimitives.ReadUInt32LittleEndian(ReadSlice(bytes, ref offset, 4))),
            3 => checked((int)BinaryPrimitives.ReadUInt64LittleEndian(ReadSlice(bytes, ref offset, 8))),
            _ => throw new FormatException($"Invalid OPACK length tag 0x{tag:X2}")
        };
    }

    private static PlistValue DecodeArray(ReadOnlySpan<byte> bytes, ref int offset, List<PlistValue> interned, int? count)
    {
        var items = new List<PlistValue>();
        if (count.HasValue)
        {
            for (int i = 0; i < count.Value; i++)
            {
                items.Add(DecodeInner(bytes, ref offset, interned));
            }
        }
        else
        {
            while (offset < bytes.Length && bytes[offset] != 0x03)
            {
                items.Add(DecodeInner(bytes, ref offset, interned));
            }
            if (offset >= bytes.Length)
            {
                throw new FormatException("Unterminated OPACK array.");
            }
            offset++;
        }
        return PlistValue.Array(items);
    }

    private static PlistValue DecodeDict(ReadOnlySpan<byte> bytes, ref int offset, List<PlistValue> interned, int? count)
    {
        var dict = new Dictionary<string, PlistValue>(StringComparer.Ordinal);
        if (count.HasValue)
        {
            for (int i = 0; i < count.Value; i++)
            {
                string key = DecodeInner(bytes, ref offset, interned).AsString()
                    ?? throw new FormatException("OPACK dict key is not a string.");
                dict[key] = DecodeInner(bytes, ref offset, interned);
            }
        }
        else
        {
            while (offset < bytes.Length)
            {
                byte keyTag = bytes[offset];
                string key = DecodeInner(bytes, ref offset, interned).AsString()
                    ?? throw new FormatException("OPACK dict key is not a string.");
                // opack2: the terminator key is followed by a value object, which is discarded.
                var value = DecodeInner(bytes, ref offset, interned);
                if (keyTag == 0x03)
                {
                    break;
                }
                dict[key] = value;
            }
        }
        return PlistValue.Dict(dict);
    }

    private static byte ReadByte(ReadOnlySpan<byte> bytes, ref int offset)
    {
        if (offset >= bytes.Length)
        {
            throw new FormatException("Unexpected EOF in OPACK payload.");
        }
        return bytes[offset++];
    }

    private static ReadOnlySpan<byte> ReadSlice(ReadOnlySpan<byte> bytes, ref int offset, int len)
    {
        if (offset + len > bytes.Length)
        {
            throw new FormatException("Unexpected EOF in OPACK payload.");
        }
        var slice = bytes.Slice(offset, len);
        offset += len;
        return slice;
    }
}

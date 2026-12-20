using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace IphoneFluent.AppleProtocol.Plist;

/// <summary>
/// Apple XML and Binary (bplist00) Property List serializer/deserializer.
/// </summary>
public static class PlistCodec
{
    private static readonly DateTimeOffset AppleEpoch = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly byte[] BinaryMagic = "bplist00"u8.ToArray();
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    public static PlistValue Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(Utf8Bom))
        {
            bytes = bytes[Utf8Bom.Length..];
        }
        if (bytes.Length >= 8 && bytes[..8].SequenceEqual(BinaryMagic))
        {
            return ParseBinary(bytes);
        }
        string text = Encoding.UTF8.GetString(bytes);
        return ParseXml(text);
    }

    private const int MaxNestingDepth = 64;

    public static PlistValue ParseXml(string xml)
    {
        if (xml.Length > 0 && xml[0] == '\uFEFF')
        {
            xml = xml[1..];
        }
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null
        };
        using var sr = new StringReader(xml);
        using var reader = XmlReader.Create(sr, settings);
        var doc = XDocument.Load(reader);
        XElement? root = doc.Root?.Elements().FirstOrDefault()
            ?? throw new FormatException("Empty XML plist.");
        return ReadXmlNode(root, 0);
    }

    public static byte[] ToXmlBytes(PlistValue value)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append("<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n");
        sb.Append("<plist version=\"1.0\">\n");
        WriteXmlNode(sb, value, 0);
        sb.Append("</plist>\n");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    public static byte[] ToBinaryBytes(PlistValue root)
    {
        using var ms = new MemoryStream();
        ms.Write(BinaryMagic);

        // Collect in deterministic DFS order; deduplicate identical scalars, keep collections distinct.
        var flatList = new List<PlistValue>();
        var scalarMap = new Dictionary<PlistValue, int>();
        var nodeIndex = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);

        int CollectFlat(PlistValue val)
        {
            if (val.Kind is not PlistKind.Array and not PlistKind.Dictionary)
            {
                if (scalarMap.TryGetValue(val, out int found))
                {
                    return found;
                }
                int idx = flatList.Count;
                flatList.Add(val);
                scalarMap[val] = idx;
                return idx;
            }

            int colIdx = flatList.Count;
            flatList.Add(val);
            nodeIndex[val] = colIdx;
            if (val.Kind == PlistKind.Array)
            {
                foreach (var item in val.ArrayValue!)
                {
                    CollectFlat(item);
                }
            }
            else
            {
                foreach (var (k, _) in val.DictValue!)
                {
                    CollectFlat(PlistValue.String(k));
                }
                foreach (var (_, v) in val.DictValue!)
                {
                    CollectFlat(v);
                }
            }
            return colIdx;
        }

        CollectFlat(root);
        int objRefSize = flatList.Count switch
        {
            <= 0xFF => 1,
            <= 0xFFFF => 2,
            _ => 4
        };
        var offsets = new long[flatList.Count];

        int LookupRef(PlistValue val)
        {
            if (val.Kind is PlistKind.Array or PlistKind.Dictionary)
            {
                return nodeIndex[val];
            }
            return scalarMap[val];
        }

        for (int i = 0; i < flatList.Count; i++)
        {
            offsets[i] = ms.Position;
            WriteBinaryObject(ms, flatList[i], objRefSize, LookupRef, key => scalarMap[PlistValue.String(key)]);
        }

        long offsetTableOffset = ms.Position;
        int offsetIntSize = offsetTableOffset switch
        {
            <= 0xFF => 1,
            <= 0xFFFF => 2,
            <= 0xFFFFFFFF => 4,
            _ => 8
        };

        for (int i = 0; i < offsets.Length; i++)
        {
            WriteBigEndianInt(ms, offsets[i], offsetIntSize);
        }

        Span<byte> trailer = stackalloc byte[32];
        trailer.Clear();
        trailer[6] = (byte)offsetIntSize;
        trailer[7] = (byte)objRefSize;
        BinaryPrimitives.WriteUInt64BigEndian(trailer[8..16], (ulong)flatList.Count);
        BinaryPrimitives.WriteUInt64BigEndian(trailer[16..24], 0);
        BinaryPrimitives.WriteUInt64BigEndian(trailer[24..32], (ulong)offsetTableOffset);
        ms.Write(trailer);
        return ms.ToArray();
    }

    private static PlistValue ParseBinary(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 40)
        {
            throw new FormatException("Binary plist too short.");
        }
        var trailer = bytes[^32..];
        int offsetIntSize = trailer[6];
        int objRefSize = trailer[7];
        ulong numObjects = BinaryPrimitives.ReadUInt64BigEndian(trailer[8..16]);
        ulong topObject = BinaryPrimitives.ReadUInt64BigEndian(trailer[16..24]);
        ulong offsetTableOffset = BinaryPrimitives.ReadUInt64BigEndian(trailer[24..32]);

        if (offsetIntSize is not (1 or 2 or 4 or 8) || objRefSize is not (1 or 2 or 4 or 8))
        {
            throw new FormatException("Invalid binary plist integer sizes.");
        }
        ulong dataLen = (ulong)(bytes.Length - 32);
        if (offsetTableOffset > dataLen ||
            numObjects > (dataLen - offsetTableOffset) / (ulong)offsetIntSize)
        {
            throw new FormatException("Binary plist offset table out of bounds.");
        }
        if (topObject >= numObjects)
        {
            throw new FormatException("Binary plist top object index out of bounds.");
        }

        var offsets = new ulong[numObjects];
        for (ulong i = 0; i < numObjects; i++)
        {
            int pos = (int)offsetTableOffset + (int)i * offsetIntSize;
            offsets[i] = ReadBigEndianUInt(bytes.Slice(pos, offsetIntSize));
        }

        var visited = new HashSet<ulong>();
        return ReadBinaryObject(bytes, offsets, objRefSize, topObject, visited, 0);
    }

    private static PlistValue ReadBinaryObject(
        ReadOnlySpan<byte> bytes,
        ulong[] offsets,
        int objRefSize,
        ulong objIndex,
        HashSet<ulong> visited,
        int depth)
    {
        if (depth > MaxNestingDepth)
        {
            throw new FormatException("Binary plist nesting is too deep.");
        }
        if (objIndex >= (ulong)offsets.Length)
        {
            throw new FormatException($"Binary plist object index {objIndex} out of range.");
        }
        if (!visited.Add(objIndex))
        {
            throw new FormatException("Cyclic reference in binary plist.");
        }

        try
        {
            ulong rawOff = offsets[objIndex];
            if (rawOff >= (ulong)bytes.Length)
            {
                throw new FormatException($"Binary plist object offset {rawOff} out of bounds.");
            }
            int off = (int)rawOff;
            byte marker = bytes[off];
            int high = (marker >> 4) & 0x0F;
            int low = marker & 0x0F;

            return high switch
            {
                0x0 => low switch
                {
                    0x08 => PlistValue.Boolean(false),
                    0x09 => PlistValue.Boolean(true),
                    _ => throw new FormatException($"Unsupported bplist marker 0x{marker:X2}.")
                },
                0x1 => ReadBinaryInt(bytes, off, low),
                0x2 => ReadBinaryReal(bytes, off, low),
                0x3 => ReadBinaryDate(bytes, off),
                0x4 => ReadBinaryData(bytes, off, low),
                0x5 => ReadBinaryAscii(bytes, off, low),
                0x6 => ReadBinaryUtf16(bytes, off, low),
                0x8 => ReadBinaryUid(bytes, off, low),
                0xA => ReadBinaryArray(bytes, offsets, objRefSize, off, low, visited, depth + 1),
                0xD => ReadBinaryDict(bytes, offsets, objRefSize, off, low, visited, depth + 1),
                _ => throw new FormatException($"Unsupported bplist marker 0x{marker:X2}.")
            };
        }
        finally
        {
            visited.Remove(objIndex);
        }
    }

    private static ReadOnlySpan<byte> ReadBinarySlice(ReadOnlySpan<byte> bytes, int start, long length)
    {
        if (start < 0 || length < 0 || length > bytes.Length - start)
        {
            throw new FormatException("Binary plist truncated or length out of bounds.");
        }
        return bytes.Slice(start, (int)length);
    }

    private static (int Length, int HeaderSize) ReadBinaryLength(ReadOnlySpan<byte> bytes, int off, int low)
    {
        if (low != 0x0F)
        {
            return (low, 1);
        }
        if (off + 2 > bytes.Length)
        {
            throw new FormatException("Binary plist length marker truncated.");
        }
        byte intMarker = bytes[off + 1];
        int intPow = intMarker & 0x0F;
        if (intPow > 3)
        {
            throw new FormatException($"Unsupported bplist length int power {intPow}.");
        }
        int byteCount = 1 << intPow;
        ulong val = ReadBigEndianUInt(ReadBinarySlice(bytes, off + 2, byteCount));
        if (val > int.MaxValue)
        {
            throw new FormatException("Binary plist length exceeds supported range.");
        }
        return ((int)val, 2 + byteCount);
    }

    private static PlistValue ReadBinaryInt(ReadOnlySpan<byte> bytes, int off, int low)
    {
        if (low > 4)
        {
            throw new FormatException($"Unsupported bplist integer size exponent {low}.");
        }
        int byteCount = 1 << low;
        if (byteCount == 16)
        {
            ulong hi = ReadBigEndianUInt(ReadBinarySlice(bytes, off + 1, 8));
            ulong lo = ReadBigEndianUInt(ReadBinarySlice(bytes, off + 9, 8));
            if (hi != 0)
            {
                throw new FormatException("Binary plist 128-bit integer exceeds supported range.");
            }
            return lo <= long.MaxValue
                ? PlistValue.Integer((long)lo)
                : PlistValue.UInteger(lo);
        }
        ulong raw = ReadBigEndianUInt(ReadBinarySlice(bytes, off + 1, byteCount));
        if (byteCount == 8 && (raw & (1UL << 63)) != 0)
        {
            return PlistValue.Integer(unchecked((long)raw));
        }
        return raw <= long.MaxValue ? PlistValue.Integer((long)raw) : PlistValue.UInteger(raw);
    }

    private static PlistValue ReadBinaryReal(ReadOnlySpan<byte> bytes, int off, int low)
    {
        if (low > 3)
        {
            throw new FormatException($"Unsupported bplist real size exponent {low}.");
        }
        int byteCount = 1 << low;
        if (byteCount == 4)
        {
            return PlistValue.Real(BinaryPrimitives.ReadSingleBigEndian(ReadBinarySlice(bytes, off + 1, 4)));
        }
        if (byteCount == 8)
        {
            return PlistValue.Real(BinaryPrimitives.ReadDoubleBigEndian(ReadBinarySlice(bytes, off + 1, 8)));
        }
        throw new FormatException($"Unsupported bplist real size {byteCount}.");
    }

    private static PlistValue ReadBinaryDate(ReadOnlySpan<byte> bytes, int off)
    {
        double secs = BinaryPrimitives.ReadDoubleBigEndian(ReadBinarySlice(bytes, off + 1, 8));
        if (double.IsNaN(secs) || double.IsInfinity(secs))
        {
            throw new FormatException("Invalid binary plist date value.");
        }
        long wholeSecs = (long)Math.Truncate(secs);
        return PlistValue.Date(AppleEpoch.AddSeconds(wholeSecs));
    }

    private static PlistValue ReadBinaryData(ReadOnlySpan<byte> bytes, int off, int low)
    {
        var (len, hdr) = ReadBinaryLength(bytes, off, low);
        return PlistValue.Data(ReadBinarySlice(bytes, off + hdr, len).ToArray());
    }

    private static PlistValue ReadBinaryAscii(ReadOnlySpan<byte> bytes, int off, int low)
    {
        var (len, hdr) = ReadBinaryLength(bytes, off, low);
        return PlistValue.String(Encoding.ASCII.GetString(ReadBinarySlice(bytes, off + hdr, len)));
    }

    private static PlistValue ReadBinaryUtf16(ReadOnlySpan<byte> bytes, int off, int low)
    {
        var (charCount, hdr) = ReadBinaryLength(bytes, off, low);
        return PlistValue.String(Encoding.BigEndianUnicode.GetString(ReadBinarySlice(bytes, off + hdr, (long)charCount * 2)));
    }

    private static PlistValue ReadBinaryUid(ReadOnlySpan<byte> bytes, int off, int low)
    {
        int byteCount = low + 1;
        return PlistValue.UInteger(ReadBigEndianUInt(ReadBinarySlice(bytes, off + 1, byteCount)));
    }

    private static PlistValue ReadBinaryArray(
        ReadOnlySpan<byte> bytes, ulong[] offsets, int objRefSize, int off, int low, HashSet<ulong> visited, int depth)
    {
        var (count, hdr) = ReadBinaryLength(bytes, off, low);
        int basePos = off + hdr;
        if (basePos < 0 || basePos > bytes.Length || (long)count * objRefSize > bytes.Length - basePos)
        {
            throw new FormatException("Binary plist array out of bounds.");
        }
        var items = new List<PlistValue>(Math.Min(Math.Max(0, count), 4096));
        for (int i = 0; i < count; i++)
        {
            ulong refIdx = ReadBigEndianUInt(bytes.Slice(basePos + i * objRefSize, objRefSize));
            items.Add(ReadBinaryObject(bytes, offsets, objRefSize, refIdx, visited, depth));
        }
        return PlistValue.Array(items);
    }

    private static PlistValue ReadBinaryDict(
        ReadOnlySpan<byte> bytes, ulong[] offsets, int objRefSize, int off, int low, HashSet<ulong> visited, int depth)
    {
        var (count, hdr) = ReadBinaryLength(bytes, off, low);
        int keysBase = off + hdr;
        if (keysBase < 0 || keysBase > bytes.Length || (long)count * objRefSize * 2 > bytes.Length - keysBase)
        {
            throw new FormatException("Binary plist dictionary out of bounds.");
        }
        var dict = new Dictionary<string, PlistValue>(Math.Min(Math.Max(0, count), 4096), StringComparer.Ordinal);
        int valsBase = keysBase + count * objRefSize;
        for (int i = 0; i < count; i++)
        {
            ulong keyIdx = ReadBigEndianUInt(bytes.Slice(keysBase + i * objRefSize, objRefSize));
            ulong valIdx = ReadBigEndianUInt(bytes.Slice(valsBase + i * objRefSize, objRefSize));
            string key = ReadBinaryObject(bytes, offsets, objRefSize, keyIdx, visited, depth).AsString()
                ?? throw new FormatException("Dictionary key in bplist is not a string.");
            dict[key] = ReadBinaryObject(bytes, offsets, objRefSize, valIdx, visited, depth);
        }
        return PlistValue.Dict(dict);
    }

    private static ulong ReadBigEndianUInt(ReadOnlySpan<byte> slice)
    {
        ulong v = 0;
        foreach (byte b in slice)
        {
            v = (v << 8) | b;
        }
        return v;
    }

    private static void WriteBinaryObject(
        MemoryStream ms,
        PlistValue value,
        int objRefSize,
        Func<PlistValue, int> lookupRef,
        Func<string, int> lookupKeyRef)
    {
        switch (value.Kind)
        {
            case PlistKind.Boolean:
                ms.WriteByte(value.BoolValue ? (byte)0x09 : (byte)0x08);
                break;
            case PlistKind.Integer:
                WriteBinaryInt(ms, unchecked((ulong)value.IntValue), value.IntValue < 0, force16Bytes: false);
                break;
            case PlistKind.UInteger:
                WriteBinaryInt(ms, value.UIntValue, false, force16Bytes: value.UIntValue > long.MaxValue);
                break;
            case PlistKind.Real:
                ms.WriteByte(0x23);
                Span<byte> dbl = stackalloc byte[8];
                BinaryPrimitives.WriteDoubleBigEndian(dbl, value.RealValue);
                ms.Write(dbl);
                break;
            case PlistKind.Date:
                ms.WriteByte(0x33);
                double secs = Math.Truncate((value.DateValue.ToUniversalTime() - AppleEpoch).TotalSeconds);
                Span<byte> dt = stackalloc byte[8];
                BinaryPrimitives.WriteDoubleBigEndian(dt, secs);
                ms.Write(dt);
                break;
            case PlistKind.Data:
                byte[] data = value.DataValue!;
                WriteBinaryTagAndLen(ms, 0x40, data.Length);
                ms.Write(data);
                break;
            case PlistKind.String:
                string s = value.StringValue!;
                if (s.All(c => c <= 0x7F))
                {
                    byte[] ascii = Encoding.ASCII.GetBytes(s);
                    WriteBinaryTagAndLen(ms, 0x50, ascii.Length);
                    ms.Write(ascii);
                }
                else
                {
                    byte[] utf16 = Encoding.BigEndianUnicode.GetBytes(s);
                    WriteBinaryTagAndLen(ms, 0x60, utf16.Length / 2);
                    ms.Write(utf16);
                }
                break;
            case PlistKind.Array:
                var items = value.ArrayValue!;
                WriteBinaryTagAndLen(ms, 0xA0, items.Count);
                foreach (var item in items)
                {
                    WriteBigEndianInt(ms, lookupRef(item), objRefSize);
                }
                break;
            case PlistKind.Dictionary:
                var dict = value.DictValue!;
                WriteBinaryTagAndLen(ms, 0xD0, dict.Count);
                foreach (var (k, _) in dict)
                {
                    WriteBigEndianInt(ms, lookupKeyRef(k), objRefSize);
                }
                foreach (var (_, v) in dict)
                {
                    WriteBigEndianInt(ms, lookupRef(v), objRefSize);
                }
                break;
        }
    }

    private static void WriteBinaryInt(MemoryStream ms, ulong v, bool force8Bytes, bool force16Bytes = false)
    {
        if (force16Bytes)
        {
            ms.WriteByte(0x14);
            Span<byte> buf16 = stackalloc byte[16];
            buf16.Clear();
            BinaryPrimitives.WriteUInt64BigEndian(buf16[8..], v);
            ms.Write(buf16);
        }
        else if (!force8Bytes && v <= 0xFF)
        {
            ms.WriteByte(0x10);
            ms.WriteByte((byte)v);
        }
        else if (!force8Bytes && v <= 0xFFFF)
        {
            ms.WriteByte(0x11);
            WriteBigEndianInt(ms, (long)v, 2);
        }
        else if (!force8Bytes && v <= 0xFFFFFFFF)
        {
            ms.WriteByte(0x12);
            WriteBigEndianInt(ms, (long)v, 4);
        }
        else
        {
            ms.WriteByte(0x13);
            Span<byte> buf = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(buf, v);
            ms.Write(buf);
        }
    }

    private static void WriteBinaryTagAndLen(MemoryStream ms, byte baseTag, int len)
    {
        if (len < 15)
        {
            ms.WriteByte((byte)(baseTag | len));
        }
        else
        {
            ms.WriteByte((byte)(baseTag | 0x0F));
            WriteBinaryInt(ms, (ulong)len, false);
        }
    }

    private static void WriteBigEndianInt(MemoryStream ms, long value, int byteCount)
    {
        Span<byte> buf = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(buf, value);
        ms.Write(buf[(8 - byteCount)..]);
    }

    private static PlistValue ReadXmlNode(XElement elem, int depth)
    {
        if (depth > MaxNestingDepth)
        {
            throw new FormatException("XML plist nesting is too deep.");
        }
        return elem.Name.LocalName switch
        {
            "dict" => ReadXmlDict(elem, depth + 1),
            "array" => PlistValue.Array(elem.Elements().Select(e => ReadXmlNode(e, depth + 1)).ToList()),
            "string" => PlistValue.String(elem.Value),
            "integer" => ReadXmlInteger(elem.Value),
            "real" => PlistValue.Real(double.Parse(elem.Value, CultureInfo.InvariantCulture)),
            "true" => PlistValue.Boolean(true),
            "false" => PlistValue.Boolean(false),
            "data" => PlistValue.Data(Convert.FromBase64String(StripWhitespace(elem.Value))),
            "date" => PlistValue.Date(DateTimeOffset.Parse(elem.Value, CultureInfo.InvariantCulture)),
            _ => throw new FormatException($"Unknown XML plist element <{elem.Name.LocalName}>.")
        };
    }

    private static PlistValue ReadXmlInteger(string text)
    {
        string trimmed = text.Trim();
        if (trimmed.StartsWith('-'))
        {
            return PlistValue.Integer(long.Parse(trimmed, CultureInfo.InvariantCulture));
        }
        ulong u = ulong.Parse(trimmed, CultureInfo.InvariantCulture);
        return u <= long.MaxValue ? PlistValue.Integer((long)u) : PlistValue.UInteger(u);
    }

    private static PlistValue ReadXmlDict(XElement elem, int depth)
    {
        var dict = new Dictionary<string, PlistValue>(StringComparer.Ordinal);
        string? pendingKey = null;
        foreach (var child in elem.Elements())
        {
            if (child.Name.LocalName == "key")
            {
                if (pendingKey is not null)
                {
                    throw new FormatException("XML plist contains a key without a value.");
                }
                pendingKey = child.Value;
            }
            else if (pendingKey is not null)
            {
                dict[pendingKey] = ReadXmlNode(child, depth);
                pendingKey = null;
            }
        }
        if (pendingKey is not null)
        {
            throw new FormatException("XML plist contains a trailing key without a value.");
        }
        return PlistValue.Dict(dict);
    }

    private static void WriteXmlNode(StringBuilder sb, PlistValue val, int indent)
    {
        string pad = new(' ', indent * 2);
        switch (val.Kind)
        {
            case PlistKind.Dictionary:
                if (val.DictValue!.Count == 0)
                {
                    sb.Append(pad).Append("<dict/>\n");
                    break;
                }
                sb.Append(pad).Append("<dict>\n");
                foreach (var (k, v) in val.DictValue)
                {
                    sb.Append(pad).Append("  <key>").Append(EscapeXml(k)).Append("</key>\n");
                    WriteXmlNode(sb, v, indent + 1);
                }
                sb.Append(pad).Append("</dict>\n");
                break;
            case PlistKind.Array:
                if (val.ArrayValue!.Count == 0)
                {
                    sb.Append(pad).Append("<array/>\n");
                    break;
                }
                sb.Append(pad).Append("<array>\n");
                foreach (var item in val.ArrayValue)
                {
                    WriteXmlNode(sb, item, indent + 1);
                }
                sb.Append(pad).Append("</array>\n");
                break;
            case PlistKind.String:
                sb.Append(pad).Append("<string>").Append(EscapeXml(val.StringValue!)).Append("</string>\n");
                break;
            case PlistKind.Integer:
                sb.Append(pad).Append("<integer>").Append(val.IntValue.ToString(CultureInfo.InvariantCulture)).Append("</integer>\n");
                break;
            case PlistKind.UInteger:
                sb.Append(pad).Append("<integer>").Append(val.UIntValue.ToString(CultureInfo.InvariantCulture)).Append("</integer>\n");
                break;
            case PlistKind.Real:
                sb.Append(pad).Append("<real>").Append(val.RealValue.ToString("R", CultureInfo.InvariantCulture)).Append("</real>\n");
                break;
            case PlistKind.Boolean:
                sb.Append(pad).Append(val.BoolValue ? "<true/>\n" : "<false/>\n");
                break;
            case PlistKind.Data:
                sb.Append(pad).Append("<data>").Append(Convert.ToBase64String(val.DataValue!)).Append("</data>\n");
                break;
            case PlistKind.Date:
                // iOS rejects fractional seconds in XML plist dates; truncate to whole seconds.
                sb.Append(pad).Append("<date>").Append(val.DateValue.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)).Append("</date>\n");
                break;
        }
    }

    private static string EscapeXml(string s) =>
        s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string StripWhitespace(string s) =>
        new(s.Where(c => !char.IsWhiteSpace(c)).ToArray());
}

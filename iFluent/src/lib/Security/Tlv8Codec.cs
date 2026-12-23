namespace IphoneFluent.AppleProtocol.Security;

public enum TlvTag : byte
{
    Method = 0x00,
    Identifier = 0x01,
    Salt = 0x02,
    PublicKey = 0x03,
    Proof = 0x04,
    EncryptedData = 0x05,
    State = 0x06,
    ErrorResponse = 0x07,
    RetryDelay = 0x08,
    Certificate = 0x09,
    Signature = 0x0A,
    Permissions = 0x0B,
    FragmentData = 0x0C,
    FragmentLast = 0x0D,
    SessionId = 0x0E,
    Ttl = 0x0F,
    ExtraData = 0x10,
    Info = 0x11,
    Acl = 0x12,
    Flags = 0x13,
    ValidationData = 0x14,
    Separator = 0xFF
}

public readonly record struct TlvEntry(TlvTag Tag, byte[] Data);

public static class Tlv8Codec
{
    public static byte[] Serialize(IEnumerable<TlvEntry> entries)
    {
        using var ms = new MemoryStream();
        foreach (var entry in entries)
        {
            if (entry.Data.Length == 0)
            {
                ms.WriteByte((byte)entry.Tag);
                ms.WriteByte(0);
                continue;
            }
            int offset = 0;
            while (offset < entry.Data.Length)
            {
                int chunk = Math.Min(255, entry.Data.Length - offset);
                ms.WriteByte((byte)entry.Tag);
                ms.WriteByte((byte)chunk);
                ms.Write(entry.Data, offset, chunk);
                offset += chunk;
            }
        }
        return ms.ToArray();
    }

    public static List<TlvEntry> Deserialize(ReadOnlySpan<byte> input)
    {
        // Ported from pymobiledevice3 remote/pair_setup.py PairingDataComponentTLVBuf.parse
        // (commit 64bbc80): parse as many complete items as possible; an incomplete trailing
        // item is ignored rather than throwing.
        var list = new List<TlvEntry>();
        int idx = 0;
        while (idx + 2 <= input.Length)
        {
            var tag = (TlvTag)input[idx];
            int len = input[idx + 1];
            idx += 2;
            if (idx + len > input.Length)
            {
                break;
            }
            list.Add(new TlvEntry(tag, input.Slice(idx, len).ToArray()));
            idx += len;
        }
        return list;
    }

    public static byte[] Collect(IReadOnlyList<TlvEntry> entries, TlvTag tag)
    {
        using var ms = new MemoryStream();
        foreach (var e in entries)
        {
            if (e.Tag == tag)
            {
                ms.Write(e.Data);
            }
        }
        return ms.ToArray();
    }

    public static bool Contains(IReadOnlyList<TlvEntry> entries, TlvTag tag) =>
        entries.Any(e => e.Tag == tag);
}

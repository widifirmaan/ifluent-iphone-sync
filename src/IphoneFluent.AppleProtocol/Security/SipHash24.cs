using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace IphoneFluent.AppleProtocol.Security;

/// <summary>
/// SipHash-2-4 implementation for verifying Apple _remotepairing._tcp mDNS authTag TXT records.
/// </summary>
public static class SipHash24
{
    public static ulong Compute(ReadOnlySpan<byte> key16, ReadOnlySpan<byte> data)
    {
        if (key16.Length != 16)
        {
            throw new ArgumentException("SipHash key must be 16 bytes.", nameof(key16));
        }

        ulong k0 = BinaryPrimitives.ReadUInt64LittleEndian(key16[..8]);
        ulong k1 = BinaryPrimitives.ReadUInt64LittleEndian(key16[8..16]);

        ulong v0 = 0x736f6d6570736575UL ^ k0;
        ulong v1 = 0x646f72616e646f6dUL ^ k1;
        ulong v2 = 0x6c7967656e657261UL ^ k0;
        ulong v3 = 0x7465646279746573UL ^ k1;

        int blocks = data.Length / 8;
        for (int i = 0; i < blocks; i++)
        {
            ulong m = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(i * 8, 8));
            v3 ^= m;
            SipRound(ref v0, ref v1, ref v2, ref v3);
            SipRound(ref v0, ref v1, ref v2, ref v3);
            v0 ^= m;
        }

        ulong tail = (ulong)data.Length << 56;
        int remStart = blocks * 8;
        for (int i = 0; i < data.Length - remStart; i++)
        {
            tail |= (ulong)data[remStart + i] << (8 * i);
        }

        v3 ^= tail;
        SipRound(ref v0, ref v1, ref v2, ref v3);
        SipRound(ref v0, ref v1, ref v2, ref v3);
        v0 ^= tail;

        v2 ^= 0xff;
        for (int i = 0; i < 4; i++)
        {
            SipRound(ref v0, ref v1, ref v2, ref v3);
        }

        return v0 ^ v1 ^ v2 ^ v3;
    }

    public static byte[] ComputeRemotePairingAuthTag(ReadOnlySpan<byte> altIrk16, string serviceIdentifier)
    {
        ulong hash = Compute(altIrk16, Encoding.UTF8.GetBytes(serviceIdentifier));
        Span<byte> le = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(le, hash);
        var tag = new byte[6];
        for (int i = 0; i < 6; i++)
        {
            tag[i] = le[5 - i];
        }
        return tag;
    }

    public static bool ValidateRemotePairingAuthTag(ReadOnlySpan<byte> altIrk16, string serviceIdentifier, string base64AuthTag)
    {
        if (altIrk16.Length != 16)
        {
            return false;
        }
        try
        {
            byte[] raw = Convert.FromBase64String(base64AuthTag.Trim());
            if (raw.Length != 6)
            {
                return false;
            }
            return ComputeRemotePairingAuthTag(altIrk16, serviceIdentifier).AsSpan().SequenceEqual(raw);
        }
        catch
        {
            return false;
        }
    }

    private static void SipRound(ref ulong v0, ref ulong v1, ref ulong v2, ref ulong v3)
    {
        v0 += v1;
        v1 = BitOperations.RotateLeft(v1, 13);
        v1 ^= v0;
        v0 = BitOperations.RotateLeft(v0, 32);

        v2 += v3;
        v3 = BitOperations.RotateLeft(v3, 16);
        v3 ^= v2;

        v0 += v3;
        v3 = BitOperations.RotateLeft(v3, 21);
        v3 ^= v0;

        v2 += v1;
        v1 = BitOperations.RotateLeft(v1, 17);
        v1 ^= v2;
        v2 = BitOperations.RotateLeft(v2, 32);
    }
}

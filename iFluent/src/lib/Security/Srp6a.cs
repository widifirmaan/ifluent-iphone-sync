using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace IphoneFluent.AppleProtocol.Security;

// Apple RemotePairing / HAP SRP-6a over RFC 5054 G_3072 with SHA-512. Preserves exact byte-padding semantics of Apple's RemotePairing implementation.
public static class AppleSrp6a
{
    public const string Group3072Hex =
        "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74" +
        "020BBEA63B139B22514A08798E3404DDEF9519B3CD3A431B302B0A6DF25F1437" +
        "4FE1356D6D51C245E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7ED" +
        "EE386BFB5A899FA5AE9F24117C4B1FE649286651ECE45B3DC2007CB8A163BF0" +
        "598DA48361C55D39A69163FA8FD24CF5F83655D23DCA3AD961C62F356208552B" +
        "B9ED529077096966D670C354E4ABC9804F1746C08CA18217C32905E462E36CE3" +
        "BE39E772C180E86039B2783A2EC07A28FB5C55DF06F4C52C9DE2BCBF69558171" +
        "83995497CEA956AE515D2261898FA051015728E5A8AAAC42DAD33170D04507A" +
        "33A85521ABDF1CBA64ECFB850458DBEF0A8AEA71575D060C7DB3970F85A6E1E4" +
        "C7ABF5AE8CDB0933D71E8C94E04A25619DCEE3D2261AD2EE6BF12FFA06D98A0" +
        "864D87602733EC86A64521F2B18177B200CBBE117577A615D6C770988C0BAD94" +
        "6E208E24FA074E5AB3143DB5BFCE0FD108E4B82D120A93AD2CAFFFFFFFFFFFFFFFF";

    public static readonly byte[] GroupPrimeBytes = Convert.FromHexString(Group3072Hex);
    public static readonly BigInteger N = new(GroupPrimeBytes, isUnsigned: true, isBigEndian: true);
    public static readonly BigInteger G = new(5);
    public const int PrimeLengthBytes = 384;

    public readonly record struct ClientSession(byte[] ClientProofM1, byte[] ExpectedServerProofM2, byte[] SessionKey);

    public static byte[] ComputePublicEphemeral(ReadOnlySpan<byte> privateEphemeral)
    {
        var a = new BigInteger(privateEphemeral, isUnsigned: true, isBigEndian: true);
        return BigInteger.ModPow(G, a, N).ToByteArray(isUnsigned: true, isBigEndian: true);
    }

    public static ClientSession ProcessServerChallenge(
        ReadOnlySpan<byte> clientPrivateEphemeral,
        string username,
        string password,
        ReadOnlySpan<byte> salt,
        ReadOnlySpan<byte> serverPublicEphemeralB)
    {
        var a = new BigInteger(clientPrivateEphemeral, isUnsigned: true, isBigEndian: true);
        var aPub = BigInteger.ModPow(G, a, N);
        var bPub = new BigInteger(serverPublicEphemeralB, isUnsigned: true, isBigEndian: true);

        if ((bPub % N).IsZero)
        {
            throw new CryptographicException("Server SRP ephemeral public key B is congruent to 0 mod N.");
        }

        byte[] aBytes = aPub.ToByteArray(isUnsigned: true, isBigEndian: true);
        byte[] bBytes = bPub.ToByteArray(isUnsigned: true, isBigEndian: true);

        var u = ComputeU(aBytes, bBytes);
        var k = ComputeK();

        byte[] userBytes = Encoding.UTF8.GetBytes(username);
        byte[] passBytes = Encoding.UTF8.GetBytes(password);
        byte[] identityHash = ComputeIdentityHash(userBytes, passBytes);
        var x = ComputeX(salt, identityHash);

        // S = ((B - (k * g^x % N)) % N) ^ (a + u * x) % N
        var kgx = (k * BigInteger.ModPow(G, x, N)) % N;
        var baseVal = (bPub % N - kgx + N) % N;
        var exp = a + (u * x);
        var secret = BigInteger.ModPow(baseVal, exp, N);
        byte[] sessionKey = SHA512.HashData(secret.ToByteArray(isUnsigned: true, isBigEndian: true));

        byte[] m1 = ComputeM1(aBytes, bBytes, sessionKey, userBytes, salt);
        byte[] m2 = ComputeM2(aBytes, m1, sessionKey);
        return new ClientSession(m1, m2, sessionKey);
    }

    public static bool VerifyServerProof(in ClientSession session, ReadOnlySpan<byte> serverProofM2) =>
        serverProofM2.Length == session.ExpectedServerProofM2.Length &&
        CryptographicOperations.FixedTimeEquals(session.ExpectedServerProofM2, serverProofM2);

    internal static byte[] ComputeVerifier(string username, string password, ReadOnlySpan<byte> salt)
    {
        byte[] userBytes = Encoding.UTF8.GetBytes(username);
        byte[] passBytes = Encoding.UTF8.GetBytes(password);
        byte[] identityHash = ComputeIdentityHash(userBytes, passBytes);
        var x = ComputeX(salt, identityHash);
        return BigInteger.ModPow(G, x, N).ToByteArray(isUnsigned: true, isBigEndian: true);
    }

    internal static byte[] ComputeServerPublicEphemeral(ReadOnlySpan<byte> serverPrivateEphemeralB, ReadOnlySpan<byte> verifier)
    {
        var b = new BigInteger(serverPrivateEphemeralB, isUnsigned: true, isBigEndian: true);
        var v = new BigInteger(verifier, isUnsigned: true, isBigEndian: true);
        var k = ComputeK();
        var bPub = ((k * v) % N + BigInteger.ModPow(G, b, N)) % N;
        return bPub.ToByteArray(isUnsigned: true, isBigEndian: true);
    }

    internal static (byte[] ExpectedM1, byte[] ServerProofM2, byte[] SessionKey) ProcessClientProofOnServer(
        ReadOnlySpan<byte> serverPrivateEphemeralB,
        ReadOnlySpan<byte> verifier,
        ReadOnlySpan<byte> clientPublicEphemeralA,
        string username,
        ReadOnlySpan<byte> salt)
    {
        var b = new BigInteger(serverPrivateEphemeralB, isUnsigned: true, isBigEndian: true);
        var v = new BigInteger(verifier, isUnsigned: true, isBigEndian: true);
        var aPub = new BigInteger(clientPublicEphemeralA, isUnsigned: true, isBigEndian: true);
        if ((aPub % N).IsZero)
        {
            throw new CryptographicException("Client SRP ephemeral public key A is congruent to 0 mod N.");
        }

        var k = ComputeK();
        var bPub = ((k * v) % N + BigInteger.ModPow(G, b, N)) % N;
        byte[] aBytes = aPub.ToByteArray(isUnsigned: true, isBigEndian: true);
        byte[] bBytes = bPub.ToByteArray(isUnsigned: true, isBigEndian: true);

        var u = ComputeU(aBytes, bBytes);
        var baseVal = (aPub * BigInteger.ModPow(v, u, N)) % N;
        var secret = BigInteger.ModPow(baseVal, b, N);
        byte[] sessionKey = SHA512.HashData(secret.ToByteArray(isUnsigned: true, isBigEndian: true));

        byte[] userBytes = Encoding.UTF8.GetBytes(username);
        byte[] m1 = ComputeM1(aBytes, bBytes, sessionKey, userBytes, salt);
        byte[] m2 = ComputeM2(aBytes, m1, sessionKey);
        return (m1, m2, sessionKey);
    }

    private static BigInteger ComputeU(ReadOnlySpan<byte> aBytes, ReadOnlySpan<byte> bBytes)
    {
        // Apple's SRP hashes PAD(A) | PAD(B) at the full 384-byte modulus width, not minimal
        // big-endian encodings; short ephemerals must still occupy the same hash input length.
        byte[] aPad = PadToPrime(aBytes);
        byte[] bPad = PadToPrime(bBytes);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        sha.AppendData(aPad);
        sha.AppendData(bPad);
        return new BigInteger(sha.GetHashAndReset(), isUnsigned: true, isBigEndian: true);
    }

    private static BigInteger ComputeK()
    {
        byte[] gPadded = PadToPrime(G.ToByteArray(isUnsigned: true, isBigEndian: true));
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        sha.AppendData(GroupPrimeBytes);
        sha.AppendData(gPadded);
        return new BigInteger(sha.GetHashAndReset(), isUnsigned: true, isBigEndian: true);
    }

    private static byte[] ComputeIdentityHash(ReadOnlySpan<byte> username, ReadOnlySpan<byte> password)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        sha.AppendData(username);
        sha.AppendData([(byte)':']);
        sha.AppendData(password);
        return sha.GetHashAndReset();
    }

    private static BigInteger ComputeX(ReadOnlySpan<byte> salt, ReadOnlySpan<byte> identityHash)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        sha.AppendData(salt);
        sha.AppendData(identityHash);
        return new BigInteger(sha.GetHashAndReset(), isUnsigned: true, isBigEndian: true);
    }

    private static byte[] ComputeM1(
        ReadOnlySpan<byte> aBytes,
        ReadOnlySpan<byte> bBytes,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> username,
        ReadOnlySpan<byte> salt)
    {
        // Ported from pymobiledevice3 remote/srp.py (commit 64bbc80): M1 hashes minimal big-endian
        // A and B (only k and u pad to the modulus width).
        byte[] aMin = ToMinimalBytes(aBytes);
        byte[] bMin = ToMinimalBytes(bBytes);

        byte[] nHash = SHA512.HashData(GroupPrimeBytes);
        byte[] gHash = SHA512.HashData(G.ToByteArray(isUnsigned: true, isBigEndian: true));
        for (int i = 0; i < nHash.Length; i++)
        {
            gHash[i] ^= nHash[i];
        }

        byte[] userHash = SHA512.HashData(username);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        sha.AppendData(gHash);
        sha.AppendData(userHash);
        sha.AppendData(salt);
        sha.AppendData(aMin);
        sha.AppendData(bMin);
        sha.AppendData(key);
        return sha.GetHashAndReset();
    }

    private static byte[] ComputeM2(ReadOnlySpan<byte> aBytes, ReadOnlySpan<byte> m1, ReadOnlySpan<byte> key)
    {
        // Ported from pymobiledevice3 remote/srp.py _session_key_proof_hash: minimal A.
        byte[] aMin = ToMinimalBytes(aBytes);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        sha.AppendData(aMin);
        sha.AppendData(m1);
        sha.AppendData(key);
        return sha.GetHashAndReset();
    }

    private static byte[] ToMinimalBytes(ReadOnlySpan<byte> input)
    {
        int i = 0;
        while (i < input.Length - 1 && input[i] == 0)
        {
            i++;
        }
        return input[i..].ToArray();
    }

    private static byte[] PadToPrime(ReadOnlySpan<byte> input)
    {
        if (input.Length == PrimeLengthBytes) return input.ToArray();
        if (input.Length > PrimeLengthBytes) throw new ArgumentException("Value exceeds 3072-bit prime length.");
        byte[] result = new byte[PrimeLengthBytes];
        input.CopyTo(result.AsSpan(PrimeLengthBytes - input.Length));
        return result;
    }
}

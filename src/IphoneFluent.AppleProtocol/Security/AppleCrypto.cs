using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Agreement;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace IphoneFluent.AppleProtocol.Security;

/// <summary>
/// Pure managed cryptographic primitives compatible with Apple RemotePairing across all Windows 10/11 hosts.
/// </summary>
public static class AppleCrypto
{
    private static readonly SecureRandom Rng = new();
    private static readonly byte[] UuidNamespaceDnsBigEndian =
    [
        0x6b, 0xa7, 0xb8, 0x10, 0x9d, 0xad, 0x11, 0xd1,
        0x80, 0xb4, 0x00, 0xc0, 0x4f, 0xd4, 0x30, 0xc8
    ];

    public static byte[] HkdfSha512(
        ReadOnlySpan<byte> ikm,
        ReadOnlySpan<byte> salt,
        ReadOnlySpan<byte> info,
        int outputLength)
    {
        return HKDF.DeriveKey(
            HashAlgorithmName.SHA512,
            ikm.ToArray(),
            outputLength,
            salt.IsEmpty ? null : salt.ToArray(),
            info.IsEmpty ? null : info.ToArray());
    }

    public static byte[] ChaCha20Poly1305Encrypt(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> plaintext,
        ReadOnlySpan<byte> aad = default)
    {
        if (key.Length != 32) throw new ArgumentException("ChaCha20-Poly1305 key must be 32 bytes.", nameof(key));
        if (nonce.Length != 12) throw new ArgumentException("ChaCha20-Poly1305 nonce must be 12 bytes.", nameof(nonce));

        var cipher = new Org.BouncyCastle.Crypto.Modes.ChaCha20Poly1305();
        var parameters = new AeadParameters(new KeyParameter(key), 128, nonce.ToArray(), aad.ToArray());
        cipher.Init(true, parameters);

        var output = new byte[cipher.GetOutputSize(plaintext.Length)];
        int len = cipher.ProcessBytes(plaintext.ToArray(), 0, plaintext.Length, output, 0);
        len += cipher.DoFinal(output, len);
        return len == output.Length ? output : output[..len];
    }

    public static byte[] ChaCha20Poly1305Decrypt(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> ciphertextWithTag,
        ReadOnlySpan<byte> aad = default)
    {
        if (key.Length != 32) throw new ArgumentException("ChaCha20-Poly1305 key must be 32 bytes.", nameof(key));
        if (nonce.Length != 12) throw new ArgumentException("ChaCha20-Poly1305 nonce must be 12 bytes.", nameof(nonce));

        var cipher = new Org.BouncyCastle.Crypto.Modes.ChaCha20Poly1305();
        var parameters = new AeadParameters(new KeyParameter(key), 128, nonce.ToArray(), aad.ToArray());
        cipher.Init(false, parameters);

        var output = new byte[cipher.GetOutputSize(ciphertextWithTag.Length)];
        int len = cipher.ProcessBytes(ciphertextWithTag.ToArray(), 0, ciphertextWithTag.Length, output, 0);
        len += cipher.DoFinal(output, len);
        return len == output.Length ? output : output[..len];
    }

    public static (byte[] PrivateKey, byte[] PublicKey) GenerateEd25519KeyPair()
    {
        var priv = new Ed25519PrivateKeyParameters(Rng);
        var pub = priv.GeneratePublicKey();
        return (priv.GetEncoded(), pub.GetEncoded());
    }

    public static byte[] SignEd25519(byte[] privateKey32, ReadOnlySpan<byte> message)
    {
        var priv = new Ed25519PrivateKeyParameters(privateKey32);
        var signer = new Ed25519Signer();
        signer.Init(true, priv);
        byte[] msg = message.ToArray();
        signer.BlockUpdate(msg, 0, msg.Length);
        return signer.GenerateSignature();
    }

    public static bool VerifyEd25519(byte[] publicKey32, ReadOnlySpan<byte> message, byte[] signature)
    {
        var pub = new Ed25519PublicKeyParameters(publicKey32);
        var verifier = new Ed25519Signer();
        verifier.Init(false, pub);
        byte[] msg = message.ToArray();
        verifier.BlockUpdate(msg, 0, msg.Length);
        return verifier.VerifySignature(signature);
    }

    public static (byte[] PrivateKey, byte[] PublicKey) GenerateX25519KeyPair()
    {
        var priv = new X25519PrivateKeyParameters(Rng);
        var pub = priv.GeneratePublicKey();
        return (priv.GetEncoded(), pub.GetEncoded());
    }

    public static byte[] ComputeX25519SharedSecret(byte[] privateKey32, byte[] peerPublicKey32)
    {
        var priv = new X25519PrivateKeyParameters(privateKey32);
        var pub = new X25519PublicKeyParameters(peerPublicKey32);
        var agreement = new X25519Agreement();
        agreement.Init(priv);
        byte[] secret = new byte[agreement.AgreementSize];
        agreement.CalculateAgreement(pub, secret, 0);
        return secret;
    }

    /// <summary>
    /// Computes deterministic RFC 4122 UUIDv3 under NAMESPACE_DNS, matching Rust uuid::Uuid::new_v3(&amp;NAMESPACE_DNS, name).
    /// </summary>
    public static string CreateUuidV3Dns(string name)
    {
        byte[] nameBytes = Encoding.UTF8.GetBytes(name);
        byte[] buffer = new byte[UuidNamespaceDnsBigEndian.Length + nameBytes.Length];
        UuidNamespaceDnsBigEndian.CopyTo(buffer, 0);
        nameBytes.CopyTo(buffer, UuidNamespaceDnsBigEndian.Length);

        byte[] hash = MD5.HashData(buffer);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30); // version 3
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80); // RFC 4122 variant

        string hex = Convert.ToHexString(hash).ToLowerInvariant();
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..32]}";
    }

    public static string CreateUuidV3DnsUpper(string name) =>
        CreateUuidV3Dns(name).ToUpperInvariant();

    /// <summary>
    /// Returns the case-preserving Windows DNS hostname (ComputerNameDnsHostname = 1),
    /// matching Python/Rust host_identifier() case sensitivity rather than uppercased MachineName.
    /// </summary>
    public static string GetDnsHostNameExactCase()
    {
        if (OperatingSystem.IsWindows())
        {
            char[] buf = new char[256];
            uint len = (uint)buf.Length;
            if (GetComputerNameExW(1, buf, ref len) && len > 0)
            {
                string s = new string(buf, 0, (int)len).Trim();
                if (!string.IsNullOrEmpty(s))
                {
                    return s;
                }
            }
        }
        return Environment.MachineName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetComputerNameExW(int nameType, [Out] char[] lpBuffer, ref uint nSize);
}

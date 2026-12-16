using System.Security.Cryptography;
using IphoneFluent.AppleProtocol.Lockdown;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.Security;

namespace IphoneFluent.Protocol.Tests;

public sealed class CryptoAndEncodingTests
{
    [Fact]
    public void Tlv8_ChunksAndReassemblesOver255Bytes()
    {
        byte[] large = new byte[400];
        RandomNumberGenerator.Fill(large);

        byte[] encoded = Tlv8Codec.Serialize([
            new TlvEntry(TlvTag.State, [0x03]),
            new TlvEntry(TlvTag.PublicKey, large)
        ]);

        var decoded = Tlv8Codec.Deserialize(encoded);
        Assert.Equal(3, decoded.Count);
        Assert.Equal(255, decoded[1].Data.Length);
        Assert.Equal(145, decoded[2].Data.Length);
        Assert.Equal(large, Tlv8Codec.Collect(decoded, TlvTag.PublicKey));
    }

    [Fact]
    public void Opack_RoundTripsRemotePairingPeerDict()
    {
        var dict = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["altIRK"] = PlistValue.Data([0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10]),
            ["accountID"] = PlistValue.String("11111111-2222-3333-4444-555555555555"),
            ["model"] = PlistValue.String("iPhone17,1"),
            ["name"] = PlistValue.String("Test iPhone"),
            ["remotepairing_udid"] = PlistValue.String("00008140-0011223344556677")
        });

        byte[] opack = OpackCodec.Encode(dict);
        var decoded = OpackCodec.Decode(opack);

        Assert.Equal("iPhone17,1", decoded.Get("model")?.AsString());
        Assert.Equal("Test iPhone", decoded.Get("name")?.AsString());
        Assert.Equal(16, decoded.Get("altIRK")?.AsData()?.Length);
    }

    [Fact]
    public void SipHash24_MatchesKnownAppleAuthTagVector()
    {
        byte[] altIrk = Convert.FromBase64String("Mgp6ZGPzXM2ku9br46vsiw==");
        const string serviceId = "2BE6E510-0325-4365-923E-B14C6F57DB3A";
        const string expectedTag = "kXjlTr2l";

        Assert.True(SipHash24.ValidateRemotePairingAuthTag(altIrk, serviceId, expectedTag));
        Assert.False(SipHash24.ValidateRemotePairingAuthTag(altIrk, serviceId, "AAAAAAAA"));
    }

    [Fact]
    public void Srp6a_ClientAndServerHandshake_SucceedsWithCorrectPinAndFailsWithWrongPin()
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        const string pin = "000000";
        byte[] verifier = AppleSrp6a.ComputeVerifier("Pair-Setup", pin, salt);

        byte[] aPriv = RandomNumberGenerator.GetBytes(32);
        byte[] bPriv = RandomNumberGenerator.GetBytes(32);
        byte[] aPub = AppleSrp6a.ComputePublicEphemeral(aPriv);
        byte[] bPub = AppleSrp6a.ComputeServerPublicEphemeral(bPriv, verifier);

        var clientSession = AppleSrp6a.ProcessServerChallenge(aPriv, "Pair-Setup", pin, salt, bPub);
        var (expectedM1, serverM2, serverKey) = AppleSrp6a.ProcessClientProofOnServer(
            bPriv, verifier, aPub, "Pair-Setup", salt);

        Assert.Equal(expectedM1, clientSession.ClientProofM1);
        Assert.True(AppleSrp6a.VerifyServerProof(clientSession, serverM2));
        Assert.Equal(serverKey, clientSession.SessionKey);

        var wrongSession = AppleSrp6a.ProcessServerChallenge(aPriv, "Pair-Setup", "999999", salt, bPub);
        Assert.NotEqual(expectedM1, wrongSession.ClientProofM1);
    }

    [Fact]
    public void AppleCrypto_ChaCha20Poly1305_Ed25519_X25519_WorkInPureManagedCode()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        byte[] nonce = "\0\0\0\0PS-Msg05"u8.ToArray();
        byte[] plain = "RemotePairingSecretPayload"u8.ToArray();

        byte[] cipher = AppleCrypto.ChaCha20Poly1305Encrypt(key, nonce, plain);
        byte[] roundTrip = AppleCrypto.ChaCha20Poly1305Decrypt(key, nonce, cipher);
        Assert.Equal(plain, roundTrip);

        var (edPriv, edPub) = AppleCrypto.GenerateEd25519KeyPair();
        byte[] sig = AppleCrypto.SignEd25519(edPriv, plain);
        Assert.True(AppleCrypto.VerifyEd25519(edPub, plain, sig));

        var (aPriv, aPub) = AppleCrypto.GenerateX25519KeyPair();
        var (bPriv, bPub) = AppleCrypto.GenerateX25519KeyPair();
        byte[] secA = AppleCrypto.ComputeX25519SharedSecret(aPriv, bPub);
        byte[] secB = AppleCrypto.ComputeX25519SharedSecret(bPriv, aPub);
        Assert.Equal(secA, secB);

        string uuid = AppleCrypto.CreateUuidV3Dns("IphoneFluentHost");
        Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-3[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$", uuid);
    }

    [Fact]
    public void CertificateGenerator_SignsDevicePublicKeyAndBuildsSchannelCert()
    {
        using var devRsa = RSA.Create(2048);
        byte[] devPubPem = devRsa.ExportRSAPublicKeyPemBytesCompat();

        var certs = CertificateGenerator.GenerateCertificates(devPubPem);
        Assert.Contains("-----BEGIN CERTIFICATE-----", System.Text.Encoding.ASCII.GetString(certs.HostCertificatePem));
        Assert.Contains("-----BEGIN CERTIFICATE-----", System.Text.Encoding.ASCII.GetString(certs.DeviceCertificatePem));
        Assert.Contains("-----BEGIN PRIVATE KEY-----", System.Text.Encoding.ASCII.GetString(certs.PrivateKeyPkcs8Pem));

        using var schannelCert = CertificateGenerator.LoadSchannelClientCertificate(
            certs.HostCertificatePem,
            certs.PrivateKeyPkcs8Pem);
        Assert.True(schannelCert.HasPrivateKey);
    }
}

internal static class RsaTestExtensions
{
    public static byte[] ExportRSAPublicKeyPemBytesCompat(this RSA rsa) =>
        System.Text.Encoding.ASCII.GetBytes(rsa.ExportRSAPublicKeyPem());
}

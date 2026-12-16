using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace IphoneFluent.AppleProtocol.Lockdown;

public sealed record GeneratedLockdownCerts(
    byte[] HostCertificatePem,
    byte[] DeviceCertificatePem,
    byte[] PrivateKeyPkcs8Pem);

public static class CertificateGenerator
{
    public static GeneratedLockdownCerts GenerateCertificates(byte[] devicePublicKeyPemBytes)
    {
        string devPubPem = EnsurePemString(devicePublicKeyPemBytes, "RSA PUBLIC KEY");
        using var deviceRsa = RSA.Create();
        deviceRsa.ImportFromPem(devPubPem);

        using var caRsa = RSA.Create(2048);
        var now = DateTimeOffset.UtcNow.AddMinutes(-5);
        var expires = now.AddYears(10);

        byte[] emptyDn = [0x30, 0x00];
        var emptyIssuer = new X500DistinguishedName(emptyDn);

        var caReq = new CertificateRequest(emptyIssuer, caRsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var caCert = caReq.CreateSelfSigned(now, expires);

        var devPublicKey = PublicKey.CreateFromSubjectPublicKeyInfo(deviceRsa.ExportSubjectPublicKeyInfo(), out _);
        var devReq = new CertificateRequest(new X500DistinguishedName("CN=Device"), devPublicKey, HashAlgorithmName.SHA256);
        var signer = X509SignatureGenerator.CreateForRSA(caRsa, RSASignaturePadding.Pkcs1);
        using var devCert = devReq.Create(emptyIssuer, signer, now, expires, [1]);

        string hostPem = caCert.ExportCertificatePem();
        string devPem = devCert.ExportCertificatePem();
        string privPem = caRsa.ExportPkcs8PrivateKeyPem();

        return new GeneratedLockdownCerts(
            Encoding.ASCII.GetBytes(NormalizeLf(hostPem)),
            Encoding.ASCII.GetBytes(NormalizeLf(devPem)),
            Encoding.ASCII.GetBytes(NormalizeLf(privPem)));
    }

    /// <summary>
    /// Creates an X509Certificate2 backed by a PKCS#12 key container so Windows Schannel SslStream can present it as a client certificate.
    /// </summary>
    public static X509Certificate2 LoadSchannelClientCertificate(byte[] certificateData, byte[] privateKeyData)
    {
        string certPem = EnsurePemString(certificateData, "CERTIFICATE");
        string keyPem = EnsurePemString(privateKeyData, "PRIVATE KEY");

        using var ephemeral = X509Certificate2.CreateFromPem(certPem, keyPem);
        string pfxPwd = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        byte[] pfxBytes = ephemeral.Export(X509ContentType.Pkcs12, pfxPwd);
        return new X509Certificate2(pfxBytes, pfxPwd, X509KeyStorageFlags.Exportable);
    }

    public static byte[] EnsurePemHeaders(byte[] data, string pemLabel) =>
        Encoding.ASCII.GetBytes(EnsurePemString(data, pemLabel));

    private static string EnsurePemString(byte[] data, string pemLabel)
    {
        string raw = Encoding.UTF8.GetString(data).Trim();
        if (raw.Contains("-----BEGIN", StringComparison.Ordinal))
        {
            return raw;
        }

        string b64 = IsLikelyBase64(raw)
            ? new string(raw.Where(c => !char.IsWhiteSpace(c)).ToArray())
            : Convert.ToBase64String(data);

        var sb = new StringBuilder();
        sb.Append("-----BEGIN ").Append(pemLabel).Append("-----\n");
        for (int i = 0; i < b64.Length; i += 64)
        {
            int take = Math.Min(64, b64.Length - i);
            sb.Append(b64, i, take).Append('\n');
        }
        sb.Append("-----END ").Append(pemLabel).Append("-----\n");
        return sb.ToString();
    }

    private static string NormalizeLf(string s) =>
        s.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd() + "\n";

    private static bool IsLikelyBase64(string text)
    {
        if (text.Length == 0) return false;
        foreach (char c in text)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '+' || c == '/' || c == '=' || char.IsWhiteSpace(c)))
            {
                return false;
            }
        }
        return true;
    }
}

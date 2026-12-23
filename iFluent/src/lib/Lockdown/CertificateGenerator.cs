using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace IphoneFluent.AppleProtocol.Lockdown;

// Ported from pymobiledevice3/ca.py (GPL-3.0-or-later, commit 64bbc80). Generates the root → host certificate chain plus a device certificate that mirror the libimobiledevice C behaviour: empty DN, serial = 1, BasicConstraints/KeyUsage extensions, SubjectKeyIdentifier on the device leaf, and SHA-1 only for iOS &lt; 4.
public sealed record GeneratedLockdownCerts(
    byte[] HostCertificatePem,
    byte[] DeviceCertificatePem,
    byte[] RootCertificatePem,
    byte[] PrivateKeyPkcs8Pem,
    byte[] RootPrivateKeyPkcs8Pem);

public static class CertificateGenerator
{
    private const int Serial = 1;
    private const int RsaKeyBits = 2048;
    private const int Exponent = 65537;

    // SHA-1 for devices older than iOS 4.0.0, SHA-256 otherwise (upstream select_hash_algorithm).
    public static HashAlgorithmName SelectHashAlgorithm(string? deviceVersion)
    {
        if (string.IsNullOrWhiteSpace(deviceVersion))
        {
            return HashAlgorithmName.SHA256;
        }

        string[] parts = deviceVersion.Split('.', StringSplitOptions.RemoveEmptyEntries);
        int major = parts.Length > 0 && int.TryParse(parts[0], out int m) ? m : int.MaxValue;
        return major < 4 ? HashAlgorithmName.SHA1 : HashAlgorithmName.SHA256;
    }

    public static GeneratedLockdownCerts GenerateCertificates(byte[] devicePublicKeyPemBytes, string? deviceVersion = null)
    {
        HashAlgorithmName alg = SelectHashAlgorithm(deviceVersion);

        using var rootRsa = RSA.Create(RsaKeyBits);
        using var hostRsa = RSA.Create(RsaKeyBits);
        using var deviceRsa = RSA.Create();
        deviceRsa.ImportFromPem(EnsurePemString(devicePublicKeyPemBytes, "RSA PUBLIC KEY"));

        DateTimeOffset notBefore = DateTimeOffset.UtcNow.AddMinutes(-1);
        DateTimeOffset notAfter = notBefore.AddMinutes(1).AddDays(365 * 10);

        // Root CA: self-signed, empty DN, serial 1, BasicConstraints CA:TRUE (critical).
        var emptyName = new X500DistinguishedName([]);
        var rootReq = new CertificateRequest(emptyName, rootRsa, alg, RSASignaturePadding.Pkcs1);
        rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, critical: true));
        using X509Certificate2 rootCert = rootReq.CreateSelfSigned(notBefore, notAfter);

        // Host leaf: empty DN, BasicConstraints CA:FALSE, KeyUsage digitalSignature|keyEncipherment, signed by root.
        var hostReq = new CertificateRequest(emptyName, hostRsa, alg, RSASignaturePadding.Pkcs1);
        AddLeafExtensions(hostReq);
        using X509Certificate2 hostCert = hostReq.Create(rootCert, notBefore, notAfter, [Serial]);

        // Device leaf: same as host leaf, plus SubjectKeyIdentifier from the device public key.
        var deviceReq = new CertificateRequest(emptyName, deviceRsa, alg, RSASignaturePadding.Pkcs1);
        AddLeafExtensions(deviceReq);
        deviceReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(deviceRsa.ExportSubjectPublicKeyInfo(), critical: false));
        using X509Certificate2 deviceCert = deviceReq.Create(rootCert, notBefore, notAfter, [Serial]);

        return new GeneratedLockdownCerts(
            PemBytes(hostCert.ExportCertificatePem()),
            PemBytes(deviceCert.ExportCertificatePem()),
            PemBytes(rootCert.ExportCertificatePem()),
            PemBytes(hostRsa.ExportPkcs8PrivateKeyPem()),
            PemBytes(rootRsa.ExportPkcs8PrivateKeyPem()));
    }

    private static void AddLeafExtensions(CertificateRequest req)
    {
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, critical: true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
    }

    private static byte[] PemBytes(string pem) => Encoding.ASCII.GetBytes(NormalizeLf(pem));

    // Creates an X509Certificate2 backed by a PKCS#12 key container so Windows Schannel SslStream can present it as a client certificate.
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

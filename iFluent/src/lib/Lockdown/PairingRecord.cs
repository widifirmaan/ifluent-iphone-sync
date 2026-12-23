using IphoneFluent.AppleProtocol.Plist;

namespace IphoneFluent.AppleProtocol.Lockdown;

public sealed class PairingRecord
{
    public required byte[] DeviceCertificate { get; init; }
    public required byte[] HostCertificate { get; init; }
    public required byte[] RootCertificate { get; init; }
    public required byte[] HostPrivateKey { get; init; }
    public required byte[] RootPrivateKey { get; init; }
    public required string SystemBuid { get; init; }
    public required string HostId { get; init; }
    public byte[]? EscrowBag { get; init; }
    public string WifiMacAddress { get; init; } = string.Empty;
    public string? Udid { get; init; }

    public static PairingRecord Parse(byte[] xmlOrBinaryPlist)
    {
        var root = PlistCodec.Parse(xmlOrBinaryPlist);
        return FromPlist(root);
    }

    public static PairingRecord FromPlist(PlistValue root)
    {
        return new PairingRecord
        {
            DeviceCertificate = CertificateGenerator.EnsurePemHeaders(
                root.Get("DeviceCertificate")?.AsData() ?? [], "CERTIFICATE"),
            HostCertificate = CertificateGenerator.EnsurePemHeaders(
                root.Get("HostCertificate")?.AsData() ?? [], "CERTIFICATE"),
            RootCertificate = CertificateGenerator.EnsurePemHeaders(
                root.Get("RootCertificate")?.AsData() ?? [], "CERTIFICATE"),
            HostPrivateKey = CertificateGenerator.EnsurePemHeaders(
                root.Get("HostPrivateKey")?.AsData() ?? [], "PRIVATE KEY"),
            RootPrivateKey = CertificateGenerator.EnsurePemHeaders(
                root.Get("RootPrivateKey")?.AsData() ?? [], "PRIVATE KEY"),
            SystemBuid = root.Get("SystemBUID")?.AsString() ?? string.Empty,
            HostId = root.Get("HostID")?.AsString() ?? string.Empty,
            EscrowBag = root.Get("EscrowBag")?.AsData(),
            WifiMacAddress = root.Get("WiFiMACAddress")?.AsString() ?? string.Empty,
            Udid = root.Get("UDID")?.AsString()
        };
    }

    public PlistValue ToPlistValue()
    {
        var dict = new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["DeviceCertificate"] = PlistValue.Data(CertificateGenerator.EnsurePemHeaders(DeviceCertificate, "CERTIFICATE")),
            ["HostPrivateKey"] = PlistValue.Data(CertificateGenerator.EnsurePemHeaders(HostPrivateKey, "PRIVATE KEY")),
            ["HostCertificate"] = PlistValue.Data(CertificateGenerator.EnsurePemHeaders(HostCertificate, "CERTIFICATE")),
            ["RootPrivateKey"] = PlistValue.Data(CertificateGenerator.EnsurePemHeaders(RootPrivateKey, "PRIVATE KEY")),
            ["RootCertificate"] = PlistValue.Data(CertificateGenerator.EnsurePemHeaders(RootCertificate, "CERTIFICATE")),
            ["SystemBUID"] = PlistValue.String(SystemBuid),
            ["HostID"] = PlistValue.String(HostId),
            ["WiFiMACAddress"] = PlistValue.String(WifiMacAddress)
        };
        if (EscrowBag is not null)
        {
            dict["EscrowBag"] = PlistValue.Data(EscrowBag);
        }
        if (!string.IsNullOrEmpty(Udid))
        {
            dict["UDID"] = PlistValue.String(Udid);
        }
        return PlistValue.Dict(dict);
    }

    public byte[] ToXmlBytes() => PlistCodec.ToXmlBytes(ToPlistValue());

    public static PairingRecord? TryLoadFromSystemLockdownDir(string udid)
    {
        if (string.IsNullOrWhiteSpace(udid)) return null;
        string clean = udid.Trim();
        if (clean.IndexOfAny(['/', '\\', ':', '\0']) >= 0 || clean.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }
        string file = $"{clean}.plist";

        var candidates = new List<string>();
        string? allUsers = Environment.GetEnvironmentVariable("ALLUSERSPROFILE");
        if (!string.IsNullOrWhiteSpace(allUsers))
        {
            candidates.Add(Path.Combine(allUsers, "Apple", "Lockdown", file));
        }
        candidates.Add(Path.Combine(@"C:\ProgramData\Apple\Lockdown", file));

        foreach (string path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (File.Exists(path))
            {
                try
                {
                    return Parse(File.ReadAllBytes(path));
                }
                catch
                {
                    // Continue probing fallback paths if damaged.
                }
            }
        }
        return null;
    }
}

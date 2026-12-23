using System.Buffers.Binary;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using IphoneFluent.AppleProtocol.Plist;

namespace IphoneFluent.AppleProtocol.Ddi;

public sealed class TssClient
{
    public const string DefaultTssUrl = "http://gs.apple.com/TSS/controller?action=2";
    // Ported from pymobiledevice3 restore/tss.py (commit 64bbc80): TSS_CLIENT_VERSION_STRING.
    private const string VersionInfo = "libauthinstall-1104.0.9";

    private static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    private readonly Dictionary<string, PlistValue> _fields = new(StringComparer.Ordinal)
    {
        ["@HostPlatformInfo"] = PlistValue.String("mac"),
        ["@VersionInfo"] = PlistValue.String(VersionInfo),
        ["@UUID"] = PlistValue.String(Guid.NewGuid().ToString("D").ToUpperInvariant())
    };

    public void Set(string key, PlistValue value) => _fields[key] = value;

    public void AddCommonApTags(ulong boardId, ulong chipId, ulong ecid, byte[]? apNonce, byte[]? sepNonce = null)
    {
        _fields["ApBoardID"] = PlistValue.UInteger(boardId);
        _fields["ApChipID"] = PlistValue.UInteger(chipId);
        _fields["ApECID"] = PlistValue.UInteger(ecid);
        _fields["ApProductionMode"] = PlistValue.Boolean(true);
        _fields["ApSecurityDomain"] = PlistValue.Integer(1);
        _fields["ApSecurityMode"] = PlistValue.Boolean(true);
        _fields["UID_MODE"] = PlistValue.Boolean(false);
        if (apNonce is not null) _fields["ApNonce"] = PlistValue.Data(apNonce);
        if (sepNonce is not null) _fields["SepNonce"] = PlistValue.Data(sepNonce);
    }

    public void AddApPersonalizationIdentifiers(Dictionary<string, PlistValue> identifiers)
    {
        foreach (var (k, v) in identifiers)
        {
            if (k.StartsWith("Ap,", StringComparison.Ordinal))
            {
                _fields[k] = v;
            }
        }
    }

    public void PopulateFromManifest(
        Dictionary<string, PlistValue> buildIdentity,
        Dictionary<string, PlistValue> parameters,
        List<PlistValue>? rulesOverride = null)
    {
        var manifest = buildIdentity.TryGetValue("Manifest", out var mVal) ? mVal.AsDict() : null;
        if (manifest is null) throw new InvalidDataException("Build identity missing Manifest dictionary.");

        foreach (var (key, val) in manifest)
        {
            var item = val.AsDict();
            if (item is null) continue;
            if (!item.TryGetValue("Info", out var infoVal) || infoVal.AsDict() is not { } info) continue;
            if (!item.TryGetValue("Trusted", out var tr) || tr.AsBool() != true) continue;

            var tssEntry = new Dictionary<string, PlistValue>(item, StringComparer.Ordinal);
            tssEntry.Remove("Info");

            var rules = rulesOverride ?? (info.TryGetValue("RestoreRequestRules", out var rVal) ? rVal.AsArray() : null);
            if (rules is not null)
            {
                ApplyRestoreRequestRules(tssEntry, parameters, rules);
            }

            if (!tssEntry.ContainsKey("Digest"))
            {
                tssEntry["Digest"] = PlistValue.Data([]);
            }
            _fields[key] = PlistValue.Dict(tssEntry);
        }
    }

    public void AddCryptex1Tags(
        Dictionary<string, PlistValue> buildIdentity,
        Dictionary<string, PlistValue> chipInstance,
        byte[] nonce)
    {
        _fields["@Cryptex1,Ticket"] = PlistValue.Boolean(true);
        _fields["Cryptex1,ChipID"] = PlistValue.UInteger(ParseNumericField(buildIdentity, "Cryptex1,ChipID"));
        _fields["Cryptex1,ProductClass"] = PlistValue.UInteger(ParseNumericField(buildIdentity, "Cryptex1,ProductClass"));

        foreach (string k in new[]
        {
            "Cryptex1,Type", "Cryptex1,SubType", "Cryptex1,UseProductClass",
            "Cryptex1,NonceDomain", "Cryptex1,Version", "Cryptex1,PreauthorizationVersion"
        })
        {
            if (!buildIdentity.TryGetValue(k, out var val))
            {
                throw new InvalidDataException($"Cryptex identity missing {k}.");
            }
            _fields[k] = val;
        }

        _fields["Cryptex1,Nonce"] = PlistValue.Data(nonce);

        bool prodMode = chipInstance.TryGetValue("img4_chip_cpro", out var cpro)
            && (cpro.AsBool() == true || (cpro.AsUInt64() ?? 0) != 0);
        _fields["Cryptex1,ProductionMode"] = PlistValue.Boolean(prodMode);
        _fields["Cryptex1,UDID"] = PlistValue.Data(BuildCryptex1Udid(chipInstance));
        _fields["Cryptex1,UniqueTagList"] = PlistValue.Data([]);

        var manifest = buildIdentity.TryGetValue("Manifest", out var mVal) ? mVal.AsDict() : null;
        if (manifest is null) throw new InvalidDataException("Cryptex identity missing Manifest.");

        foreach (var (key, entryVal) in manifest)
        {
            if (!key.StartsWith("Cryptex1,", StringComparison.Ordinal)) continue;
            var entry = entryVal.AsDict();
            if (entry is null) continue;
            bool personalize = entry.TryGetValue("Info", out var iv)
                && iv.AsDict()?.TryGetValue("Personalize", out var pv) == true
                && pv.AsBool() == true;
            if (!personalize) continue;

            if (!entry.TryGetValue("Digest", out var digest))
            {
                throw new InvalidDataException($"Cryptex manifest entry {key} missing Digest.");
            }
            _fields[key] = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
            {
                ["Digest"] = digest
            });
        }
    }

    public async Task<Dictionary<string, PlistValue>> SendAsync(CancellationToken ct = default)
    {
        byte[] bodyBytes = PlistCodec.ToXmlBytes(PlistValue.Dict(_fields));
        using var req = new HttpRequestMessage(HttpMethod.Post, DefaultTssUrl);
        req.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        req.Headers.TryAddWithoutValidation("User-Agent", "InetURL/1.0");
        req.Content = new ByteArrayContent(bodyBytes);
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("text/xml") { CharSet = "utf-8" };

        using var resp = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
        string text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        // Ported from pymobiledevice3 restore/tss.py send_receive: the response is
        // "STATUS=...&MESSAGE=<msg>&REQUEST_STRING=<plist>"; MESSAGE must be exactly SUCCESS.
        int msgIdx = text.IndexOf("MESSAGE=", StringComparison.Ordinal);
        string message = msgIdx >= 0
            ? text[(msgIdx + "MESSAGE=".Length)..].Split('&', 2)[0].Trim()
            : "(missing)";
        if (!string.Equals(message, "SUCCESS", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Apple's signing server (TSS) refused the request: {message}");
        }

        const string prefix = "REQUEST_STRING=";
        int reqIdx = text.IndexOf(prefix, StringComparison.Ordinal);
        if (reqIdx < 0)
        {
            throw new InvalidDataException("TSS response is missing REQUEST_STRING.");
        }

        string plistPart = text[(reqIdx + prefix.Length)..];
        var parsed = PlistCodec.ParseXml(plistPart);
        return parsed.AsDict() ?? throw new InvalidDataException("TSS response REQUEST_STRING is not a dictionary.");
    }

    public static Dictionary<string, PlistValue> SelectApBuildIdentity(
        Dictionary<string, PlistValue> buildManifest,
        ulong boardId,
        ulong chipId)
    {
        var list = buildManifest.TryGetValue("BuildIdentities", out var biVal) ? biVal.AsArray() : null;
        if (list is null) throw new InvalidDataException("BuildManifest missing BuildIdentities.");

        foreach (var item in list)
        {
            var dict = item.AsDict();
            if (dict is null) continue;
            if (TryParseHex(dict, "ApBoardID") == boardId && TryParseHex(dict, "ApChipID") == chipId)
            {
                return dict;
            }
        }
        throw new InvalidDataException($"No BuildIdentity matched BoardId=0x{boardId:X}, ChipID=0x{chipId:X}.");
    }

    public static Dictionary<string, PlistValue> SelectCryptexBuildIdentity(Dictionary<string, PlistValue> buildManifest)
    {
        var list = buildManifest.TryGetValue("BuildIdentities", out var biVal) ? biVal.AsArray() : null;
        if (list is null) throw new InvalidDataException("BuildManifest missing BuildIdentities.");

        foreach (var item in list)
        {
            var dict = item.AsDict();
            if (dict is null) continue;
            string? variant = dict.TryGetValue("Info", out var iv)
                ? (iv.AsDict()?.TryGetValue("Variant", out var vv) == true ? vv.AsString() : null)
                : null;
            if (variant is not null && variant.EndsWith("Developer Disk Image Cryptex", StringComparison.Ordinal))
            {
                return dict;
            }
        }
        throw new InvalidDataException("No Developer Disk Image Cryptex identity in BuildManifest.");
    }

    private static byte[] BuildCryptex1Udid(Dictionary<string, PlistValue> chipInstance)
    {
        ulong chip = chipInstance.TryGetValue("img4_chip_chip", out var cv) ? cv.AsUInt64() ?? 0 : 0;
        ulong ecid = chipInstance.TryGetValue("img4_chip_ecid", out var ev) ? ev.AsUInt64() ?? 0 : 0;
        byte[] udid = new byte[16];
        BinaryPrimitives.WriteUInt64BigEndian(udid.AsSpan(0, 8), chip);
        BinaryPrimitives.WriteUInt64BigEndian(udid.AsSpan(8, 8), ecid);
        return udid;
    }

    private static void ApplyRestoreRequestRules(
        Dictionary<string, PlistValue> target,
        Dictionary<string, PlistValue> parameters,
        List<PlistValue> rules)
    {
        foreach (var r in rules)
        {
            var rule = r.AsDict();
            if (rule is null) continue;
            var conditions = rule.TryGetValue("Conditions", out var cv) ? cv.AsDict() : null;
            var actions = rule.TryGetValue("Actions", out var av) ? av.AsDict() : null;
            if (conditions is null || actions is null) continue;

            bool match = true;
            foreach (var (condKey, expected) in conditions)
            {
                string? paramKey = condKey switch
                {
                    "ApRawProductionMode" or "ApCurrentProductionMode" => "ApProductionMode",
                    "ApRawSecurityMode" => "ApSecurityMode",
                    "ApRequiresImage4" => "ApSupportsImg4",
                    "ApDemotionPolicyOverride" => "DemotionPolicy",
                    "ApInRomDFU" => "ApInRomDFU",
                    _ => null
                };
                if (paramKey is null || !parameters.TryGetValue(paramKey, out var actual) || !actual.Equals(expected))
                {
                    match = false;
                    break;
                }
            }

            if (!match) continue;
            foreach (var (actKey, actVal) in actions)
            {
                if (actVal.AsUInt64() == 255 || actVal.AsInt64() == 255) continue;
                target[actKey] = actVal;
            }
        }
    }

    private static ulong ParseNumericField(Dictionary<string, PlistValue> dict, string key) =>
        TryParseHex(dict, key) ?? throw new InvalidDataException($"Missing numeric field {key}.");

    private static ulong? TryParseHex(Dictionary<string, PlistValue> dict, string key)
    {
        if (!dict.TryGetValue(key, out var val)) return null;
        if (val.AsUInt64() is { } u) return u;
        if (val.AsString() is { } s)
        {
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                return ulong.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong hx) ? hx : null;
            }
            return ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong dec) ? dec : null;
        }
        return null;
    }
}

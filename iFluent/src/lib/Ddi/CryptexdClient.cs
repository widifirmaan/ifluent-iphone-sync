using System.Buffers.Binary;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.RemoteXpc;

namespace IphoneFluent.AppleProtocol.Ddi;

// Client for com.apple.security.cryptexd.remote (Cryptex1 DeveloperDiskImage install on iOS 27+).
public static class CryptexdClient
{
    public const string RsdServiceName = "com.apple.security.cryptexd.remote";
    private const ulong ClientVersion = 3;
    private const long DdiImageTypeIndex = 10;
    private const ulong DdiPersistence = 2;
    private const ulong DdiNoncePersistence = 1;

    public static async Task<bool> IsDdiInstalledAsync(
        Func<CancellationToken, Task<Stream>> openServiceStream,
        CancellationToken ct = default)
    {
        await using var stream = await openServiceStream(ct).ConfigureAwait(false);
        using var xpc = new RemoteXpcClient(stream);
        await xpc.DoHandshakeAsync(ct).ConfigureAwait(false);

        var reply = await InvokeRoutineAsync(xpc, "copy-installed", new Dictionary<string, XpcObject>(StringComparer.Ordinal), ct)
            .ConfigureAwait(false);
        var list = reply?.Get("remote-cryptex-array")?.AsArray();
        if (list is null) return false;

        foreach (var item in list)
        {
            if (string.Equals(item.Get("remote-cryptex-identifier")?.AsString(), "com.apple.MobileAsset.DDI", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    public static async Task InstallDdiAsync(
        Func<CancellationToken, Task<Stream>> openServiceStream,
        string restoreDir,
        Action<int, string>? onProgress = null,
        CancellationToken ct = default)
    {
        byte[] manifestBytes = await File.ReadAllBytesAsync(Path.Combine(restoreDir, "BuildManifest.plist"), ct).ConfigureAwait(false);
        var manifest = PlistCodec.Parse(manifestBytes).AsDict()
            ?? throw new InvalidDataException("Invalid Cryptex BuildManifest.plist.");
        var buildId = TssClient.SelectCryptexBuildIdentity(manifest);

        byte[] image = await File.ReadAllBytesAsync(Path.Combine(restoreDir, ResolveAssetPath(buildId, "Cryptex1,GenericDmg", "Image.dmg")), ct).ConfigureAwait(false);
        byte[] trustcache = await File.ReadAllBytesAsync(Path.Combine(restoreDir, ResolveAssetPath(buildId, "Cryptex1,GenericTrustCache", "Image.dmg.trustcache")), ct).ConfigureAwait(false);
        byte[] info = await File.ReadAllBytesAsync(Path.Combine(restoreDir, ResolveAssetPath(buildId, "Cryptex1,CryptexInfoPlist", "Image.dmg.cryptex_info")), ct).ConfigureAwait(false);
        byte[] volumehash = await File.ReadAllBytesAsync(Path.Combine(restoreDir, ResolveAssetPath(buildId, "Cryptex1,GenericVolume", "Image.dmg.root_hash")), ct).ConfigureAwait(false);

        ulong nonceDomain = buildId.TryGetValue("Cryptex1,NonceDomain", out var ndv)
            ? ndv.AsUInt64() ?? 2
            : 2;

        // 1. Read chip identifiers
        Dictionary<string, PlistValue> chipInstance;
        await using (var s1 = await openServiceStream(ct).ConfigureAwait(false))
        using (var xpc1 = new RemoteXpcClient(s1))
        {
            await xpc1.DoHandshakeAsync(ct).ConfigureAwait(false);
            var argv = await InvokeRoutineAsync(xpc1, "read-personalization-id", new(), ct).ConfigureAwait(false);
            chipInstance = argv?.AsDict() ?? throw new InvalidOperationException("Missing chip instance from cryptexd.");
        }

        // 2. Read cryptex nonce
        byte[] nonce;
        await using (var s2 = await openServiceStream(ct).ConfigureAwait(false))
        using (var xpc2 = new RemoteXpcClient(s2))
        {
            await xpc2.DoHandshakeAsync(ct).ConfigureAwait(false);
            var nArgv = await InvokeRoutineAsync(xpc2, "get-nonce", new Dictionary<string, XpcObject>(StringComparer.Ordinal)
            {
                ["nonce-domain-handle"] = XpcObject.UInt64(nonceDomain)
            }, ct).ConfigureAwait(false);
            byte[] blob = nArgv?.Get("nonce")?.AsData() ?? throw new InvalidOperationException("Missing cryptexd nonce.");
            nonce = UnwrapNonce(blob);
        }

        onProgress?.Invoke(75, "Signing Cryptex1 DDI via Apple TSS...");
        var tss = new TssClient();
        tss.AddCryptex1Tags(buildId, chipInstance, nonce);
        var tssResp = await tss.SendAsync(ct).ConfigureAwait(false);
        byte[] im4m = (tssResp.TryGetValue("Cryptex1,Ticket", out var ctkt) ? ctkt.AsData() : null)
            ?? (tssResp.TryGetValue("ApImg4Ticket", out var atkt) ? atkt.AsData() : null)
            ?? throw new InvalidOperationException("TSS response missing Cryptex1,Ticket.");

        // 3. Install payloads
        await using var s3 = await openServiceStream(ct).ConfigureAwait(false);
        using var xpc3 = new RemoteXpcClient(s3);
        await xpc3.DoHandshakeAsync(ct).ConfigureAwait(false);

        var props = BuildCryptex1Properties(buildId);
        var installArgv = new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["auth"] = XpcObject.UInt64(0),
            ["client-version"] = XpcObject.UInt64(ClientVersion),
            ["cryptex1-properties"] = XpcObject.Dict(props),
            ["image-type-index"] = XpcObject.Int64(DdiImageTypeIndex),
            ["nonce-persistence"] = XpcObject.UInt64(DdiNoncePersistence),
            ["persistence"] = XpcObject.UInt64(DdiPersistence)
        };

        (string Key, byte[] Data)[] transfers =
        [
            ("image", image),
            ("trustcache", trustcache),
            ("im4m", im4m),
            ("info", info),
            ("volumehash", volumehash)
        ];

        for (int i = 0; i < transfers.Length; i++)
        {
            ulong tid = (ulong)(i + 1);
            installArgv[transfers[i].Key] = XpcObject.FileTransfer(
                tid,
                XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
                {
                    ["s"] = XpcObject.UInt64((ulong)transfers[i].Data.Length)
                }));
        }

        var reqObj = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["routine"] = XpcObject.String("install"),
            ["argv"] = XpcObject.Dict(installArgv)
        });
        await xpc3.SendObjectAsync(reqObj, expectReply: true, ct).ConfigureAwait(false);

        for (int i = 0; i < transfers.Length; i++)
        {
            onProgress?.Invoke(80 + i * 3, $"Uploading {transfers[i].Key} to iPhone...");
            await xpc3.SendFileTransferAsync((ulong)(i + 1), transfers[i].Data, null, ct).ConfigureAwait(false);
        }

        // Upstream INSTALL_REPLY_TIMEOUT = 60 s (cryptexd may fail silently and leave the connection open).
        var finalReply = await xpc3.ReceiveAsync(TimeSpan.FromSeconds(60), ct).ConfigureAwait(false);
        ValidateReply("install", finalReply);
    }

    private static async Task<PlistValue?> InvokeRoutineAsync(
        RemoteXpcClient xpc,
        string routine,
        Dictionary<string, XpcObject> argv,
        CancellationToken ct)
    {
        var req = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["routine"] = XpcObject.String(routine),
            ["argv"] = XpcObject.Dict(argv)
        });
        await xpc.SendObjectAsync(req, expectReply: true, ct).ConfigureAwait(false);
        var reply = await xpc.ReceiveAsync(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        return ValidateReply(routine, reply);
    }

    private static PlistValue? ValidateReply(string routine, PlistValue reply)
    {
        if (reply.Get("cferr") is { } cferr)
        {
            string? desc = cferr.Get("cferr_userinfo")?.Get("NSLocalizedDescription")?.AsString();
            throw new InvalidOperationException($"cryptexd {routine} failed: {desc ?? "CFError"}");
        }
        long err = reply.Get("error")?.AsInt64() ?? 0;
        if (err != 0)
        {
            throw new InvalidOperationException($"cryptexd {routine} returned errno {err}.");
        }
        return reply.Get("argv");
    }

    private static byte[] UnwrapNonce(byte[] blob)
    {
        // Layout: 2-byte lead, nonce bytes, then a little-endian u32 holding the nonce length.
        if (blob.Length < 7 || blob.Length > 1024)
            throw new InvalidDataException($"Malformed cryptex nonce length {blob.Length}.");
        uint len = BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(blob.Length - 4, 4));
        // The nonce region ends before the trailing length field, so cap at blob.Length - 6;
        // allowing 2 + len up to blob.Length would fold the length bytes into the nonce.
        if (len == 0 || len > blob.Length - 6 || len > 64)
            throw new InvalidDataException($"Cryptex nonce length {len} out of range for blob {blob.Length}.");
        return blob[2..(2 + (int)len)];
    }

    private static Dictionary<string, XpcObject> BuildCryptex1Properties(Dictionary<string, PlistValue> id) =>
        new(StringComparer.Ordinal)
        {
            ["Cryptex1,UseProductClass"] = XpcObject.FromPlist(id["Cryptex1,UseProductClass"]),
            ["MountedCryptex"] = XpcObject.Bool(false),
            ["Cryptex1,SubType"] = XpcObject.UInt64(id["Cryptex1,SubType"].AsUInt64() ?? 0),
            ["Cryptex1,NonceDomain"] = XpcObject.UInt64(id["Cryptex1,NonceDomain"].AsUInt64() ?? 2),
            ["Cryptex1,Version"] = XpcObject.FromPlist(id["Cryptex1,Version"]),
            ["Cryptex1,PreauthVersion"] = XpcObject.FromPlist(id["Cryptex1,PreauthorizationVersion"])
        };

    private static string ResolveAssetPath(Dictionary<string, PlistValue> buildId, string key, string fallbackFile)
    {
        string? rel = buildId.TryGetValue("Manifest", out var mv)
            ? (mv.AsDict()?.TryGetValue(key, out var kv) == true
                ? (kv.AsDict()?.TryGetValue("Info", out var iv) == true
                    ? (iv.AsDict()?.TryGetValue("Path", out var pv) == true ? pv.AsString() : null)
                    : null)
                : null)
            : null;
        return string.IsNullOrEmpty(rel) ? fallbackFile : rel;
    }
}

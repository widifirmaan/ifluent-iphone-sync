using System.Security.Cryptography;
using IphoneFluent.AppleProtocol.Lockdown;
using IphoneFluent.AppleProtocol.Plist;

namespace IphoneFluent.AppleProtocol.Ddi;

// Client for com.apple.mobile.mobile_image_mounter (Personalized DDI on iOS 17-26).
public sealed class MobileImageMounterClient : IAsyncDisposable, IDisposable
{
    public const string LockdownServiceName = "com.apple.mobile.mobile_image_mounter";

    private Stream _stream;

    public MobileImageMounterClient(Stream stream)
    {
        _stream = stream;
    }

    public async Task<byte[]?> TryLookupImageAsync(string imageType = "Personalized", CancellationToken ct = default)
    {
        var req = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["Command"] = PlistValue.String("LookupImage"),
            ["ImageType"] = PlistValue.String(imageType)
        });
        await LockdownClient.SendPlistAsync(_stream, req, ct).ConfigureAwait(false);
        var res = await LockdownClient.ReadPlistAsync(_stream, ct).ConfigureAwait(false);

        // Ported from pymobiledevice3 lookup_image(): an explicit ImagePresent=false, or an empty
        // signature list, means "not mounted" (the caller then checks CopyDevices).
        if (res.Get("ImagePresent")?.AsBool() == false)
        {
            return null;
        }
        var sig = res.Get("ImageSignature");
        if (sig?.AsArray() is { } list)
        {
            return list.Count > 0 ? list[0].AsData() : null;
        }
        return sig?.AsData();
    }

    // Ported from pymobiledevice3 mobile_image_mounter.is_image_mounted: LookupImage may return an empty ImageSignature for a Personalized image that is actually mounted (observed on iOS 27.0), so CopyDevices is consulted as well before deciding an image is not mounted.
    public async Task<bool> IsImageMountedAsync(string imageType = "Personalized", CancellationToken ct = default)
    {
        if (await TryLookupImageAsync(imageType, ct).ConfigureAwait(false) is not null)
        {
            return true;
        }

        try
        {
            var req = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
            {
                ["Command"] = PlistValue.String("CopyDevices")
            });
            await LockdownClient.SendPlistAsync(_stream, req, ct).ConfigureAwait(false);
            var res = await LockdownClient.ReadPlistAsync(_stream, ct).ConfigureAwait(false);
            if (res.Get("EntryList")?.AsArray() is { } entries)
            {
                return entries.Any(e =>
                    string.Equals(e.Get("DiskImageType")?.AsString(), imageType, StringComparison.Ordinal));
            }
        }
        catch
        {
            // Legacy mobile_storage_proxy hangs up after an unknown command; treat as not mounted.
        }
        return false;
    }

    public async Task MountPersonalizedAsync(
        Func<CancellationToken, Task<Stream>> reconnectStreamFactory,
        byte[] image,
        byte[] trustCache,
        byte[] buildManifestBytes,
        ulong uniqueChipId,
        CancellationToken ct = default)
    {
        byte[] imageHash = SHA384.HashData(image);
        byte[]? manifestSig = await TryQueryPersonalizationManifestAsync("DeveloperDiskImage", imageHash, ct)
            .ConfigureAwait(false);

        if (manifestSig is null)
        {
            // Device closes socket when Lookup/QueryManifest does not find an existing signature.
            await _stream.DisposeAsync().ConfigureAwait(false);
            _stream = await reconnectStreamFactory(ct).ConfigureAwait(false);

            var buildManifest = PlistCodec.Parse(buildManifestBytes).AsDict()
                ?? throw new InvalidDataException("Invalid BuildManifest.plist.");
            manifestSig = await FetchManifestFromTssAsync(buildManifest, uniqueChipId, ct).ConfigureAwait(false);
        }

        await UploadImageAsync("Personalized", image, manifestSig, ct).ConfigureAwait(false);
        await MountImageAsync("Personalized", manifestSig, trustCache, ct).ConfigureAwait(false);
    }

    private async Task<byte[]?> TryQueryPersonalizationManifestAsync(
        string imageType,
        byte[] imageHash,
        CancellationToken ct)
    {
        var req = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["Command"] = PlistValue.String("QueryPersonalizationManifest"),
            ["PersonalizedImageType"] = PlistValue.String(imageType),
            ["ImageType"] = PlistValue.String(imageType),
            ["ImageSignature"] = PlistValue.Data(imageHash)
        });
        await LockdownClient.SendPlistAsync(_stream, req, ct).ConfigureAwait(false);
        var res = await LockdownClient.ReadPlistAsync(_stream, ct).ConfigureAwait(false);
        return res.Get("ImageSignature")?.AsData();
    }

    private async Task<byte[]> FetchManifestFromTssAsync(
        Dictionary<string, PlistValue> buildManifest,
        ulong ecid,
        CancellationToken ct)
    {
        var idReq = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["Command"] = PlistValue.String("QueryPersonalizationIdentifiers")
        });
        await LockdownClient.SendPlistAsync(_stream, idReq, ct).ConfigureAwait(false);
        var idRes = await LockdownClient.ReadPlistAsync(_stream, ct).ConfigureAwait(false);
        var ids = idRes.Get("PersonalizationIdentifiers")?.AsDict()
            ?? throw new InvalidOperationException("Missing PersonalizationIdentifiers from image mounter.");

        ulong boardId = ids.TryGetValue("BoardId", out var bv) ? bv.AsUInt64() ?? 0 : 0;
        ulong chipId = ids.TryGetValue("ChipID", out var cv) ? cv.AsUInt64() ?? 0 : 0;

        var nonceReq = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["Command"] = PlistValue.String("QueryNonce"),
            ["PersonalizedImageType"] = PlistValue.String("DeveloperDiskImage")
        });
        await LockdownClient.SendPlistAsync(_stream, nonceReq, ct).ConfigureAwait(false);
        var nonceRes = await LockdownClient.ReadPlistAsync(_stream, ct).ConfigureAwait(false);
        byte[] apNonce = nonceRes.Get("PersonalizationNonce")?.AsData()
            ?? throw new InvalidOperationException("Missing PersonalizationNonce from image mounter.");

        var buildId = TssClient.SelectApBuildIdentity(buildManifest, boardId, chipId);
        var parameters = new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["ApProductionMode"] = PlistValue.Boolean(true),
            ["ApSecurityMode"] = PlistValue.Boolean(true),
            ["ApSupportsImg4"] = PlistValue.Boolean(true)
        };

        List<PlistValue>? rules = null;
        if (buildId.TryGetValue("Manifest", out var mVal) &&
            mVal.AsDict()?.TryGetValue("LoadableTrustCache", out var tcVal) == true &&
            tcVal.AsDict()?.TryGetValue("Info", out var iv) == true &&
            iv.AsDict()?.TryGetValue("RestoreRequestRules", out var rv) == true)
        {
            rules = rv.AsArray();
        }

        var tss = new TssClient();
        tss.AddApPersonalizationIdentifiers(ids);
        tss.Set("@ApImg4Ticket", PlistValue.Boolean(true));
        tss.Set("@BBTicket", PlistValue.Boolean(true));
        tss.AddCommonApTags(boardId, chipId, ecid, apNonce, new byte[20]);
        tss.PopulateFromManifest(buildId, parameters, rules);

        var tssRes = await tss.SendAsync(ct).ConfigureAwait(false);
        return tssRes.TryGetValue("ApImg4Ticket", out var ticket) && ticket.AsData() is { } data
            ? data
            : throw new InvalidOperationException("TSS response missing ApImg4Ticket.");
    }

    private async Task UploadImageAsync(string imageType, byte[] image, byte[] signature, CancellationToken ct)
    {
        var req = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["Command"] = PlistValue.String("ReceiveBytes"),
            ["ImageType"] = PlistValue.String(imageType),
            ["ImageSize"] = PlistValue.UInteger((ulong)image.Length),
            ["ImageSignature"] = PlistValue.Data(signature)
        });
        await LockdownClient.SendPlistAsync(_stream, req, ct).ConfigureAwait(false);
        var ack = await LockdownClient.ReadPlistAsync(_stream, ct).ConfigureAwait(false);
        if (!string.Equals(ack.Get("Status")?.AsString(), "ReceiveBytesAck", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Expected ReceiveBytesAck, got '{ack.Get("Status")?.AsString()}'.");
        }

        await _stream.WriteAsync(image, ct).ConfigureAwait(false);
        await _stream.FlushAsync(ct).ConfigureAwait(false);

        var done = await LockdownClient.ReadPlistAsync(_stream, ct).ConfigureAwait(false);
        if (!string.Equals(done.Get("Status")?.AsString(), "Complete", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Image upload failed: status '{done.Get("Status")?.AsString()}'.");
        }
    }

    private async Task MountImageAsync(string imageType, byte[] signature, byte[] trustCache, CancellationToken ct)
    {
        var req = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["Command"] = PlistValue.String("MountImage"),
            ["ImageType"] = PlistValue.String(imageType),
            ["ImageSignature"] = PlistValue.Data(signature),
            ["ImageTrustCache"] = PlistValue.Data(trustCache)
        });
        await LockdownClient.SendPlistAsync(_stream, req, ct).ConfigureAwait(false);
        var res = await LockdownClient.ReadPlistAsync(_stream, ct).ConfigureAwait(false);
        if (!string.Equals(res.Get("Status")?.AsString(), "Complete", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"MountImage failed: status '{res.Get("Status")?.AsString()}'.");
        }
    }

    public void Dispose() => _stream.Dispose();
    public ValueTask DisposeAsync() => _stream.DisposeAsync();
}

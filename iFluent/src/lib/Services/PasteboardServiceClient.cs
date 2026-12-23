using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.RemoteXpc;

namespace IphoneFluent.AppleProtocol.Services;

public enum PasteboardInclusionPolicyKind
{
    AllResolved,
    AllPromised,
    MatchSource,
    PromiseSecondary,
    Threshold
}

public readonly record struct PasteboardDataPolicy(PasteboardInclusionPolicyKind Kind, long ThresholdBytes = 0)
{
    public static PasteboardDataPolicy AllResolved => new(PasteboardInclusionPolicyKind.AllResolved);
    public static PasteboardDataPolicy AllPromised => new(PasteboardInclusionPolicyKind.AllPromised);
    public static PasteboardDataPolicy MatchSource => new(PasteboardInclusionPolicyKind.MatchSource);
    public static PasteboardDataPolicy PromiseSecondary => new(PasteboardInclusionPolicyKind.PromiseSecondary);
    public static PasteboardDataPolicy Threshold(long bytes) => new(PasteboardInclusionPolicyKind.Threshold, bytes);

    internal XpcObject ToXpc()
    {
        var dict = new Dictionary<string, XpcObject>(StringComparer.Ordinal);
        switch (Kind)
        {
            case PasteboardInclusionPolicyKind.AllResolved:
                dict["allResolved"] = XpcObject.Dict();
                break;
            case PasteboardInclusionPolicyKind.AllPromised:
                dict["allPromised"] = XpcObject.Dict();
                break;
            case PasteboardInclusionPolicyKind.MatchSource:
                dict["matchSource"] = XpcObject.Dict();
                break;
            case PasteboardInclusionPolicyKind.PromiseSecondary:
                dict["promiseSecondary"] = XpcObject.Dict();
                break;
            case PasteboardInclusionPolicyKind.Threshold:
                dict["thresholdData"] = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
                {
                    ["bytes"] = XpcObject.Int64(ThresholdBytes)
                });
                break;
        }
        return XpcObject.Dict(dict);
    }
}

public abstract record PasteboardPayload
{
    public sealed record Inline(byte[] Bytes) : PasteboardPayload;
    public sealed record Promised(long? Size) : PasteboardPayload;
    public sealed record Error(string Message) : PasteboardPayload;
}

public sealed record PasteboardEntry(string Uti, PasteboardPayload Payload);

public sealed record PasteboardItem(int Index, IReadOnlyList<string> Types, IReadOnlyList<PasteboardEntry> Data);

// Upstream pasteboard_service._change_id: (nonce, changeCount) identifies one state of the device
// pasteboard. The nonce is opaque (string or data); it separates pasteboard generations whose
// changeCount happens to repeat (e.g. after a reboot).
// Change id of a pasteboard state (upstream pasteboard_service._change_id): (nonce, changeCount).
// Returned by SET_REPLY so the caller can recognise the change its own SET caused.
public readonly record struct PasteboardChangeId(string? Nonce, long? ChangeCount)
{
    public bool IsEmpty => Nonce is null && ChangeCount is null;
}

public sealed record PasteboardSnapshot(string? PasteboardName, long? ChangeCount, IReadOnlyList<PasteboardItem> Items, string? Nonce = null)
{
    public static PasteboardSnapshot Parse(PlistValue msg)
    {
        var root = msg.AsDict() ?? throw new InvalidDataException("Pasteboard message is not a dictionary.");
        var snapshot = root.TryGetValue("pasteboard", out var pbVal) && pbVal.AsDict() is { } pbDict ? pbDict : root;

        var meta = snapshot.TryGetValue("metadata", out var mv) ? mv.AsDict() : null;
        string? pbName = meta is not null && meta.TryGetValue("pasteboardName", out var nv) ? nv.AsString() : null;
        long? changeCount = meta is not null && meta.TryGetValue("changeCount", out var cv) ? cv.AsInt64() : null;
        string? nonce = null;
        if (meta is not null && meta.TryGetValue("nonce", out var ncv))
        {
            nonce = ncv.AsString() ?? (ncv.AsData() is { } nb ? Convert.ToBase64String(nb) : null);
        }

        var items = new List<PasteboardItem>();
        if (snapshot.TryGetValue("items", out var iv) && iv.AsArray() is { } arr)
        {
            for (int i = 0; i < arr.Count; i++)
            {
                items.Add(ParseItem(i, arr[i]));
            }
        }
        return new PasteboardSnapshot(pbName, changeCount, items, nonce);
    }

    public string? TryExtractText()
    {
        foreach (var item in Items)
        {
            foreach (string uti in PasteboardUtis.TextUtis)
            {
                var match = item.Data.FirstOrDefault(e => string.Equals(e.Uti, uti, StringComparison.Ordinal));
                if (match?.Payload is PasteboardPayload.Inline inline &&
                    PasteboardUtis.DecodeTextBytes(uti, inline.Bytes) is { } s)
                {
                    return s;
                }
            }
        }

        foreach (var item in Items)
        {
            foreach (string uti in PasteboardUtis.RichTextUtis)
            {
                var match = item.Data.FirstOrDefault(e => string.Equals(e.Uti, uti, StringComparison.Ordinal));
                if (match?.Payload is PasteboardPayload.Inline inline &&
                    PasteboardUtis.TryRichBytesToPlainText(uti, inline.Bytes) is { } richText)
                {
                    return richText;
                }
            }
        }
        return null;
    }

    public (string Uti, byte[] Bytes, string? FileName)? TryExtractInlineImage()
    {
        foreach (var item in Items)
        {
            foreach (string uti in PasteboardUtis.ImageUtis)
            {
                var match = item.Data.FirstOrDefault(e => string.Equals(e.Uti, uti, StringComparison.Ordinal));
                if (match?.Payload is PasteboardPayload.Inline inline && inline.Bytes.Length > 0)
                {
                    return (uti, inline.Bytes, PasteboardUtis.ExtractItemFilename(item));
                }
            }
        }

        // Ported from pymobiledevice3 pasteboard_service.snapshot_image: rich content (Notes, Safari
        // selections) publishes no image type of its own; the picture is a subresource of the
        // com.apple.webarchive representation.
        foreach (var item in Items)
        {
            var archive = item.Data.FirstOrDefault(e => string.Equals(e.Uti, PasteboardUtis.WebArchive, StringComparison.Ordinal));
            if (archive?.Payload is PasteboardPayload.Inline inline && inline.Bytes.Length > 0)
            {
                if (TryExtractWebArchiveImage(inline.Bytes) is { } image)
                {
                    return (image.Uti, image.Bytes, PasteboardUtis.ExtractItemFilename(item));
                }
            }
        }
        return null;
    }

    private static (string Uti, byte[] Bytes)? TryExtractWebArchiveImage(byte[] archiveBytes)
    {
        // WebSubresources entries carry WebResourceMIMEType + WebResourceData; map MIME back to UTI.
        try
        {
            var parsed = PlistCodec.Parse(archiveBytes);
            if (parsed.Get("WebSubresources")?.AsArray() is not { } resources)
            {
                return null;
            }
            foreach (var resource in resources)
            {
                string? mime = resource.Get("WebResourceMIMEType")?.AsString();
                byte[]? data = resource.Get("WebResourceData")?.AsData();
                if (data is not { Length: > 0 } || string.IsNullOrEmpty(mime))
                {
                    continue;
                }
                string? uti = PasteboardUtis.ImageUtiForMime(mime);
                if (uti is not null)
                {
                    return (uti, data);
                }
            }
        }
        catch
        {
        }
        return null;
    }

    private static PasteboardItem ParseItem(int index, PlistValue val)
    {
        var dict = val.AsDict();
        var types = new List<string>();
        if (dict is not null && dict.TryGetValue("types", out var tv) && tv.AsArray() is { } tArr)
        {
            foreach (var item in tArr)
            {
                if (item.AsString() is { } s) types.Add(s);
            }
        }

        var entries = new List<PasteboardEntry>();
        if (dict is not null && dict.TryGetValue("data", out var dv) && dv.AsDict() is { } dMap)
        {
            foreach (var (uti, datum) in dMap)
            {
                entries.Add(new PasteboardEntry(uti, ParsePayload(datum)));
            }
        }
        return new PasteboardItem(index, types, entries);
    }

    private static PasteboardPayload ParsePayload(PlistValue datum)
    {
        var d = datum.AsDict();
        if (d is null) return new PasteboardPayload.Promised(null);
        if (d.TryGetValue("data", out var dv) && dv.AsData() is { } bytes)
        {
            return new PasteboardPayload.Inline(bytes);
        }
        if (d.TryGetValue("error", out var ev))
        {
            return new PasteboardPayload.Error(ev.AsString() ?? ev.Kind.ToString());
        }
        long? size = d.TryGetValue("size", out var sv) ? sv.AsInt64() : null;
        return new PasteboardPayload.Promised(size);
    }
}

public static partial class PasteboardUtis
{
    private static readonly (string Mime, string Uti)[] ImageMimeMap =
    [
        ("image/png", "public.png"),
        ("image/jpeg", "public.jpeg"),
        ("image/heic", "public.heic"),
        ("image/tiff", "public.tiff"),
        ("image/gif", "com.compuserve.gif"),
        ("image/webp", "org.webmproject.webp")
    ];

    // Ported from pymobiledevice3 pasteboard_service.IMAGE_UTIS (lossless first).
    public static string? ImageUtiForMime(string mime) =>
        ImageMimeMap.FirstOrDefault(e => string.Equals(e.Mime, mime, StringComparison.OrdinalIgnoreCase)).Uti;

    public const string Utf8PlainText = "public.utf8-plain-text";
    public const string Utf16PlainText = "public.utf16-plain-text";
    public const string Utf16ExternalPlainText = "public.utf16-external-plain-text";
    public const string PlainText = "public.plain-text";
    public const string Text = "public.text";
    public const string Html = "public.html";
    public const string WebArchive = "com.apple.webarchive";
    public const string Rtf = "public.rtf";
    public const string Url = "public.url";
    public const string UrlName = "public.url-name";
    public const string Png = "public.png";
    public const string Jpeg = "public.jpeg";
    public const string Tiff = "public.tiff";
    public const string Heic = "public.heic";
    public const string Heif = "public.heif";
    public const string Pdf = "com.adobe.pdf";
    public const string Zip = "public.zip-archive";
    public const string PkwareZip = "com.pkware.zip-archive";
    public const string PlainData = "public.data";
    public const string ItemType = "public.item";
    public const string FileUrl = "public.file-url";
    public const string Filename = "com.apple.uikit.filename";
    public const string PromisedFileName = "com.apple.pasteboard.promised-file-name";
    public const string PromisedSuggestedFileName = "com.apple.pasteboard.promised-suggested-file-name";
    public const string PromisedFileContentType = "com.apple.pasteboard.promised-file-content-type";
    public const string FinodeFile = "com.apple.DocumentManager.FINode.File";
    public const string FinderNoderef = "com.apple.finder.noderef";

    public static readonly string[] TextUtis =
    [
        Utf8PlainText, PlainText, Text, Utf16ExternalPlainText, Utf16PlainText
    ];
    public static readonly string[] RichTextUtis = [Html, Rtf, Url];
    public static readonly string[] ImageUtis =
    [
        Png, Jpeg, "com.compuserve.gif", "org.webmproject.webp", Tiff,
        Heic, Heif, "com.microsoft.bmp", "public.avif", "public.svg-image", "com.microsoft.ico"
    ];

    private static readonly string[] BookmarkUtis = [FinodeFile, FinderNoderef, "com.apple.finder.node"];

    public static bool IsImageUti(string uti) => ImageUtis.Contains(uti, StringComparer.OrdinalIgnoreCase);

    public static bool IsMetadataOnlyUti(string uti)
    {
        if (string.IsNullOrWhiteSpace(uti)) return true;
        return string.Equals(uti, Filename, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(uti, PromisedFileName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(uti, PromisedSuggestedFileName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(uti, PromisedFileContentType, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(uti, FileUrl, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(uti, UrlName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(uti, FinodeFile, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(uti, FinderNoderef, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(uti, "com.apple.finder.node", StringComparison.OrdinalIgnoreCase) ||
               uti.StartsWith("com.apple.DocumentManager.", StringComparison.OrdinalIgnoreCase);
    }

    // Internal Apple reference/opaque UTIs (Photos PHAsset localIdentifiers, FileProvider bookmarks, dynamic wrapper UTIs, internal pasteboard state) that must not be saved as .bin files when real content UTIs exist.
    public static bool IsInternalReferenceUti(string uti)
    {
        if (IsMetadataOnlyUti(uti)) return true;
        return uti.StartsWith("com.apple.photos.", StringComparison.OrdinalIgnoreCase) ||
               uti.StartsWith("com.apple.mobilephotos.", StringComparison.OrdinalIgnoreCase) ||
               uti.StartsWith("com.apple.fileprovider.", StringComparison.OrdinalIgnoreCase) ||
               uti.StartsWith("com.apple.pasteboard.", StringComparison.OrdinalIgnoreCase) ||
               uti.StartsWith("com.apple.uikit.", StringComparison.OrdinalIgnoreCase) ||
               uti.StartsWith("com.apple.security.", StringComparison.OrdinalIgnoreCase) ||
               uti.StartsWith("com.apple.foundation.", StringComparison.OrdinalIgnoreCase) ||
               uti.StartsWith("com.apple.finder.", StringComparison.OrdinalIgnoreCase) ||
               uti.StartsWith("com.apple.spotlight.", StringComparison.OrdinalIgnoreCase) ||
               uti.StartsWith("dyn.", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsGenericDataUti(string uti) =>
        string.Equals(uti, PlainData, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(uti, ItemType, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(uti, "public.content", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(uti, "public.composite-content", StringComparison.OrdinalIgnoreCase);

    public static bool IsBookmarkPlistBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 16 || !bytes[..8].SequenceEqual("bplist00"u8))
        {
            return false;
        }
        try
        {
            var pl = PlistCodec.Parse(bytes);
            if (string.Equals(pl.Get("$archiver")?.AsString(), "NSKeyedArchiver", StringComparison.Ordinal))
            {
                if (pl.Get("$objects")?.AsArray() is { } objs)
                {
                    foreach (var o in objs)
                    {
                        if (o.Kind == PlistKind.String &&
                            o.AsString() is { } s &&
                            (s is "FINode" or "FI URL" or "NSURL" || s.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)))
                        {
                            return true;
                        }
                    }
                }
            }
        }
        catch
        {
        }
        return false;
    }

    public static string? DecodeTextBytes(string uti, byte[] bytes)
    {
        if (bytes.Length == 0) return null;
        string s;
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            s = Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }
        else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            s = Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }
        else if (string.Equals(uti, Utf16ExternalPlainText, StringComparison.OrdinalIgnoreCase))
        {
            // "external" is the network-order variant: UTF-16 big-endian without a BOM.
            s = Encoding.BigEndianUnicode.GetString(bytes);
        }
        else if (string.Equals(uti, Utf16PlainText, StringComparison.OrdinalIgnoreCase))
        {
            s = Encoding.Unicode.GetString(bytes);
        }
        else
        {
            s = Encoding.UTF8.GetString(bytes);
        }
        s = s.TrimEnd('\0');
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    public static string ExtensionForUti(string uti) => uti.Trim().ToLowerInvariant() switch
    {
        "com.adobe.pdf" => ".pdf",
        "public.zip-archive" or "com.pkware.zip-archive" or "public.archive" or "com.apple.archive" => ".zip",
        "org.gnu.gnu-zip-archive" => ".gz",
        "org.gnu.gnu-zip-tar-archive" => ".tgz",
        "public.tar-archive" => ".tar",
        "org.7-zip.7-zip-archive" or "org.7-zip.archive" => ".7z",
        "com.rarlab.rar-archive" or "public.rar-archive" => ".rar",
        "public.bzip2-archive" or "org.bzip.bzip2-archive" => ".bz2",
        "org.tukaani.xz-archive" => ".xz",
        "public.iso-image" => ".iso",
        "com.apple.disk-image-udif" => ".dmg",
        "com.android.package-archive" => ".apk",
        "com.apple.itunes.ipa" => ".ipa",
        "com.microsoft.word.doc" => ".doc",
        "org.openxmlformats.wordprocessingml.document" or "com.microsoft.word.docx" => ".docx",
        "com.microsoft.excel.xls" => ".xls",
        "org.openxmlformats.spreadsheetml.sheet" or "com.microsoft.excel.xlsx" => ".xlsx",
        "com.microsoft.powerpoint.ppt" => ".ppt",
        "org.openxmlformats.presentationml.presentation" or "com.microsoft.powerpoint.pptx" => ".pptx",
        "com.apple.iwork.pages.pages" or "com.apple.iwork.pages.sffpages" => ".pages",
        "com.apple.iwork.numbers.numbers" or "com.apple.iwork.numbers.sffnumbers" => ".numbers",
        "com.apple.iwork.keynote.key" or "com.apple.iwork.keynote.sffkey" => ".key",
        "public.mpeg-4" or "public.mpeg4" => ".mp4",
        "com.apple.m4v-video" => ".m4v",
        "com.apple.quicktime-movie" => ".mov",
        "public.avi" => ".avi",
        "org.matroska.mkv" => ".mkv",
        "org.webmproject.webm" => ".webm",
        "public.mp3" => ".mp3",
        "public.mpeg-4-audio" => ".m4a",
        "public.aac-audio" => ".aac",
        "org.xiph.flac" => ".flac",
        "org.xiph.ogg" => ".ogg",
        "com.microsoft.waveform-audio" => ".wav",
        "public.aiff-audio" => ".aiff",
        "public.vcard" => ".vcf",
        "public.rtf" => ".rtf",
        "com.apple.rtfd" => ".rtfd",
        "public.json" => ".json",
        "public.html" => ".html",
        "public.xml" => ".xml",
        "public.yaml" or "org.yaml.yaml" => ".yaml",
        "net.daringfireball.markdown" or "public.markdown" => ".md",
        "org.oasis-open.opendocument.text" => ".odt",
        "org.oasis-open.opendocument.spreadsheet" => ".ods",
        "org.oasis-open.opendocument.presentation" => ".odp",
        "org.idpf.epub-container" => ".epub",
        "public.png" => ".png",
        "public.jpeg" => ".jpg",
        "public.tiff" => ".tiff",
        "com.compuserve.gif" => ".gif",
        "com.microsoft.bmp" => ".bmp",
        "org.webmproject.webp" => ".webp",
        "public.heic" => ".heic",
        "public.heif" => ".heif",
        "public.avif" => ".avif",
        "public.svg-image" => ".svg",
        "com.microsoft.ico" => ".ico",
        "public.plain-text" or "public.utf8-plain-text" or "public.utf16-plain-text" or "public.utf16-external-plain-text" or "public.text" or "public.source-code" => ".txt",
        "public.log" => ".log",
        "public.comma-separated-values-text" => ".csv",
        "public.tab-separated-values-text" => ".tsv",
        "public.folder" or "public.directory" => ".zip",
        _ => ".bin"
    };

    public static string UtiForExtension(string ext) => ext.TrimStart('.').ToLowerInvariant() switch
    {
        "pdf" => Pdf,
        "zip" => Zip,
        "gz" => "org.gnu.gnu-zip-archive",
        "tgz" => "org.gnu.gnu-zip-tar-archive",
        "tar" => "public.tar-archive",
        "7z" => "org.7-zip.7-zip-archive",
        "rar" => "com.rarlab.rar-archive",
        "bz2" => "public.bzip2-archive",
        "xz" => "org.tukaani.xz-archive",
        "iso" => "public.iso-image",
        "dmg" => "com.apple.disk-image-udif",
        "apk" => "com.android.package-archive",
        "ipa" => "com.apple.itunes.ipa",
        "doc" => "com.microsoft.word.doc",
        "docx" => "org.openxmlformats.wordprocessingml.document",
        "xls" => "com.microsoft.excel.xls",
        "xlsx" => "org.openxmlformats.spreadsheetml.sheet",
        "ppt" => "com.microsoft.powerpoint.ppt",
        "pptx" => "org.openxmlformats.presentationml.presentation",
        "pages" => "com.apple.iwork.pages.pages",
        "numbers" => "com.apple.iwork.numbers.numbers",
        "key" => "com.apple.iwork.keynote.key",
        "rtf" => Rtf,
        "txt" or "ini" or "conf" or "cfg" => PlainText,
        "log" => "public.log",
        "md" or "markdown" => "net.daringfireball.markdown",
        "odt" => "org.oasis-open.opendocument.text",
        "ods" => "org.oasis-open.opendocument.spreadsheet",
        "odp" => "org.oasis-open.opendocument.presentation",
        "epub" => "org.idpf.epub-container",
        "csv" => "public.comma-separated-values-text",
        "tsv" => "public.tab-separated-values-text",
        "mp4" => "public.mpeg-4",
        "m4v" => "com.apple.m4v-video",
        "mov" => "com.apple.quicktime-movie",
        "avi" => "public.avi",
        "mkv" => "org.matroska.mkv",
        "webm" => "org.webmproject.webm",
        "mp3" => "public.mp3",
        "m4a" => "public.mpeg-4-audio",
        "aac" => "public.aac-audio",
        "flac" => "org.xiph.flac",
        "ogg" => "org.xiph.ogg",
        "wav" => "com.microsoft.waveform-audio",
        "aiff" or "aif" => "public.aiff-audio",
        "png" => Png,
        "jpg" or "jpeg" => Jpeg,
        "tif" or "tiff" => Tiff,
        "gif" => "com.compuserve.gif",
        "bmp" => "com.microsoft.bmp",
        "webp" => "org.webmproject.webp",
        "heic" => Heic,
        "heif" => Heif,
        "svg" => "public.svg-image",
        "ico" => "com.microsoft.ico",
        "avif" => "public.avif",
        "html" or "htm" => Html,
        "json" => "public.json",
        "xml" => "public.xml",
        "yaml" or "yml" => "public.yaml",
        "vcf" => "public.vcard",
        _ => PlainData
    };

    public static string? DetectExtensionFromMagicBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 8 && bytes[..8].SequenceEqual([(byte)0x89, (byte)'P', (byte)'N', (byte)'G', (byte)0x0D, (byte)0x0A, (byte)0x1A, (byte)0x0A]))
            return ".png";
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return ".jpg";
        if (bytes.Length >= 6 && (bytes[..6].SequenceEqual("GIF87a"u8) || bytes[..6].SequenceEqual("GIF89a"u8)))
            return ".gif";
        if (bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("WEBP"u8))
            return ".webp";
        if (bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("WAVE"u8))
            return ".wav";
        if (bytes.Length >= 4 && (bytes[..4].SequenceEqual("II*\0"u8) || bytes[..4].SequenceEqual("MM\0*"u8)))
            return ".tiff";
        if (bytes.Length >= 2 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
            return ".bmp";
        if (bytes.Length >= 12 && bytes.Slice(4, 4).SequenceEqual("ftyp"u8))
        {
            var brand = bytes.Slice(8, 4);
            if (brand.SequenceEqual("heic"u8) || brand.SequenceEqual("heix"u8) || brand.SequenceEqual("hevc"u8) ||
                brand.SequenceEqual("hevx"u8) || brand.SequenceEqual("mif1"u8) || brand.SequenceEqual("msf1"u8))
                return ".heic";
            if (brand.SequenceEqual("avif"u8) || brand.SequenceEqual("avis"u8))
                return ".avif";
            if (brand.SequenceEqual("qt  "u8))
                return ".mov";
            if (brand.SequenceEqual("M4A "u8))
                return ".m4a";
            if (brand.SequenceEqual("mp41"u8) || brand.SequenceEqual("mp42"u8) || brand.SequenceEqual("isom"u8) || brand.SequenceEqual("M4V "u8))
                return ".mp4";
        }
        if (bytes.Length >= 5 && bytes[..5].SequenceEqual("%PDF-"u8))
            return ".pdf";
        if (bytes.Length >= 4 && (bytes[..4].SequenceEqual("PK\x03\x04"u8) || bytes[..4].SequenceEqual("PK\x05\x06"u8)))
            return ".zip";
        if (bytes.Length >= 6 && bytes[..6].SequenceEqual([(byte)'7', (byte)'z', (byte)0xBC, (byte)0xAF, (byte)0x27, (byte)0x1C]))
            return ".7z";
        if (bytes.Length >= 6 && bytes[..6].SequenceEqual([(byte)'R', (byte)'a', (byte)'r', (byte)'!', (byte)0x1A, (byte)0x07]))
            return ".rar";
        if (bytes.Length >= 3 && bytes[0] == 0x1F && bytes[1] == 0x8B && bytes[2] == 0x08)
            return ".gz";
        if (bytes.Length >= 3 && bytes[..3].SequenceEqual("BZh"u8))
            return ".bz2";
        if (bytes.Length >= 6 && bytes[..6].SequenceEqual([(byte)0xFD, (byte)'7', (byte)'z', (byte)'X', (byte)'Z', (byte)0x00]))
            return ".xz";
        if (bytes.Length >= 4 && bytes[..4].SequenceEqual("fLaC"u8))
            return ".flac";
        if (bytes.Length >= 5 && bytes[..5].SequenceEqual("{\\rtf"u8))
            return ".rtf";
        return null;
    }

    public static string BuildClipboardFileUrl(string fileName)
    {
        string leaf = fileName.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "file.bin";
        return "file:///clipboard/" + Uri.EscapeDataString(leaf);
    }

    public static string? ExtractItemFilename(PasteboardItem item)
    {
        static string? ReadInlineUtf8(PasteboardItem it, string uti)
        {
            var entry = it.Data.FirstOrDefault(e => string.Equals(e.Uti, uti, StringComparison.Ordinal));
            if (entry?.Payload is PasteboardPayload.Inline inline)
            {
                return Encoding.UTF8.GetString(inline.Bytes).Trim('\0', ' ', '\r', '\n');
            }
            return null;
        }

        if (ReadInlineUtf8(item, PromisedSuggestedFileName) is { Length: > 0 } promisedName)
        {
            return promisedName;
        }

        if (ReadInlineUtf8(item, PromisedFileName) is { Length: > 0 } promisedPlainName)
        {
            return promisedPlainName;
        }

        if (ReadInlineUtf8(item, Filename) is { Length: > 0 } explicitName)
        {
            return explicitName;
        }

        if (ReadInlineUtf8(item, FileUrl) is { Length: > 0 } fileUrl &&
            ExtractLeafFromFileUrl(fileUrl) is { } leafFromFileUrl)
        {
            return leafFromFileUrl;
        }

        foreach (string bmUti in BookmarkUtis)
        {
            var entry = item.Data.FirstOrDefault(e => string.Equals(e.Uti, bmUti, StringComparison.OrdinalIgnoreCase));
            if (entry?.Payload is PasteboardPayload.Inline inline &&
                TryExtractFilenameFromBookmarkBytes(inline.Bytes) is { } bmName)
            {
                return bmName;
            }
        }

        bool hasNonUrlFileContent = item.Types.Any(t =>
            !IsInternalReferenceUti(t) &&
            !TextUtis.Contains(t, StringComparer.OrdinalIgnoreCase) &&
            !RichTextUtis.Contains(t, StringComparer.OrdinalIgnoreCase) &&
            (!string.Equals(ExtensionForUti(t), ".bin", StringComparison.OrdinalIgnoreCase) || IsGenericDataUti(t)));
        if (hasNonUrlFileContent && ReadInlineUtf8(item, UrlName) is { Length: > 0 } urlName)
        {
            return urlName;
        }

        return null;
    }

    public static string? ExtractLeafFromFileUrl(string rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl)) return null;
        string trimmed = rawUrl.Trim('\0', ' ', '\r', '\n');
        if (trimmed.EndsWith('/')) return null;
        string leaf = trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(leaf)) return null;
        return Uri.UnescapeDataString(leaf);
    }

    // Extracts the leaf filename from an iOS/macOS NSKeyedArchiver bplist bookmark (such as com.apple.DocumentManager.FINode.File from the iOS Files app).
    public static string? TryExtractFilenameFromBookmarkBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 16 || !bytes[..8].SequenceEqual("bplist00"u8))
        {
            return null;
        }

        try
        {
            var plist = PlistCodec.Parse(bytes);
            var candidates = new List<string>();
            CollectBookmarkStrings(plist, candidates);

            string? bestLeaf = null;
            int bestDepth = -1;
            foreach (string raw in candidates)
            {
                if (!raw.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)) continue;
                if (raw.EndsWith('/')) continue;

                // Pick the deepest file path inside the container/iCloud Drive URL, ignoring base mount URLs.
                int slashes = raw.Count(c => c == '/');
                if (slashes > bestDepth && ExtractLeafFromFileUrl(raw) is { Length: > 0 } leaf)
                {
                    bestDepth = slashes;
                    bestLeaf = leaf;
                }
            }

            if (bestLeaf is not null)
            {
                return bestLeaf;
            }

            foreach (string raw in candidates)
            {
                if (raw.Contains('\0') || raw.Contains(';')) continue;
                int lastSlash = raw.LastIndexOf('/');
                if (lastSlash > 0 && lastSlash < raw.Length - 1 &&
                    raw.Contains("Mobile Documents", StringComparison.OrdinalIgnoreCase))
                {
                    string leaf = raw[(lastSlash + 1)..].Trim();
                    if (!string.IsNullOrWhiteSpace(leaf)) return Uri.UnescapeDataString(leaf);
                }
            }
        }
        catch
        {
        }
        return null;

        static void CollectBookmarkStrings(PlistValue val, List<string> acc)
        {
            switch (val.Kind)
            {
                case PlistKind.String when val.StringValue is { Length: > 0 } s:
                    acc.Add(s);
                    break;
                case PlistKind.Array when val.ArrayValue is { } arr:
                    foreach (var child in arr) CollectBookmarkStrings(child, acc);
                    break;
                case PlistKind.Dictionary when val.DictValue is { } dict:
                    foreach (var (_, v) in dict) CollectBookmarkStrings(v, acc);
                    break;
            }
        }
    }

    public static string? TryRichBytesToPlainText(string uti, byte[] bytes)
    {
        if (bytes.Length >= 8 && bytes.AsSpan(0, 8).SequenceEqual("bplist00"u8) &&
            string.Equals(uti, Url, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var plist = PlistCodec.Parse(bytes);
                if (plist.Kind == PlistKind.Array && plist.ArrayValue is { Count: > 0 })
                {
                    foreach (var elem in plist.ArrayValue)
                    {
                        if (elem.Kind == PlistKind.String && !string.IsNullOrWhiteSpace(elem.StringValue))
                        {
                            return elem.StringValue.Trim();
                        }
                    }
                }
            }
            catch
            {
            }
        }

        string raw = Encoding.UTF8.GetString(bytes).Replace("\0", string.Empty, StringComparison.Ordinal);
        string text = uti switch
        {
            Html => StripHtml(raw),
            Rtf => StripRtf(raw),
            Url => raw.Trim(),
            _ => string.Empty
        };
        text = text.Trim();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static string StripHtml(string html)
    {
        string withoutScripts = ScriptStyleRegex().Replace(html, string.Empty);
        string withBreaks = BlockTagRegex().Replace(withoutScripts, "\n");
        string stripped = AnyTagRegex().Replace(withBreaks, string.Empty);
        return WebUtility.HtmlDecode(stripped);
    }

    private static string StripRtf(string rtf)
    {
        var sb = new StringBuilder(rtf.Length);
        int depth = 0;
        int? skipDepth = null;
        int i = 0;

        while (i < rtf.Length)
        {
            char c = rtf[i];
            if (c == '{')
            {
                depth++;
                if (skipDepth is null && i + 1 < rtf.Length && rtf[i + 1] == '\\')
                {
                    if (i + 2 < rtf.Length && rtf[i + 2] == '*')
                    {
                        skipDepth = depth;
                    }
                    else
                    {
                        int j = i + 2;
                        while (j < rtf.Length && char.IsAsciiLetter(rtf[j])) j++;
                        string w = rtf[(i + 2)..j];
                        if (w is "fonttbl" or "colortbl" or "listtable" or "listoverridetable" or "revtbl" or
                            "rsidtbl" or "xmlnstbl" or "latentstyles" or "datastore" or "pn" or
                            "stylesheet" or "info" or "pict" or "object" or "header" or "footer" or "themedata")
                        {
                            skipDepth = depth;
                        }
                    }
                }
                i++;
            }
            else if (c == '}')
            {
                if (skipDepth == depth) skipDepth = null;
                depth = Math.Max(0, depth - 1);
                i++;
            }
            else if (c == '\\' && i + 1 < rtf.Length)
            {
                char next = rtf[i + 1];
                if (next == '\'' && i + 3 < rtf.Length)
                {
                    if (skipDepth is null && byte.TryParse(rtf.AsSpan(i + 2, 2), System.Globalization.NumberStyles.HexNumber, null, out byte hexByte))
                    {
                        sb.Append(DecodeCp1252Byte(hexByte));
                    }
                    i += 4;
                }
                else if (char.IsAsciiLetter(next))
                {
                    int j = i + 1;
                    while (j < rtf.Length && char.IsAsciiLetter(rtf[j])) j++;
                    string word = rtf[(i + 1)..j];
                    if (j < rtf.Length && (rtf[j] == '-' || char.IsAsciiDigit(rtf[j])))
                    {
                        if (rtf[j] == '-') j++;
                        while (j < rtf.Length && char.IsAsciiDigit(rtf[j])) j++;
                    }
                    if (j < rtf.Length && rtf[j] == ' ') j++;
                    if (skipDepth is null)
                    {
                        if (word is "u" && j > i + 2)
                        {
                            int numStart = i + 2;
                            int numEnd = numStart;
                            if (numEnd < rtf.Length && rtf[numEnd] == '-') numEnd++;
                            while (numEnd < rtf.Length && char.IsAsciiDigit(rtf[numEnd])) numEnd++;
                            if (int.TryParse(rtf.AsSpan(numStart, numEnd - numStart), out int cp))
                            {
                                if (cp < 0) cp += 65536;
                                sb.Append((char)cp);
                                // Skip replacement fallback char ('?') immediately following \uN
                                if (j < rtf.Length && rtf[j] == '?') j++;
                            }
                        }
                        else if (word is "par" or "line" or "row") sb.Append('\n');
                        else if (word is "tab" or "cell") sb.Append('\t');
                    }
                    i = j;
                }
                else
                {
                    if (skipDepth is null && next is 'n' or '\\' or '{' or '}')
                    {
                        sb.Append(next == 'n' ? '\n' : next);
                    }
                    i += 2;
                }
            }
            else if (c is '\r' or '\n')
            {
                i++;
            }
            else
            {
                if (skipDepth is null) sb.Append(c);
                i++;
            }
        }
        return sb.ToString();
    }

    private static readonly char[] Cp1252HighRange =
    [
        '\u20AC', '\u0081', '\u201A', '\u0192', '\u201E', '\u2026', '\u2020', '\u2021',
        '\u02C6', '\u2030', '\u0160', '\u2039', '\u0152', '\u008D', '\u017D', '\u008F',
        '\u0090', '\u2018', '\u2019', '\u201C', '\u201D', '\u2022', '\u2013', '\u2014',
        '\u02DC', '\u2122', '\u0161', '\u203A', '\u0153', '\u009D', '\u017E', '\u0178'
    ];

    private static char DecodeCp1252Byte(byte b) =>
        b is >= 0x80 and <= 0x9F ? Cp1252HighRange[b - 0x80] : (char)b;

    [GeneratedRegex(@"<(script|style)[^>]*>[\s\S]*?</\1>|<!--[\s\S]*?-->", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptStyleRegex();

    [GeneratedRegex(@"</?(br|p|div|li|tr|h[1-6])\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockTagRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex AnyTagRegex();
}

// Client for com.apple.coredevice.pasteboardservice over RemoteXPC.
public sealed class PasteboardServiceClient : IAsyncDisposable, IDisposable
{
    public const string RsdServiceName = "com.apple.coredevice.pasteboardservice";
    public const string GeneralPasteboard = "general";
    public const int PlainDataFallbackMaxBytes = 1024 * 1024;

    private readonly RemoteXpcClient _xpc;
    private readonly SemaphoreSlim _rpcLock = new(1, 1);

    public bool IsFaulted => _xpc.IsFaulted;

    private PasteboardServiceClient(RemoteXpcClient xpc)
    {
        _xpc = xpc;
    }

    private async Task<PlistValue> SendReceiveLockedAsync(XpcObject request, TimeSpan timeout, CancellationToken ct, long? expectedBytes = null, Action<long, long>? onProgress = null)
    {
        // ReplyChannel is an uncorrelated FIFO; serialize request/reply pairs so a late reply
        // from a timed-out call cannot be consumed as the answer to the next one.
        await _rpcLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _xpc.SendObjectAsync(request, expectReply: true, ct, onProgress).ConfigureAwait(false);
            return await _xpc.ReceiveAsync(timeout, ct, expectedBytes, expectedBytes.HasValue ? onProgress : null).ConfigureAwait(false);
        }
        finally
        {
            _rpcLock.Release();
        }
    }

    public static async Task<PasteboardServiceClient> CreateAsync(Stream stream, CancellationToken ct = default)
    {
        var xpc = new RemoteXpcClient(stream);
        try
        {
            await xpc.DoHandshakeAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            xpc.Dispose();
            throw;
        }
        xpc.StartBackgroundPump();
        return new PasteboardServiceClient(xpc);
    }

    public async Task<PasteboardSnapshot> PullAsync(
        PasteboardDataPolicy? policy = null,
        string pasteboardName = GeneralPasteboard,
        CancellationToken ct = default,
        TimeSpan? timeout = null)
    {
        var req = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["command"] = XpcObject.String("PULL"),
            ["pasteboardName"] = XpcObject.String(pasteboardName),
            ["dataPolicy"] = (policy ?? PasteboardDataPolicy.AllResolved).ToXpc()
        });
        var reply = await SendReceiveLockedAsync(req, timeout ?? TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        ThrowIfServiceError(reply);
        return PasteboardSnapshot.Parse(reply);
    }

    public async Task<bool> PingKeepaliveAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        try
        {
            return await _xpc.PingAndMeasureRttMsAsync(timeout, ct).ConfigureAwait(false) is not null;
        }
        catch
        {
            return false;
        }
    }

    public async Task<byte[]?> ResolveAsync(
        long itemIndex,
        string uti,
        string pasteboardName = GeneralPasteboard,
        CancellationToken ct = default,
        long? expectedBytes = null,
        Action<long, long>? onProgress = null)
    {
        var req = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["command"] = XpcObject.String("RESOLVE"),
            ["pasteboardName"] = XpcObject.String(pasteboardName),
            ["itemIndex"] = XpcObject.Int64(itemIndex),
            ["type"] = XpcObject.String(uti)
        });
        var reply = await SendReceiveLockedAsync(req, TimeSpan.FromSeconds(120), ct, expectedBytes, onProgress).ConfigureAwait(false);
        ThrowIfServiceError(reply);
        return reply.Get("data")?.AsData();
    }

    public Task<PasteboardChangeId> SetTextAsync(string text, string pasteboardName = GeneralPasteboard, CancellationToken ct = default)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        var variants = new List<(string Uti, byte[] Bytes)>
        {
            (PasteboardUtis.Utf8PlainText, utf8),
            (PasteboardUtis.PlainText, utf8),
            (PasteboardUtis.Text, utf8)
        };
        return SetItemVariantsAsync(variants, pasteboardName, ct);
    }

    public Task<PasteboardChangeId> SetWebLinkAsync(string url, string pasteboardName = GeneralPasteboard, CancellationToken ct = default)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(url);
        var variants = new List<(string Uti, byte[] Bytes)>
        {
            (PasteboardUtis.Url, utf8),
            (PasteboardUtis.Utf8PlainText, utf8),
            (PasteboardUtis.PlainText, utf8),
            (PasteboardUtis.Text, utf8)
        };
        return SetItemVariantsAsync(variants, pasteboardName, ct);
    }

    public Task<PasteboardChangeId> SetImagesAsync(
        IReadOnlyList<(string Uti, byte[] Bytes)> variants,
        string pasteboardName = GeneralPasteboard,
        CancellationToken ct = default,
        Action<long, long>? onProgress = null)
    {
        if (variants.Count == 0) return Task.FromResult(default(PasteboardChangeId));
        return SetItemVariantsAsync(variants, pasteboardName, ct, onProgress);
    }

    public Task<PasteboardChangeId> SetFileAsync(
        byte[] bytes,
        string uti,
        string? fileName,
        string pasteboardName = GeneralPasteboard,
        CancellationToken ct = default,
        Action<long, long>? onProgress = null)
    {
        var variants = new List<(string Uti, byte[] Bytes)> { (uti, bytes) };
        AppendFileMetadataVariants(variants, fileName);
        if (!string.Equals(uti, PasteboardUtis.PlainData, StringComparison.Ordinal) &&
            (bytes.Length <= PlainDataFallbackMaxBytes ||
             string.Equals(PasteboardUtis.ExtensionForUti(uti), ".bin", StringComparison.OrdinalIgnoreCase)))
        {
            variants.Add((PasteboardUtis.PlainData, bytes));
        }
        return SetItemVariantsAsync(variants, pasteboardName, ct, onProgress);
    }

    public Task<PasteboardChangeId> SetImageFileAsync(
        byte[] bytes,
        string uti,
        string? fileName,
        byte[]? fallbackPngTwin = null,
        string pasteboardName = GeneralPasteboard,
        CancellationToken ct = default,
        Action<long, long>? onProgress = null)
    {
        var variants = new List<(string Uti, byte[] Bytes)> { (uti, bytes) };
        if (fallbackPngTwin is not null &&
            !string.Equals(uti, PasteboardUtis.Png, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uti, PasteboardUtis.Jpeg, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uti, PasteboardUtis.Heic, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uti, PasteboardUtis.Heif, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uti, "com.compuserve.gif", StringComparison.OrdinalIgnoreCase))
        {
            variants.Add((PasteboardUtis.Png, fallbackPngTwin));
        }
        AppendFileMetadataVariants(variants, fileName);
        if (!string.Equals(uti, PasteboardUtis.PlainData, StringComparison.Ordinal) &&
            bytes.Length <= PlainDataFallbackMaxBytes)
        {
            variants.Add((PasteboardUtis.PlainData, bytes));
        }
        return SetItemVariantsAsync(variants, pasteboardName, ct, onProgress);
    }

    public async Task SetAutoNotifyAsync(
        bool enable,
        PasteboardDataPolicy? policy = null,
        string pasteboardName = GeneralPasteboard,
        CancellationToken ct = default)
    {
        var req = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["command"] = XpcObject.String("AUTONOTIFY"),
            ["enable"] = XpcObject.Bool(enable),
            ["pasteboardName"] = XpcObject.String(pasteboardName),
            ["dataPolicy"] = policy.HasValue ? policy.Value.ToXpc() : XpcObject.Null()
        });
        await _xpc.SendObjectAsync(req, expectReply: false, ct).ConfigureAwait(false);
    }

    public async Task<PasteboardSnapshot> ReceivePushAsync(CancellationToken ct = default)
    {
        var push = await _xpc.ReceiveRootAsync(ct).ConfigureAwait(false);
        ThrowIfServiceError(push);
        return PasteboardSnapshot.Parse(push);
    }

    private static void AppendFileMetadataVariants(List<(string Uti, byte[] Bytes)> variants, string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return;
        string trimmed = Path.GetFileName(fileName.Trim());
        if (string.IsNullOrEmpty(trimmed)) return;
        byte[] utf8Name = Encoding.UTF8.GetBytes(trimmed);
        // Omit synthetic public.file-url and promised-file-content-type (inline data, not a lazy promise).
        variants.Add((PasteboardUtis.PromisedSuggestedFileName, utf8Name));
        variants.Add((PasteboardUtis.PromisedFileName, utf8Name));
        variants.Add((PasteboardUtis.Filename, utf8Name));
        variants.Add((PasteboardUtis.UrlName, utf8Name));
    }

    private async Task<PasteboardChangeId> SetItemVariantsAsync(
        IReadOnlyList<(string Uti, byte[] Bytes)> variants,
        string pasteboardName,
        CancellationToken ct,
        Action<long, long>? onProgress = null)
    {
        long totalBytes = 0;
        var types = new List<XpcObject>(variants.Count);
        var dataDict = new Dictionary<string, XpcObject>(variants.Count, StringComparer.Ordinal);
        foreach (var (uti, bytes) in variants)
        {
            if (dataDict.ContainsKey(uti)) continue;
            totalBytes += bytes.Length;
            types.Add(XpcObject.String(uti));
            dataDict[uti] = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
            {
                ["data"] = XpcObject.Data(bytes)
            });
        }

        var item = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["types"] = XpcObject.Array(types),
            ["data"] = XpcObject.Dict(dataDict)
        });

        var msg = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["command"] = XpcObject.String("SET"),
            ["pasteboardName"] = XpcObject.String(pasteboardName),
            ["items"] = XpcObject.Array([item]),
            ["sourceMetadata"] = XpcObject.Null()
        });

        int timeoutSeconds = Math.Clamp((int)(30 + totalBytes / (256 * 1024)), 30, 180);
        var reply = await SendReceiveLockedAsync(msg, TimeSpan.FromSeconds(timeoutSeconds), ct, onProgress: onProgress).ConfigureAwait(false);
        ThrowIfServiceError(reply);
        // Upstream _finish_set: the SET_REPLY carries the pasteboard metadata; its (nonce, changeCount)
        // identifies the change this SET caused.
        var meta = reply.Get("pasteboard")?.Get("metadata");
        long? cc = meta?.Get("changeCount")?.AsInt64();
        string? nonce = null;
        if (meta?.Get("nonce") is { } ncv)
        {
            nonce = ncv.AsString() ?? (ncv.AsData() is { } nb ? Convert.ToBase64String(nb) : null);
        }
        return new PasteboardChangeId(nonce, cc);
    }

    private static void ThrowIfServiceError(PlistValue reply)
    {
        if (reply.Get("error") is not { } err) return;
        string? desc = err.Get("userInfo")?.Get("NSLocalizedDescription")?.AsString()
            ?? err.Get("userInfo")?.Get("NSDebugDescription")?.AsString()
            ?? err.AsString();
        throw new CoreDeviceException($"Pasteboard error: {desc ?? err.Kind.ToString()}");
    }

    public void Dispose() => _xpc.Dispose();
    public ValueTask DisposeAsync() => _xpc.DisposeAsync();
}

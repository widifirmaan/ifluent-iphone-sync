using System.Text;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;

namespace IphoneFluent.Protocol.Tests;

public sealed class ClipboardEngineTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "IphoneFluentClipTests_" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void PasteboardUtis_ExtractsRichTextAndFilenames()
    {
        byte[] html = "<html><body><script>x=1</script><p>Hello &amp; <b>World</b></p></body></html>"u8.ToArray();
        string? htmlPlain = PasteboardUtis.TryRichBytesToPlainText(PasteboardUtis.Html, html);
        Assert.Equal("Hello & World", htmlPlain);

        byte[] rtf = @"{\rtf1\ansi{\fonttbl\f0 Arial;}Line1\par Line2}"u8.ToArray();
        string? rtfPlain = PasteboardUtis.TryRichBytesToPlainText(PasteboardUtis.Rtf, rtf);
        Assert.Equal("Line1\nLine2", rtfPlain);

        var snap = PasteboardSnapshot.Parse(PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["pasteboard"] = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
            {
                ["metadata"] = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
                {
                    ["changeCount"] = PlistValue.Integer(12)
                }),
                ["items"] = PlistValue.Array([
                    PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
                    {
                        ["types"] = PlistValue.Array([PlistValue.String("com.adobe.pdf"), PlistValue.String("public.file-url")]),
                        ["data"] = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
                        {
                            ["com.adobe.pdf"] = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
                            {
                                ["size"] = PlistValue.Integer(2048)
                            }),
                            ["public.file-url"] = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
                            {
                                ["data"] = PlistValue.Data("file:///clipboard/laporan%20final.pdf"u8.ToArray())
                            })
                        })
                    })
                ])
            })
        }));

        Assert.Equal(12, snap.ChangeCount);
        Assert.Single(snap.Items);
        Assert.Equal("laporan final.pdf", PasteboardUtis.ExtractItemFilename(snap.Items[0]));
        Assert.IsType<PasteboardPayload.Promised>(snap.Items[0].Data[0].Payload);
    }

    [Fact]
    public async Task ClipboardInboxWriter_WritesAtomicallySanitizesReservedNamesAndDedups()
    {
        var writer = new ClipboardInboxWriter(_tempDir);

        string p1 = await writer.WriteAtomicAsync("PDF1"u8.ToArray(), PasteboardUtis.Pdf, "CON.pdf");
        Assert.True(File.Exists(p1));
        Assert.StartsWith("_CON", Path.GetFileName(p1), StringComparison.OrdinalIgnoreCase);

        string p2 = await writer.WriteAtomicAsync("PDF2"u8.ToArray(), PasteboardUtis.Pdf, "doc?.pdf");
        string p3 = await writer.WriteAtomicAsync("PDF3"u8.ToArray(), PasteboardUtis.Pdf, "doc?.pdf");
        Assert.Equal("doc_.pdf", Path.GetFileName(p2));
        Assert.Equal("doc_-1.pdf", Path.GetFileName(p3));
        Assert.Empty(Directory.EnumerateFiles(writer.InboxDirectory, "*.part"));
    }

    [Fact]
    public async Task ImageTranscoder_ProducesValidPngTiffAndJpegVariants()
    {
        using var sw = new SoftwareBitmap(BitmapPixelFormat.Bgra8, 4, 4, BitmapAlphaMode.Premultiplied);
        using var ras = new InMemoryRandomAccessStream();
        var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, ras);
        enc.SetSoftwareBitmap(sw);
        await enc.FlushAsync();

        byte[] seedPng = new byte[ras.Size];
        ras.Seek(0);
        await ras.ReadAsync(seedPng.AsBuffer(), (uint)seedPng.Length, InputStreamOptions.None);

        var formats = await ImageTranscoder.TranscodeBytesToAppleFormatsAsync(seedPng);
        Assert.True(formats.PngBytes.Length > 8);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], formats.PngBytes[..4]);
        Assert.True(formats.TiffBytes.Length > 8);
        Assert.True(formats.JpegBytes.Length > 8);
        Assert.Equal([0xFF, 0xD8], formats.JpegBytes[..2]);
        Assert.Null(await ImageTranscoder.TryTranscodeToPngAsync("not-an-image"u8.ToArray()));
    }

    [Fact]
    public void FilesAppFinodeAndPhotosAsset_ExtractsRealFilenameAndSkipsInternalReferenceUtis()
    {
        // 1. Realistic NSKeyedArchiver bplist00 bookmark matching live iOS Files app output (DSC_8214.JPG)
        var bookmarkPlist = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["$version"] = PlistValue.Integer(100000),
            ["$archiver"] = PlistValue.String("NSKeyedArchiver"),
            ["$objects"] = PlistValue.Array([
                PlistValue.String("$null"),
                PlistValue.String("FI URL"),
                PlistValue.String("file:///private/var/mobile/Library/Mobile%20Documents/com~apple~CloudDocs/Downloads/DSC_8214.JPG"),
                PlistValue.String("file:///private/var/mobile/"),
                PlistValue.String("file:///"),
                PlistValue.String("FINode")
            ])
        });
        byte[] bookmarkBytes = PlistCodec.ToBinaryBytes(bookmarkPlist);
        Assert.True(PasteboardUtis.IsBookmarkPlistBytes(bookmarkBytes));
        Assert.Equal("DSC_8214.JPG", PasteboardUtis.TryExtractFilenameFromBookmarkBytes(bookmarkBytes));

        // Files app image item: FINode first, public.jpeg second
        var filesAppImage = new PasteboardItem(
            0,
            [PasteboardUtis.FinodeFile, PasteboardUtis.Jpeg],
            [
                new PasteboardEntry(PasteboardUtis.FinodeFile, new PasteboardPayload.Inline(bookmarkBytes)),
                new PasteboardEntry(PasteboardUtis.Jpeg, new PasteboardPayload.Promised(5_714_611))
            ]);
        Assert.Equal("DSC_8214.JPG", PasteboardUtis.ExtractItemFilename(filesAppImage));
        Assert.Equal(PasteboardUtis.Jpeg, ClipboardSyncEngine.FindPrimaryFileUti(filesAppImage, hasExplicitFilename: true));

        // Photos app item: PHAsset identifier string first, public.heic & public.jpeg next (no filename)
        var photosAppImage = new PasteboardItem(
            0,
            ["com.apple.photos.object-reference", PasteboardUtis.Heic, PasteboardUtis.Jpeg],
            [
                new PasteboardEntry("com.apple.photos.object-reference", new PasteboardPayload.Inline("5160B61C-DEC2-4C0F-A186-70D6DCA844EA/L0/001"u8.ToArray())),
                new PasteboardEntry(PasteboardUtis.Heic, new PasteboardPayload.Promised(2_400_000)),
                new PasteboardEntry(PasteboardUtis.Jpeg, new PasteboardPayload.Promised(1_900_000))
            ]);
        Assert.Null(ClipboardSyncEngine.FindPrimaryFileUti(photosAppImage, hasExplicitFilename: false));
        Assert.Equal(PasteboardUtis.Jpeg, ClipboardSyncEngine.FindBestImageUti(photosAppImage));

        // Files app PDF & ZIP items: FINode first, document/archive UTI second
        var filesPdf = new PasteboardItem(0, [PasteboardUtis.FinodeFile, PasteboardUtis.Pdf], []);
        Assert.Equal(PasteboardUtis.Pdf, ClipboardSyncEngine.FindPrimaryFileUti(filesPdf, hasExplicitFilename: true));

        var filesZip = new PasteboardItem(0, [PasteboardUtis.FinodeFile, PasteboardUtis.Zip], []);
        Assert.Equal(PasteboardUtis.Zip, ClipboardSyncEngine.FindPrimaryFileUti(filesZip, hasExplicitFilename: true));

        // Safari link with url-name must stay text/URL, never treated as a file
        var safariLink = new PasteboardItem(
            0,
            ["com.apple.WebKit.custom", PasteboardUtis.Url, PasteboardUtis.UrlName],
            [
                new PasteboardEntry(PasteboardUtis.Url, new PasteboardPayload.Inline("https://example.com"u8.ToArray())),
                new PasteboardEntry(PasteboardUtis.UrlName, new PasteboardPayload.Inline("Example Site"u8.ToArray()))
            ]);
        Assert.Null(PasteboardUtis.ExtractItemFilename(safariLink));
        Assert.Null(ClipboardSyncEngine.FindPrimaryFileUti(safariLink, hasExplicitFilename: false));
    }

    [Fact]
    public async Task PasteboardUtis_MapsDocumentsArchivesImagesAndSniffsMagicBytes()
    {
        Assert.Equal(".gz", PasteboardUtis.ExtensionForUti("org.gnu.gnu-zip-archive"));
        Assert.Equal(".7z", PasteboardUtis.ExtensionForUti("org.7-zip.7-zip-archive"));
        Assert.Equal(".rar", PasteboardUtis.ExtensionForUti("com.rarlab.rar-archive"));
        Assert.Equal("org.7-zip.7-zip-archive", PasteboardUtis.UtiForExtension(".7z"));
        Assert.Equal("org.openxmlformats.wordprocessingml.document", PasteboardUtis.UtiForExtension("docx"));
        Assert.Equal(PasteboardUtis.Zip, PasteboardUtis.UtiForExtension(".zip"));

        Assert.Equal(".png", PasteboardUtis.DetectExtensionFromMagicBytes([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]));
        Assert.Equal(".jpg", PasteboardUtis.DetectExtensionFromMagicBytes([0xFF, 0xD8, 0xFF, 0xE0]));
        Assert.Equal(".pdf", PasteboardUtis.DetectExtensionFromMagicBytes("%PDF-1.7\n"u8));
        Assert.Equal(".zip", PasteboardUtis.DetectExtensionFromMagicBytes([0x50, 0x4B, 0x03, 0x04]));
        Assert.Equal(".7z", PasteboardUtis.DetectExtensionFromMagicBytes([0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]));

        // Unsupported PC file extensions zip into a readable archive with the original entry name.
        byte[] original = Encoding.UTF8.GetBytes("payload-for-unknown-extension");
        byte[] zipped = ClipboardSyncEngine.ZipSingleFile("notes.xyz", original);
        using (var zip = new System.IO.Compression.ZipArchive(new MemoryStream(zipped), System.IO.Compression.ZipArchiveMode.Read))
        {
            Assert.Single(zip.Entries);
            Assert.Equal("notes.xyz", zip.Entries[0].FullName);
            using var es = zip.Entries[0].Open();
            using var ms = new MemoryStream();
            es.CopyTo(ms);
            Assert.Equal(original, ms.ToArray());
        }
        Assert.Equal(".rar", PasteboardUtis.DetectExtensionFromMagicBytes([0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01]));
        Assert.Equal(".heic", PasteboardUtis.DetectExtensionFromMagicBytes([0x00, 0x00, 0x00, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'h', (byte)'e', (byte)'i', (byte)'c']));

        // Unknown UTI without explicit filename gets sniffed extension instead of .bin
        var writer = new ClipboardInboxWriter(_tempDir);
        string pngOut = await writer.WriteAtomicAsync([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00], "public.data", null);
        Assert.Equal(".png", Path.GetExtension(pngOut));

        string zipOut = await writer.WriteAtomicAsync([0x50, 0x4B, 0x03, 0x04, 0x14, 0x00], "com.unknown.app.blob", null);
        Assert.Equal(".zip", Path.GetExtension(zipOut));

        // bplist URL array + UTF-16 BOM + RTF unicode decoding
        byte[] urlPlist = PlistCodec.ToBinaryBytes(PlistValue.Array([PlistValue.String("https://openai.com"), PlistValue.String(string.Empty)]));
        Assert.Equal("https://openai.com", PasteboardUtis.TryRichBytesToPlainText(PasteboardUtis.Url, urlPlist));

        byte[] utf16Le = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("Halo Dunia")];
        Assert.Equal("Halo Dunia", PasteboardUtis.DecodeTextBytes(PasteboardUtis.Utf16ExternalPlainText, utf16Le));

        byte[] rtfUnicode = Encoding.UTF8.GetBytes(@"{\rtf1\ansi\u233?clair}");
        Assert.Equal("éclair", PasteboardUtis.TryRichBytesToPlainText(PasteboardUtis.Rtf, rtfUnicode));

        byte[] rtfColorsAndQuotes = Encoding.UTF8.GetBytes(
            @"{\rtf1\ansi{\colortbl;\red255\green0\blue0;}{\*\generator TestEngine;}{\listtable\list\listid1}\'93Halo\'94 & \'92Ok}");
        Assert.Equal("“Halo” & ’Ok", PasteboardUtis.TryRichBytesToPlainText(PasteboardUtis.Rtf, rtfColorsAndQuotes));
    }

    [Fact]
    public async Task PasteboardServiceClient_SetImageFileAndKeepalive_PreservesFilenameMetadataAndReturnsChangeCount()
    {
        var (changeCount, types, suggested, filename, urlName) = await CaptureLoopbackSetAsync(async client =>
        {
            Assert.True(await client.PingKeepaliveAsync(TimeSpan.FromSeconds(2)));
            return await client.SetImageFileAsync([0xFF, 0xD8, 0xFF], PasteboardUtis.Jpeg, "liburan-bali.jpg");
        });

        Assert.Equal(88L, changeCount);
        Assert.NotNull(types);
        Assert.Equal(PasteboardUtis.Jpeg, types![0]);
        Assert.DoesNotContain(PasteboardUtis.Tiff, types);
        Assert.DoesNotContain(PasteboardUtis.FileUrl, types);
        Assert.DoesNotContain(PasteboardUtis.PromisedFileContentType, types);
        Assert.Contains(PasteboardUtis.PlainData, types);
        Assert.Contains(PasteboardUtis.PromisedSuggestedFileName, types);
        Assert.Contains(PasteboardUtis.PromisedFileName, types);
        Assert.Contains(PasteboardUtis.UrlName, types);
        Assert.Equal("liburan-bali.jpg", suggested);
        Assert.Equal("liburan-bali.jpg", filename);
        Assert.Equal("liburan-bali.jpg", urlName);
    }

    [Theory]
    [InlineData("laporan-ku.docx", "org.openxmlformats.wordprocessingml.document")]
    [InlineData("rekap.xls", "com.microsoft.excel.xls")]
    [InlineData("arsip-data.zip", PasteboardUtis.Zip)]
    [InlineData("dokumen-resmi.pdf", PasteboardUtis.Pdf)]
    public async Task PasteboardServiceClient_SetFileAsync_PreservesFilenameAndOmitsSyntheticFileUrl(string fileName, string expectedUti)
    {
        byte[] sampleBytes = [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00];
        var (changeCount, types, suggested, filename, urlName) = await CaptureLoopbackSetAsync(
            client => client.SetFileAsync(sampleBytes, PasteboardUtis.UtiForExtension(Path.GetExtension(fileName)), fileName));

        Assert.Equal(88L, changeCount);
        Assert.NotNull(types);
        Assert.Equal(expectedUti, types![0]);
        Assert.DoesNotContain(PasteboardUtis.FileUrl, types);
        Assert.DoesNotContain(PasteboardUtis.PromisedFileContentType, types);
        Assert.Contains(PasteboardUtis.PlainData, types);
        Assert.Contains(PasteboardUtis.PromisedSuggestedFileName, types);
        Assert.Contains(PasteboardUtis.PromisedFileName, types);
        Assert.Contains(PasteboardUtis.UrlName, types);
        Assert.Equal(fileName, suggested);
        Assert.Equal(fileName, filename);
        Assert.Equal(fileName, urlName);
    }

    [Fact]
    public async Task PasteboardServiceClient_LargeFile_OmitsDuplicatePlainDataAndReportsUploadProgress()
    {
        byte[] largePdf = new byte[PasteboardServiceClient.PlainDataFallbackMaxBytes + 512 * 1024];
        "%PDF-1.7"u8.CopyTo(largePdf);
        var reports = new List<(long Done, long Total)>();

        var (changeCount, types, suggested, _, _) = await CaptureLoopbackSetAsync(
            client => client.SetFileAsync(
                largePdf,
                PasteboardUtis.Pdf,
                "huge-report.pdf",
                onProgress: (done, total) => reports.Add((done, total))));

        Assert.Equal(88L, changeCount);
        Assert.NotNull(types);
        Assert.Equal(PasteboardUtis.Pdf, types![0]);
        Assert.DoesNotContain(PasteboardUtis.PlainData, types);
        Assert.Equal("huge-report.pdf", suggested);
        Assert.True(reports.Count >= 3);
        Assert.Equal(0, reports[0].Done);
        Assert.True(reports[^1].Done == reports[^1].Total && reports[^1].Total >= largePdf.Length);
    }

    [Fact]
    public async Task ClipboardInboxWriter_EnforcesTotalQuotaEvictingOldestFiles()
    {
        var writer = new ClipboardInboxWriter(_tempDir, maxTotalBytes: 25);
        string p1 = await writer.WriteAtomicAsync(new byte[12], PasteboardUtis.PlainData, "first.bin");
        File.SetLastWriteTimeUtc(p1, DateTime.UtcNow.AddMinutes(-10));
        string p2 = await writer.WriteAtomicAsync(new byte[12], PasteboardUtis.PlainData, "second.bin");
        File.SetLastWriteTimeUtc(p2, DateTime.UtcNow.AddMinutes(-5));
        string p3 = await writer.WriteAtomicAsync(new byte[12], PasteboardUtis.PlainData, "third.bin");

        Assert.False(File.Exists(p1));
        Assert.True(File.Exists(p2));
        Assert.True(File.Exists(p3));
    }

    [Fact]
    public void WindowsClipboardBridge_SequenceNumberSuppressionAndHttpWebLinkDetection()
    {
        uint seq = 10;
        var bridge = new WindowsClipboardBridge(_ => Task.CompletedTask, () => seq);

        // Failed write (seq unchanged) must NOT suppress the user's current clipboard sequence.
        uint failedBefore = bridge.BeginSelfWrite();
        bridge.EndSelfWrite(failedBefore);
        Assert.False(bridge.IsSuppressedSelfEvent());

        uint okBefore = bridge.BeginSelfWrite();
        Assert.True(bridge.IsSuppressedSelfEvent());
        seq = 11;
        bridge.EndSelfWrite(okBefore);

        Assert.True(bridge.IsSuppressedSelfEvent());
        seq = 12; // Immediate user copy right after iPhone sync!
        Assert.False(bridge.IsSuppressedSelfEvent());

        Assert.True(WindowsClipboardBridge.TryNormalizeHttpWebLink("  https://example.com/path?a=1 ", out string url));
        Assert.Equal("https://example.com/path?a=1", url);
        Assert.False(WindowsClipboardBridge.TryNormalizeHttpWebLink("lihat https://example.com", out _));
        Assert.False(WindowsClipboardBridge.TryNormalizeHttpWebLink("ftp://example.com/file", out _));

        Assert.True(ImageTranscoder.IsPngSignature([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00]));
        Assert.False(ImageTranscoder.IsPngSignature([0xFF, 0xD8, 0xFF, 0xE0]));
    }

    [Fact]
    public void ClipboardSyncEngine_AddHistory_StripsLargeRawPayloadAndInsertsBeforeItemSynced()
    {
        var bridge = new WindowsClipboardBridge(_ => Task.CompletedTask);
        var inbox = new ClipboardInboxWriter(_tempDir);
        var engine = new ClipboardSyncEngine(bridge, inbox);

        int countWhenEventFired = -1;
        int eventPayloadLen = -1;
        engine.ItemSynced += e =>
        {
            countWhenEventFired = engine.History.Count;
            eventPayloadLen = e.RawPayload.Length;
        };

        var bigEntry = new ClipboardHistoryEntry(
            Guid.NewGuid(),
            ClipboardOrigin.Pc,
            ClipboardContentKind.Image,
            "large-shot.png",
            "512.0 KB",
            new byte[512 * 1024],
            null,
            PasteboardUtis.Png,
            DateTimeOffset.UtcNow);
        engine.AddHistory(bigEntry);

        Assert.Equal(1, countWhenEventFired);
        // The event carries the stored (trimmed) entry so subscribers cannot keep MBs alive.
        Assert.Equal(0, eventPayloadLen);
        Assert.Empty(engine.History[0].RawPayload);
    }

    [Fact]
    public async Task ClipboardSyncEngine_UnresolvedPromisedSnapshotDoesNotAdvanceChangeCount_AndCancelledPushExitsCleanly()
    {
        var bridge = new WindowsClipboardBridge(_ => Task.CompletedTask);
        var inbox = new ClipboardInboxWriter(_tempDir);
        await using var engine = new ClipboardSyncEngine(bridge, inbox);

        // Promised PDF snapshot when unresolved (not attached) must NOT mark ChangeCount 77 as seen.
        var promisedPdf = new PasteboardSnapshot(
            "general",
            77,
            [
                new PasteboardItem(
                    0,
                    [PasteboardUtis.Pdf],
                    [new PasteboardEntry(PasteboardUtis.Pdf, new PasteboardPayload.Promised(4096))])
            ]);
        await engine.ProcessIncomingIphoneSnapshotAsync(promisedPdf, CancellationToken.None);
        Assert.Null(engine.LastSeenChangeCount);

        // Empty snapshot is a handled no-op and must advance ChangeCount so it is not re-pulled forever.
        var emptySnap = new PasteboardSnapshot("general", 79, []);
        await engine.ProcessIncomingIphoneSnapshotAsync(emptySnap, CancellationToken.None);
        Assert.Equal(79L, engine.LastSeenChangeCount);

        // Exercise PushCurrentPcClipboardToIphoneAsync cancellation path cleanly when detached.
        using var cancelledCts = new CancellationTokenSource();
        cancelledCts.Cancel();
        await engine.PushCurrentPcClipboardToIphoneAsync(cancelledCts.Token);
    }

    private static async Task<(long? ChangeCount, List<string>? Types, string? Suggested, string? Filename, string? UrlName)> CaptureLoopbackSetAsync(
        Func<PasteboardServiceClient, Task<long?>> sendAction)
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            List<string>? capturedTypes = null;
            string? capturedSuggested = null;
            string? capturedFilename = null;
            string? capturedUrlName = null;

            Task serverTask = Task.Run(async () =>
            {
                using var srv = await listener.AcceptTcpClientAsync();
                using var ns = srv.GetStream();

                byte[] preface = new byte[AppleProtocol.RemoteXpc.Http2Codec.ClientPreface.Length];
                await ns.ReadExactlyAsync(preface);
                await ns.WriteAsync(AppleProtocol.RemoteXpc.Http2Codec.SerializeSettings([]));
                await ns.FlushAsync();

                var recvBuf = new List<byte>();
                var ch1Buf = new List<byte>();
                byte[] scratch = new byte[65536];
                DateTime deadline = DateTime.UtcNow.AddSeconds(10);

                while (DateTime.UtcNow < deadline)
                {
                    int n = await ns.ReadAsync(scratch);
                    if (n == 0) break;
                    recvBuf.AddRange(scratch.AsSpan(0, n));

                    while (AppleProtocol.RemoteXpc.Http2Codec.TryParseFrame(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(recvBuf), out var frame, out int consumed))
                    {
                        recvBuf.RemoveRange(0, consumed);
                        if (frame is AppleProtocol.RemoteXpc.Http2Frame.PingFrame pf && (pf.Flags & 0x01) == 0)
                        {
                            await ns.WriteAsync(AppleProtocol.RemoteXpc.Http2Codec.SerializePing(pf.OpaqueData, flags: 0x01));
                            await ns.FlushAsync();
                        }
                        else if (frame is AppleProtocol.RemoteXpc.Http2Frame.DataFrame df && df.StreamId == 1)
                        {
                            if (df.Payload.Length > 0)
                            {
                                uint len = (uint)df.Payload.Length;
                                await ns.WriteAsync(AppleProtocol.RemoteXpc.Http2Codec.SerializeWindowUpdate(0, len));
                                await ns.WriteAsync(AppleProtocol.RemoteXpc.Http2Codec.SerializeWindowUpdate(df.StreamId, len));
                                await ns.FlushAsync();
                            }
                            ch1Buf.AddRange(df.Payload);
                            while (AppleProtocol.RemoteXpc.XpcMessage.TryDecode(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(ch1Buf), out var xpcMsg, out int xConsumed))
                            {
                                ch1Buf.RemoveRange(0, xConsumed);
                                string? cmd = xpcMsg?.Body?.ToPlist().Get("command")?.AsString();
                                if (cmd == "SET")
                                {
                                    var item = xpcMsg!.Body!.ToPlist().Get("items")?.AsArray()?[0];
                                    capturedTypes = item?.Get("types")?.AsArray()?.Select(v => v.AsString()!).ToList();
                                    var data = item?.Get("data");
                                    if (data?.Get(PasteboardUtis.PromisedSuggestedFileName)?.Get("data")?.AsData() is { } sn)
                                        capturedSuggested = Encoding.UTF8.GetString(sn);
                                    if (data?.Get(PasteboardUtis.Filename)?.Get("data")?.AsData() is { } fn)
                                        capturedFilename = Encoding.UTF8.GetString(fn);
                                    if (data?.Get(PasteboardUtis.UrlName)?.Get("data")?.AsData() is { } un)
                                        capturedUrlName = Encoding.UTF8.GetString(un);

                                    var replyObj = AppleProtocol.RemoteXpc.XpcObject.Dict(new(StringComparer.Ordinal)
                                    {
                                        ["command"] = AppleProtocol.RemoteXpc.XpcObject.String("SET_REPLY"),
                                        ["pasteboard"] = AppleProtocol.RemoteXpc.XpcObject.Dict(new(StringComparer.Ordinal)
                                        {
                                            ["metadata"] = AppleProtocol.RemoteXpc.XpcObject.Dict(new(StringComparer.Ordinal)
                                            {
                                                ["pasteboardName"] = AppleProtocol.RemoteXpc.XpcObject.String("general"),
                                                ["changeCount"] = AppleProtocol.RemoteXpc.XpcObject.Int64(88)
                                            })
                                        })
                                    });
                                    byte[] replyBytes = new AppleProtocol.RemoteXpc.XpcMessage(
                                        AppleProtocol.RemoteXpc.XpcFlags.DataFlag | AppleProtocol.RemoteXpc.XpcFlags.AlwaysSet,
                                        xpcMsg.MessageId,
                                        replyObj).Encode();
                                    await ns.WriteAsync(AppleProtocol.RemoteXpc.Http2Codec.SerializeData(
                                        AppleProtocol.RemoteXpc.RemoteXpcClient.ReplyChannel,
                                        replyBytes,
                                        endStream: false));
                                    await ns.FlushAsync();
                                    // Keep the server socket open until the client finishes reading SET_REPLY and closes.
                                    try
                                    {
                                        while (DateTime.UtcNow < deadline && await ns.ReadAsync(scratch) > 0) { }
                                    }
                                    catch
                                    {
                                    }
                                    return;
                                }
                            }
                        }
                    }
                }
            });

            long? newChangeCount;
            using (var cli = new System.Net.Sockets.TcpClient())
            {
                await cli.ConnectAsync(System.Net.IPAddress.Loopback, port);
                await using var client = await PasteboardServiceClient.CreateAsync(cli.GetStream());
                newChangeCount = await sendAction(client);
            }
            await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
            return (newChangeCount, capturedTypes, capturedSuggested, capturedFilename, capturedUrlName);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task ClipboardSyncEngine_ResetStateAsync_ClearsInboxFilesAndDetachesCleanly()
    {
        var bridge = new WindowsClipboardBridge(_ => Task.CompletedTask);
        bool eventFiredAfterStop = false;
        bridge.LocalClipboardChanged += () => eventFiredAfterStop = true;

        // Stopping without UI dispatch must preserve existing LocalClipboardChanged subscribers across reconnects,
        // and a late capture after stop must return null instead of reopening the clipboard.
        bridge.StopWatchingImmediateNoDispatch();
        Assert.False(eventFiredAfterStop);
        Assert.Null(await bridge.CaptureCurrentAsync());

        var inbox = new ClipboardInboxWriter(_tempDir);
        string dummyFile = Path.Combine(inbox.InboxDirectory, "test-foto.png");
        await File.WriteAllTextAsync(dummyFile, "img");
        Assert.True(File.Exists(dummyFile));

        var engine = new ClipboardSyncEngine(bridge, inbox);
        await engine.ResetStateAsync(allowUiDispatch: false);

        Assert.False(File.Exists(dummyFile));
        Assert.Empty(engine.History);
    }

    [Fact]
    public async Task ClipboardSyncEngine_PushLoop_AutoRefreshesStaleRsdPortAndRecoversFromTcpReset()
    {
        // End-to-end loopback CDTunnel + UserspaceIpv6TunnelStack + RSD + PasteboardService:
        // 1) Initial attach connects push & rpc on port 55755
        // 2) Simulated iPhone pasteboardservice crashes/restarts: sends RST on 55755 and moves RSD port -> 55756
        // 3) ClipboardSyncEngine auto-heals via RefreshRsdAsync without killing listener or dropping item!
        var tcpListener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        tcpListener.Start();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        int listenerPort = ((System.Net.IPEndPoint)tcpListener.LocalEndpoint).Port;

        byte[] hostIp = System.Net.IPAddress.Parse("fd00::1").GetAddressBytes();
        byte[] peerIp = System.Net.IPAddress.Parse("fd00::2").GetAddressBytes();
        const ushort rsdPort = 58783;
        int currentPastePort = 55755;
        int pushResetSent = 0;
        long receivedRecoveredChange = 0;
        var recoveredTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task serverTask = Task.Run(async () =>
        {
            using var srvTcp = await tcpListener.AcceptTcpClientAsync(cts.Token);
            using var ns = srvTcp.GetStream();
            byte[] magicHdr = new byte[10];
            await ns.ReadExactlyAsync(magicHdr, cts.Token);
            int reqLen = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(magicHdr.AsSpan(8, 2));
            await ns.ReadExactlyAsync(new byte[reqLen], cts.Token);

            byte[] hsJson = Encoding.UTF8.GetBytes("""
            {"serverAddress":"fd00::2","serverRSDPort":58783,"clientParameters":{"address":"fd00::1","netmask":"ffff:ffff::","mtu":1500}}
            """.Trim());
            byte[] hsFrame = new byte[10 + hsJson.Length];
            "CDTunnel"u8.CopyTo(hsFrame);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(hsFrame.AsSpan(8, 2), (ushort)hsJson.Length);
            hsJson.CopyTo(hsFrame, 10);
            await ns.WriteAsync(hsFrame, cts.Token);
            await ns.FlushAsync(cts.Token);

            var sendLock = new SemaphoreSlim(1, 1);
            async Task SendTcpToClientAsync(ushort srcPort, ushort dstPort, uint seq, uint ack, AppleProtocol.Tunnel.TcpHeaderFlags flags, byte[] payload)
            {
                byte[] pkt = AppleProtocol.Tunnel.TunnelPacketCodec.BuildIpv6TcpPacket(
                    peerIp, hostIp, srcPort, dstPort, seq, ack, flags, 65535, payload);
                await sendLock.WaitAsync(cts.Token);
                try { await ns.WriteAsync(pkt, cts.Token); await ns.FlushAsync(cts.Token); }
                finally { sendLock.Release(); }
            }

            // Track lightweight per-connection server seq/ack state
            var states = new System.Collections.Concurrent.ConcurrentDictionary<(ushort Src, ushort Dst), (uint Seq, uint Ack, List<byte> Buf, List<byte> Ch1, bool Handshaken, bool IsPush, bool Closed)>();

            while (!cts.IsCancellationRequested)
            {
                byte[] ipHdr = new byte[40];
                try { await ns.ReadExactlyAsync(ipHdr, cts.Token); }
                catch { break; }
                ushort payLen = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(ipHdr.AsSpan(4, 2));
                byte[] pkt = new byte[40 + payLen];
                ipHdr.CopyTo(pkt, 0);
                if (payLen > 0) await ns.ReadExactlyAsync(pkt.AsMemory(40, payLen), cts.Token);

                if (!AppleProtocol.Tunnel.TunnelPacketCodec.TryParseIpv6(pkt, out var v6) ||
                    v6.NextHeader != AppleProtocol.Tunnel.TunnelPacketCodec.ProtoTcp ||
                    !AppleProtocol.Tunnel.TunnelPacketCodec.TryParseTcp(v6.Payload, out var tcp))
                {
                    continue;
                }

                var key = (tcp.DestinationPort, tcp.SourcePort);
                if ((tcp.Flags & AppleProtocol.Tunnel.TcpHeaderFlags.Syn) != 0)
                {
                    int livePaste = Volatile.Read(ref currentPastePort);
                    if (tcp.DestinationPort != rsdPort && tcp.DestinationPort != livePaste)
                    {
                        // Stale port: reject with immediate TCP RST!
                        await SendTcpToClientAsync(tcp.DestinationPort, tcp.SourcePort, 1, tcp.SequenceNumber + 1,
                            AppleProtocol.Tunnel.TcpHeaderFlags.Rst | AppleProtocol.Tunnel.TcpHeaderFlags.Ack, []);
                        continue;
                    }
                    uint srvIsn = 9000;
                    states[key] = (srvIsn + 1, tcp.SequenceNumber + 1, [], [], false, false, false);
                    await SendTcpToClientAsync(tcp.DestinationPort, tcp.SourcePort, srvIsn, tcp.SequenceNumber + 1,
                        AppleProtocol.Tunnel.TcpHeaderFlags.Syn | AppleProtocol.Tunnel.TcpHeaderFlags.Ack, []);
                    continue;
                }

                if ((tcp.Flags & AppleProtocol.Tunnel.TcpHeaderFlags.Fin) != 0 || (tcp.Flags & AppleProtocol.Tunnel.TcpHeaderFlags.Rst) != 0)
                {
                    states.TryRemove(key, out _);
                    continue;
                }

                if (tcp.Payload.Length == 0 || !states.TryGetValue(key, out var st) || st.Closed) continue;
                st.Ack += (uint)tcp.Payload.Length;
                st.Buf.AddRange(tcp.Payload.ToArray());

                if (!st.Handshaken && st.Buf.Count >= 24 && Encoding.ASCII.GetString(st.Buf.Take(24).ToArray()).StartsWith("PRI * HTTP/2.0", StringComparison.Ordinal))
                {
                    st.Buf.RemoveRange(0, 24);
                    st.Handshaken = true;
                    byte[] settings = AppleProtocol.RemoteXpc.Http2Codec.SerializeSettings([]);
                    await SendTcpToClientAsync(key.DestinationPort, key.SourcePort, st.Seq, st.Ack,
                        AppleProtocol.Tunnel.TcpHeaderFlags.Ack | AppleProtocol.Tunnel.TcpHeaderFlags.Psh, settings);
                    st.Seq += (uint)settings.Length;
                }

                while (AppleProtocol.RemoteXpc.Http2Codec.TryParseFrame(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(st.Buf), out var frame, out int consumed))
                {
                    st.Buf.RemoveRange(0, consumed);
                    if (frame is AppleProtocol.RemoteXpc.Http2Frame.PingFrame pf && (pf.Flags & 0x01) == 0)
                    {
                        byte[] ackPing = AppleProtocol.RemoteXpc.Http2Codec.SerializePing(pf.OpaqueData, 0x01);
                        await SendTcpToClientAsync(key.DestinationPort, key.SourcePort, st.Seq, st.Ack,
                            AppleProtocol.Tunnel.TcpHeaderFlags.Ack | AppleProtocol.Tunnel.TcpHeaderFlags.Psh, ackPing);
                        st.Seq += (uint)ackPing.Length;
                    }
                    else if (frame is AppleProtocol.RemoteXpc.Http2Frame.DataFrame df && df.StreamId == 1)
                    {
                        st.Ch1.AddRange(df.Payload);
                        while (AppleProtocol.RemoteXpc.XpcMessage.TryDecode(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(st.Ch1), out var xm, out int xc))
                        {
                            st.Ch1.RemoveRange(0, xc);
                            var pl = xm?.Body?.ToPlist();
                            if (xm is null || pl is null || pl.Kind != PlistKind.Dictionary || pl.DictValue!.Count == 0) continue;

                            if (key.DestinationPort == rsdPort && string.Equals(pl.Get("MessageType")?.AsString(), "Handshake", StringComparison.Ordinal))
                            {
                                var rsdReply = AppleProtocol.RemoteXpc.XpcObject.Dict(new(StringComparer.Ordinal)
                                {
                                    ["MessageType"] = AppleProtocol.RemoteXpc.XpcObject.String("Handshake"),
                                    ["UUID"] = AppleProtocol.RemoteXpc.XpcObject.String("MOCK-RSD"),
                                    ["MessagingProtocolVersion"] = AppleProtocol.RemoteXpc.XpcObject.Int64(7),
                                    ["Services"] = AppleProtocol.RemoteXpc.XpcObject.Dict(new(StringComparer.Ordinal)
                                    {
                                        [PasteboardServiceClient.RsdServiceName] = AppleProtocol.RemoteXpc.XpcObject.Dict(new(StringComparer.Ordinal)
                                        {
                                            ["Port"] = AppleProtocol.RemoteXpc.XpcObject.String(Volatile.Read(ref currentPastePort).ToString())
                                        })
                                    })
                                });
                                byte[] rBytes = new AppleProtocol.RemoteXpc.XpcMessage(
                                    AppleProtocol.RemoteXpc.XpcFlags.DataFlag | AppleProtocol.RemoteXpc.XpcFlags.AlwaysSet, 1, rsdReply).Encode();
                                byte[] fBytes = AppleProtocol.RemoteXpc.Http2Codec.SerializeData(1, rBytes, false);
                                await SendTcpToClientAsync(key.DestinationPort, key.SourcePort, st.Seq, st.Ack,
                                    AppleProtocol.Tunnel.TcpHeaderFlags.Ack | AppleProtocol.Tunnel.TcpHeaderFlags.Psh, fBytes);
                                st.Seq += (uint)fBytes.Length;
                                continue;
                            }

                            string? cmd = pl.Get("command")?.AsString();
                            if (cmd == "AUTONOTIFY")
                            {
                                st.IsPush = true;
                                if (key.DestinationPort == 55755 && Interlocked.CompareExchange(ref pushResetSent, 1, 0) == 0)
                                {
                                    // Rotate pasteboardservice onto port 55756 and reset the initial push stream!
                                    Volatile.Write(ref currentPastePort, 55756);
                                    st.Closed = true;
                                    _ = Task.Run(async () =>
                                    {
                                        await Task.Delay(80);
                                        await SendTcpToClientAsync(key.DestinationPort, key.SourcePort, st.Seq, st.Ack,
                                            AppleProtocol.Tunnel.TcpHeaderFlags.Rst | AppleProtocol.Tunnel.TcpHeaderFlags.Ack, []);
                                    });
                                }
                                else if (key.DestinationPort == 55756)
                                {
                                    // Emit a real clipboard push on the recovered new port!
                                    var pushObj = BuildMockTextSnapshotXpc(changeCount: 202, text: "Recovered After Reset");
                                    byte[] pBytes = new AppleProtocol.RemoteXpc.XpcMessage(
                                        AppleProtocol.RemoteXpc.XpcFlags.DataFlag | AppleProtocol.RemoteXpc.XpcFlags.AlwaysSet, 1, pushObj).Encode();
                                    byte[] fBytes = AppleProtocol.RemoteXpc.Http2Codec.SerializeData(1, pBytes, false);
                                    await SendTcpToClientAsync(key.DestinationPort, key.SourcePort, st.Seq, st.Ack,
                                        AppleProtocol.Tunnel.TcpHeaderFlags.Ack | AppleProtocol.Tunnel.TcpHeaderFlags.Psh, fBytes);
                                    st.Seq += (uint)fBytes.Length;
                                }
                            }
                            else if (cmd == "PULL")
                            {
                                long cc = key.DestinationPort == 55756 ? 202 : 201;
                                var pullObj = BuildMockTextSnapshotXpc(cc, cc == 202 ? "Recovered After Reset" : "Initial Clip");
                                byte[] rBytes = new AppleProtocol.RemoteXpc.XpcMessage(
                                    AppleProtocol.RemoteXpc.XpcFlags.DataFlag | AppleProtocol.RemoteXpc.XpcFlags.AlwaysSet, xm.MessageId, pullObj).Encode();
                                byte[] fBytes = AppleProtocol.RemoteXpc.Http2Codec.SerializeData(AppleProtocol.RemoteXpc.RemoteXpcClient.ReplyChannel, rBytes, false);
                                await SendTcpToClientAsync(key.DestinationPort, key.SourcePort, st.Seq, st.Ack,
                                    AppleProtocol.Tunnel.TcpHeaderFlags.Ack | AppleProtocol.Tunnel.TcpHeaderFlags.Psh, fBytes);
                                st.Seq += (uint)fBytes.Length;
                            }
                        }
                    }
                }
                states[key] = st;
            }
        });

        try
        {
            using var cliTcp = new System.Net.Sockets.TcpClient();
            await cliTcp.ConnectAsync(System.Net.IPAddress.Loopback, listenerPort, cts.Token);
            var cdTunnel = await AppleProtocol.Tunnel.CdTunnel.HandshakeAsync(cliTcp.GetStream(), cts.Token);
            await using var stack = new AppleProtocol.Tunnel.UserspaceIpv6TunnelStack(cdTunnel);
            await using var rsdStream = await stack.OpenTcpStreamAsync(rsdPort, cts.Token);
            var rsd = await AppleProtocol.RemoteXpc.RsdHandshake.PerformAsync(rsdStream, cts.Token);

            var devInfo = new AppleProtocol.ConnectedDeviceInfo("TEST-UDID", "MockPhone", "iPhone15,5", "", 0,
                AppleProtocol.ConnectionTransportKind.Wifi, "127.0.0.1", true);
            await using var session = new AppleProtocol.IphoneSession(devInfo, stack, rsd);

            var syncedTitles = new List<string>();
            var warnings = new List<string>();
            var bridge = new WindowsClipboardBridge(_ => Task.CompletedTask);
            var inbox = new ClipboardInboxWriter(_tempDir);
            await using var engine = new ClipboardSyncEngine(bridge, inbox);
            engine.SyncWarning += w => warnings.Add(w);
            engine.ItemSynced += entry =>
            {
                syncedTitles.Add(entry.Title);
                if (entry.Title.Contains("Recovered After Reset", StringComparison.Ordinal))
                {
                    Interlocked.Exchange(ref receivedRecoveredChange, 1);
                    recoveredTcs.TrySetResult(entry.Title);
                }
            };

            await engine.AttachAsync(session, cts.Token);
            string got = await recoveredTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Contains("Recovered After Reset", got);
            Assert.Equal(1, Interlocked.Read(ref receivedRecoveredChange));
            Assert.Empty(warnings); // Silent self-heal on 1st RST without noisy warning!
            Assert.Equal(55756, session.Rsd.GetRequiredService(PasteboardServiceClient.RsdServiceName).Port);

            // Pulled iPhone item hash is remembered so Ctrl+V never re-uploads it back to iPhone.
            string recoveredHash = LoopGuard.ComputePayloadHash(Encoding.UTF8.GetBytes("Recovered After Reset"), "text");
            Assert.Equal(recoveredHash, engine.LastSyncedFromIphoneHash);
            Assert.True(engine.ShouldSkipDuplicatePush(recoveredHash));
            Assert.False(engine.ShouldSkipDuplicatePush(LoopGuard.ComputePayloadHash("unrelated local text"u8, "text")));
        }
        finally
        {
            cts.Cancel();
            tcpListener.Stop();
            try { await serverTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
    }

    private static AppleProtocol.RemoteXpc.XpcObject BuildMockTextSnapshotXpc(long changeCount, string text) =>
        AppleProtocol.RemoteXpc.XpcObject.Dict(new(StringComparer.Ordinal)
        {
            ["command"] = AppleProtocol.RemoteXpc.XpcObject.String("PUSH"),
            ["pasteboard"] = AppleProtocol.RemoteXpc.XpcObject.Dict(new(StringComparer.Ordinal)
            {
                ["metadata"] = AppleProtocol.RemoteXpc.XpcObject.Dict(new(StringComparer.Ordinal)
                {
                    ["pasteboardName"] = AppleProtocol.RemoteXpc.XpcObject.String("general"),
                    ["changeCount"] = AppleProtocol.RemoteXpc.XpcObject.Int64(changeCount)
                }),
                ["items"] = AppleProtocol.RemoteXpc.XpcObject.Array([
                    AppleProtocol.RemoteXpc.XpcObject.Dict(new(StringComparer.Ordinal)
                    {
                        ["types"] = AppleProtocol.RemoteXpc.XpcObject.Array([
                            AppleProtocol.RemoteXpc.XpcObject.String(PasteboardUtis.Utf8PlainText)
                        ]),
                        ["data"] = AppleProtocol.RemoteXpc.XpcObject.Dict(new(StringComparer.Ordinal)
                        {
                            [PasteboardUtis.Utf8PlainText] = AppleProtocol.RemoteXpc.XpcObject.Dict(new(StringComparer.Ordinal)
                            {
                                ["data"] = AppleProtocol.RemoteXpc.XpcObject.Data(Encoding.UTF8.GetBytes(text))
                            })
                        })
                    })
                ])
            })
        });

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}

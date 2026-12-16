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
        Assert.Equal(PasteboardUtis.PkwareZip, PasteboardUtis.UtiForExtension(".zip"));

        Assert.Equal(".png", PasteboardUtis.DetectExtensionFromMagicBytes([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]));
        Assert.Equal(".jpg", PasteboardUtis.DetectExtensionFromMagicBytes([0xFF, 0xD8, 0xFF, 0xE0]));
        Assert.Equal(".pdf", PasteboardUtis.DetectExtensionFromMagicBytes("%PDF-1.7\n"u8));
        Assert.Equal(".zip", PasteboardUtis.DetectExtensionFromMagicBytes([0x50, 0x4B, 0x03, 0x04]));
        Assert.Equal(".7z", PasteboardUtis.DetectExtensionFromMagicBytes([0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]));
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
    [InlineData("arsip-data.zip", PasteboardUtis.PkwareZip)]
    [InlineData("dokumen-resmi.pdf", PasteboardUtis.Pdf)]
    public async Task PasteboardServiceClient_SetFileAsync_PreservesFilenameAndOmitsSyntheticFileUrl(string fileName, string expectedUti)
    {
        byte[] sampleBytes = [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00];
        var (changeCount, types, suggested, filename, urlName) = await CaptureLoopbackSetAsync(
            client => client.SetFileAsync(sampleBytes, PasteboardUtis.UtiForExtension(Path.GetExtension(fileName)), fileName));

        Assert.Equal(88L, changeCount);
        Assert.NotNull(types);
        Assert.Equal(expectedUti, types![0]);
        if (expectedUti == PasteboardUtis.PkwareZip)
        {
            Assert.Contains(PasteboardUtis.Zip, types);
        }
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
                byte[] scratch = new byte[4096];
                DateTime deadline = DateTime.UtcNow.AddSeconds(5);

                while (DateTime.UtcNow < deadline)
                {
                    int n = await ns.ReadAsync(scratch);
                    if (n == 0) break;
                    recvBuf.AddRange(scratch.AsSpan(0, n));

                    while (AppleProtocol.RemoteXpc.Http2Codec.TryParseFrame(recvBuf.ToArray(), out var frame, out int consumed))
                    {
                        recvBuf.RemoveRange(0, consumed);
                        if (frame is AppleProtocol.RemoteXpc.Http2Frame.PingFrame pf && (pf.Flags & 0x01) == 0)
                        {
                            await ns.WriteAsync(AppleProtocol.RemoteXpc.Http2Codec.SerializePing(pf.OpaqueData, flags: 0x01));
                            await ns.FlushAsync();
                        }
                        else if (frame is AppleProtocol.RemoteXpc.Http2Frame.DataFrame df && df.StreamId == 1)
                        {
                            ch1Buf.AddRange(df.Payload);
                            while (AppleProtocol.RemoteXpc.XpcMessage.TryDecode(ch1Buf.ToArray(), out var xpcMsg, out int xConsumed))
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

        // Stopping without UI dispatch must preserve existing LocalClipboardChanged subscribers across reconnects.
        bridge.StopWatchingImmediateNoDispatch();
        Assert.False(eventFiredAfterStop);

        var inbox = new ClipboardInboxWriter(_tempDir);
        string dummyFile = Path.Combine(inbox.InboxDirectory, "test-foto.png");
        await File.WriteAllTextAsync(dummyFile, "img");
        Assert.True(File.Exists(dummyFile));

        var engine = new ClipboardSyncEngine(bridge, inbox);
        await engine.ResetStateAsync(allowUiDispatch: false);

        Assert.False(File.Exists(dummyFile));
        Assert.Empty(engine.History);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}

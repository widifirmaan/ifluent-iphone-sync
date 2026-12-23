using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    private async Task PushPcPayloadAsync(PcClipboardPayload payload, CancellationToken ct)
    {
        Trace.Step("src/PushPcPayloadAsync.cs:12", "enter method");
        var now = DateTimeOffset.UtcNow;
        switch (payload)
        {
            case PcClipboardPayload.Skipped skipped:
                Trace.Step("src/PushPcPayloadAsync.cs:16", "case case PcClipboardPayload.Skipped skipped");
                SyncWarning?.Invoke(skipped.Reason);
                break;
            case PcClipboardPayload.Text text:
                Trace.Step("src/PushPcPayloadAsync.cs:19", "case case PcClipboardPayload.Text text");
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(text.Value);
                string hash = LoopGuard.ComputePayloadHash(utf8, "text");
                Trace.Step("src/PushPcPayloadAsync.cs:23", "check if");
                if (_loopGuard.ShouldSuppressEcho(hash, ClipboardOrigin.Pc, now)) return;
                PasteboardChangeId cc = await SetOnIphoneAsync(rpc => text.IsWebLink
                    ? rpc.SetWebLinkAsync(text.Value, ct: ct)
                    : rpc.SetTextAsync(text.Value, ct: ct), Fingerprint(utf8), ct).ConfigureAwait(false);
                RecordOwnChange(cc);
                _loopGuard.RecordSync(hash, ClipboardOrigin.Pc, now);
                AddHistory(new ClipboardHistoryEntry(Guid.NewGuid(), ClipboardOrigin.Pc, ClipboardContentKind.Text,
                    TruncatePreview(text.Value), $"{utf8.Length} B", utf8, null,
                    text.IsWebLink ? PasteboardUtis.Url : PasteboardUtis.Utf8PlainText, now));
                break;
            }
            case PcClipboardPayload.Image img:
                Trace.Step("src/PushPcPayloadAsync.cs:34", "case case PcClipboardPayload.Image img");
            {
                string hash = LoopGuard.ComputePayloadHash(img.PngBytes, "image");
                Trace.Step("src/PushPcPayloadAsync.cs:37", "check if");
                if (_loopGuard.ShouldSuppressEcho(hash, ClipboardOrigin.Pc, now)) return;
                string label = string.IsNullOrWhiteSpace(img.SuggestedName)
                    ? $"clipboard-image-{now.ToLocalTime():yyyyMMdd-HHmmss}.png"
                    : img.SuggestedName;
                var progress = CreateThrottledProgressReporter(ClipboardTransferDirection.UploadToIphone, label, img.PngBytes.Length);
                PasteboardChangeId cc;
                try
                {
                    Trace.Step("src/PushPcPayloadAsync.cs:44", "enter try");
                    cc = await SetOnIphoneAsync(rpc => rpc.SetImageFileAsync(img.PngBytes, PasteboardUtis.Png, label, ct: ct, onProgress: progress),
                        Fingerprint(img.PngBytes), ct).ConfigureAwait(false);
                }
                finally
                {
                    Trace.Step("src/PushPcPayloadAsync.cs:49", "enter finally");
                    Trace.Step("src/PushPcPayloadAsync.cs:50", "check if");
                    if (progress is not null) EmitTransferInactive();
                }
                RecordOwnChange(cc);
                _loopGuard.RecordSync(hash, ClipboardOrigin.Pc, now);
                AddHistory(new ClipboardHistoryEntry(Guid.NewGuid(), ClipboardOrigin.Pc, ClipboardContentKind.Image,
                    label, FormatSize(img.PngBytes.Length), img.PngBytes, null, PasteboardUtis.Png, now));
                break;
            }
            case PcClipboardPayload.SingleFile file:
                Trace.Step("src/PushPcPayloadAsync.cs:58", "case case PcClipboardPayload.SingleFile file");
            {
                byte[] bytes = file.Bytes;
                string uti = file.Uti;
                string name = file.FileName;
                if (string.Equals(uti, PasteboardUtis.PlainData, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(Path.GetExtension(name), ".zip", StringComparison.OrdinalIgnoreCase) &&
                    bytes.Length > 0)
                {
                    Trace.Step("src/PushPcPayloadAsync.cs:66", "enter if");
                    bytes = ZipSingleFile(name, bytes);
                    uti = PasteboardUtis.Zip;
                    name = Path.GetFileNameWithoutExtension(name) + ".zip";
                }
                string hash = LoopGuard.ComputePayloadHash(bytes, "file");
                Trace.Step("src/PushPcPayloadAsync.cs:72", "check if");
                if (_loopGuard.ShouldSuppressEcho(hash, ClipboardOrigin.Pc, now)) return;
                var progress = CreateThrottledProgressReporter(ClipboardTransferDirection.UploadToIphone, name, bytes.Length);
                PasteboardChangeId cc;
                try
                {
                    Trace.Step("src/PushPcPayloadAsync.cs:76", "enter try");
                    cc = await SetOnIphoneAsync(rpc => PasteboardUtis.IsImageUti(uti)
                        ? rpc.SetImageFileAsync(bytes, uti, name, file.TiffTwin, ct: ct, onProgress: progress)
                        : rpc.SetFileAsync(bytes, uti, name, ct: ct, onProgress: progress),
                        Fingerprint(bytes), ct).ConfigureAwait(false);
                }
                finally
                {
                    Trace.Step("src/PushPcPayloadAsync.cs:83", "enter finally");
                    Trace.Step("src/PushPcPayloadAsync.cs:84", "check if");
                    if (progress is not null) EmitTransferInactive();
                }
                RecordOwnChange(cc);
                _loopGuard.RecordSync(hash, ClipboardOrigin.Pc, now);
                AddHistory(new ClipboardHistoryEntry(Guid.NewGuid(), ClipboardOrigin.Pc, ClipboardContentKind.File,
                    name, FormatSize(bytes.Length), file.PreviewPngBytes ?? [], file.SourceFilePath, uti, now));
                break;
            }
        }
    }
}

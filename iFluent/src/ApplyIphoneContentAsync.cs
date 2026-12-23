using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    private async Task ApplyIphoneContentAsync(IphoneContent content, CancellationToken ct)
    {
        Trace.Step("src/ApplyIphoneContentAsync.cs:12", "enter method");
        var now = DateTimeOffset.UtcNow;
        switch (content.Kind)
        {
            case ClipboardContentKind.File:
                Trace.Step("src/ApplyIphoneContentAsync.cs:16", "case case ClipboardContentKind.File");
            {
                string hash = LoopGuard.ComputePayloadHash(content.Bytes, "file");
                Trace.Step("src/ApplyIphoneContentAsync.cs:19", "check if");
                if (_loopGuard.ShouldSuppressEcho(hash, ClipboardOrigin.IPhone, now)) return;
                string path = await _inbox.WriteAtomicAsync(content.Bytes, content.Uti, content.FileName, ct).ConfigureAwait(false);
                byte[]? preview = PasteboardUtis.IsImageUti(content.Uti)
                    ? await ImageTranscoder.TryTranscodeToPngAsync(content.Bytes).ConfigureAwait(false)
                    : null;
                Trace.Step("src/ApplyIphoneContentAsync.cs:24", "before await");
                await _pcBridge.SetFileAsync(path, preview).ConfigureAwait(false);
                _loopGuard.RecordSync(hash, ClipboardOrigin.IPhone, now);
                if (preview is { Length: > 0 })
                {
                    _loopGuard.RecordSync(LoopGuard.ComputePayloadHash(preview, "image"), ClipboardOrigin.IPhone, now);
                }
                AddHistory(new ClipboardHistoryEntry(Guid.NewGuid(), ClipboardOrigin.IPhone, ClipboardContentKind.File,
                    Path.GetFileName(path), FormatSize(content.Bytes.Length), preview ?? [], path, content.Uti, now));
                break;
            }
            case ClipboardContentKind.Image:
                Trace.Step("src/ApplyIphoneContentAsync.cs:34", "case case ClipboardContentKind.Image");
            {
                string hash = LoopGuard.ComputePayloadHash(content.Bytes, "image");
                string fileHash = LoopGuard.ComputePayloadHash(content.Bytes, "file");
                if (_loopGuard.ShouldSuppressEcho(hash, ClipboardOrigin.IPhone, now) ||
                    _loopGuard.ShouldSuppressEcho(fileHash, ClipboardOrigin.IPhone, now)) return;
                byte[] png = string.Equals(content.Uti, PasteboardUtis.Png, StringComparison.OrdinalIgnoreCase)
                    ? content.Bytes
                    : await ImageTranscoder.TryTranscodeToPngAsync(content.Bytes).ConfigureAwait(false) ?? [];
                string ext = PasteboardUtis.ExtensionForUti(content.Uti);
                Trace.Step("src/ApplyIphoneContentAsync.cs:44", "check if");
                if (string.Equals(ext, ".bin", StringComparison.OrdinalIgnoreCase)) ext = ".png";
                string name = string.IsNullOrWhiteSpace(content.FileName)
                    ? $"iPhone-image-{now.ToLocalTime():yyyyMMdd-HHmmss}{ext}"
                    : Path.GetFileName(content.FileName);
                string path = await _inbox.WriteAtomicAsync(content.Bytes, content.Uti, name, ct).ConfigureAwait(false);
                Trace.Step("src/ApplyIphoneContentAsync.cs:49", "before await");
                await _pcBridge.SetFileAsync(path, png.Length > 0 ? png : null).ConfigureAwait(false);
                _loopGuard.RecordSync(hash, ClipboardOrigin.IPhone, now);
                _loopGuard.RecordSync(fileHash, ClipboardOrigin.IPhone, now);
                AddHistory(new ClipboardHistoryEntry(Guid.NewGuid(), ClipboardOrigin.IPhone, ClipboardContentKind.Image,
                    Path.GetFileName(path), FormatSize(content.Bytes.Length), png, path, content.Uti, now));
                break;
            }
            case ClipboardContentKind.Text:
                Trace.Step("src/ApplyIphoneContentAsync.cs:56", "case case ClipboardContentKind.Text");
            {
                string hash = LoopGuard.ComputePayloadHash(content.Bytes, "text");
                Trace.Step("src/ApplyIphoneContentAsync.cs:59", "check if");
                if (_loopGuard.ShouldSuppressEcho(hash, ClipboardOrigin.IPhone, now)) return;
                Trace.Step("src/ApplyIphoneContentAsync.cs:60", "before await");
                await _pcBridge.SetTextAsync(Encoding.UTF8.GetString(content.Bytes)).ConfigureAwait(false);
                _loopGuard.RecordSync(hash, ClipboardOrigin.IPhone, now);
                AddHistory(new ClipboardHistoryEntry(Guid.NewGuid(), ClipboardOrigin.IPhone, ClipboardContentKind.Text,
                    TruncatePreview(Encoding.UTF8.GetString(content.Bytes)), $"{content.Bytes.Length} B", content.Bytes, null,
                    PasteboardUtis.Utf8PlainText, now));
                break;
            }
        }
    }
}

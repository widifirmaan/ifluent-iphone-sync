using System.Text;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;

// Re-copies one clipboard history entry back to both the PC clipboard and the iPhone pasteboard.
public sealed partial class ClipboardServer
{
    // Proses ini menyalin ulang satu item riwayat clipboard ke PC dan iPhone sekaligus.
    // Jika payload sudah dipangkas dari riwayat dan file lokalnya tidak ada, proses dibatalkan dengan peringatan.
    // Jika item berupa file yang sudah ada di disk, isi file dibaca ulang untuk dikirim ke iPhone.
    public async Task ReCopyEntryToBothAsync(ClipboardHistoryEntry entry, CancellationToken ct = default)
    {
        Trace.Step("src/ClipboardServerReCopy.cs:14", "enter method");
        if (entry.RawPayload.Length == 0 &&
            (string.IsNullOrEmpty(entry.LocalFilePath) || !File.Exists(entry.LocalFilePath)))
        {
            Trace.Step("src/ClipboardServerReCopy.cs:17", "enter if");
            SyncWarning?.Invoke("This clipboard item was too large to keep in history; copy it again from the source.");
            return;
        }

        var now = DateTimeOffset.UtcNow;
        switch (entry.Kind)
        {
            case ClipboardContentKind.Text:
                Trace.Step("src/ClipboardServerReCopy.cs:25", "case case ClipboardContentKind.Text");
            {
                string text = Encoding.UTF8.GetString(entry.RawPayload);
                string hash = LoopGuard.ComputePayloadHash(entry.RawPayload, "text");
                Trace.Step("src/ClipboardServerReCopy.cs:29", "before await");
                await _pcBridge.SetTextAsync(text).ConfigureAwait(false);
                _loopGuard.RecordSync(hash, ClipboardOrigin.Pc, now);
                PasteboardChangeId cc = await SetOnIphoneAsync(rpc => rpc.SetTextAsync(text, ct: ct), Fingerprint(entry.RawPayload), ct).ConfigureAwait(false);
                RecordOwnChange(cc);
                break;
            }
            case ClipboardContentKind.Image:
                Trace.Step("src/ClipboardServerReCopy.cs:35", "case case ClipboardContentKind.Image");
            {
                byte[] imageBytes = entry.RawPayload;
                bool hasLocalImageFile = !string.IsNullOrEmpty(entry.LocalFilePath) && File.Exists(entry.LocalFilePath);
                if (imageBytes.Length == 0 && hasLocalImageFile)
                {
                    Trace.Step("src/ClipboardServerReCopy.cs:40", "enter if");
                    imageBytes = await File.ReadAllBytesAsync(entry.LocalFilePath!, ct).ConfigureAwait(false);
                }
                if (hasLocalImageFile)
                {
                    Trace.Step("src/ClipboardServerReCopy.cs:44", "enter if");
                    Trace.Step("src/ClipboardServerReCopy.cs:45", "before await");
                    await _pcBridge.SetFileAsync(entry.LocalFilePath!, entry.RawPayload.Length > 0 ? entry.RawPayload : null).ConfigureAwait(false);
                }
                else if (imageBytes.Length > 0)
                {
                    Trace.Step("src/ClipboardServerReCopy.cs:48", "enter else if");
                    Trace.Step("src/ClipboardServerReCopy.cs:49", "before await");
                    await _pcBridge.SetBitmapAsync(imageBytes).ConfigureAwait(false);
                }
                _loopGuard.RecordSync(LoopGuard.ComputePayloadHash(imageBytes, "image"), ClipboardOrigin.Pc, now);
                _loopGuard.RecordSync(LoopGuard.ComputePayloadHash(imageBytes, "file"), ClipboardOrigin.Pc, now);
                if (imageBytes.Length > 0)
                {
                    Trace.Step("src/ClipboardServerReCopy.cs:54", "enter if");
                    string fileName = !string.IsNullOrWhiteSpace(entry.Title)
                        ? Path.GetFileName(entry.Title)
                        : "clipboard-image.png";
                    var progress = CreateThrottledProgressReporter(ClipboardTransferDirection.UploadToIphone, fileName, imageBytes.Length);
                    PasteboardChangeId cc;
                    try
                    {
                        Trace.Step("src/ClipboardServerReCopy.cs:61", "enter try");
                        cc = await SetOnIphoneAsync(rpc => rpc.SetImageFileAsync(imageBytes, PasteboardUtis.Png, fileName, ct: ct, onProgress: progress),
                            Fingerprint(imageBytes), ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        Trace.Step("src/ClipboardServerReCopy.cs:66", "enter finally");
                        Trace.Step("src/ClipboardServerReCopy.cs:67", "check if");
                        if (progress is not null) EmitTransferInactive();
                    }
                    RecordOwnChange(cc);
                }
                break;
            }
            case ClipboardContentKind.File:
                Trace.Step("src/ClipboardServerReCopy.cs:73", "case case ClipboardContentKind.File");
            {
                if (string.IsNullOrEmpty(entry.LocalFilePath) || !File.Exists(entry.LocalFilePath))
                {
                    Trace.Step("src/ClipboardServerReCopy.cs:76", "enter if");
                    break;
                }
                Trace.Step("src/ClipboardServerReCopy.cs:79", "before await");
                await _pcBridge.SetFileAsync(entry.LocalFilePath, entry.RawPayload.Length > 0 ? entry.RawPayload : null).ConfigureAwait(false);
                byte[] bytes = await File.ReadAllBytesAsync(entry.LocalFilePath, ct).ConfigureAwait(false);
                string rawUti = entry.Uti ?? PasteboardUtis.UtiForExtension(Path.GetExtension(entry.LocalFilePath));
                string uti = rawUti;
                string fileName = Path.GetFileName(entry.LocalFilePath);
                if (string.Equals(rawUti, PasteboardUtis.PlainData, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(Path.GetExtension(fileName), ".zip", StringComparison.OrdinalIgnoreCase) &&
                    bytes.Length > 0)
                {
                    Trace.Step("src/ClipboardServerReCopy.cs:87", "enter if");
                    bytes = ZipSingleFile(fileName, bytes);
                    uti = PasteboardUtis.Zip;
                    fileName = Path.GetFileNameWithoutExtension(fileName) + ".zip";
                }
                var progress = CreateThrottledProgressReporter(ClipboardTransferDirection.UploadToIphone, fileName, bytes.Length);
                PasteboardChangeId cc;
                try
                {
                    Trace.Step("src/ClipboardServerReCopy.cs:95", "enter try");
                    cc = await SetOnIphoneAsync(rpc => PasteboardUtis.IsImageUti(uti)
                        ? rpc.SetImageFileAsync(bytes, uti, fileName, ct: ct, onProgress: progress)
                        : rpc.SetFileAsync(bytes, uti, fileName, ct: ct, onProgress: progress),
                        Fingerprint(bytes), ct).ConfigureAwait(false);
                }
                finally
                {
                    Trace.Step("src/ClipboardServerReCopy.cs:102", "enter finally");
                    Trace.Step("src/ClipboardServerReCopy.cs:103", "check if");
                    if (progress is not null) EmitTransferInactive();
                }
                RecordOwnChange(cc);
                break;
            }
        }
    }
}

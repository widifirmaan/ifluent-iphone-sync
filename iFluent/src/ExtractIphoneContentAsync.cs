using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    private async Task<IphoneContent?> ExtractIphoneContentAsync(PasteboardSnapshot snapshot, CancellationToken ct)
    {
        Trace.Step("src/ExtractIphoneContentAsync.cs:12", "enter method");
        Trace.Step("src/ExtractIphoneContentAsync.cs:13", "check if");
        if (snapshot.Items.Count == 0) return null;
        var primary = snapshot.Items[0];
        var fileName = PasteboardUtis.ExtractItemFilename(primary);
        var fileUti = FindPrimaryFileUti(primary, hasExplicitFilename: !string.IsNullOrWhiteSpace(fileName));

        if (fileUti is not null && (!string.IsNullOrEmpty(fileName) || !PasteboardUtis.IsImageUti(fileUti)))
        {
            Trace.Step("src/ExtractIphoneContentAsync.cs:19", "enter if");
            byte[]? bytes = await ResolveBytesAsync(primary, fileUti, fileName ?? fileUti, ct).ConfigureAwait(false);
            if (bytes is { Length: > 0 })
            {
                return new IphoneContent(ClipboardContentKind.File, bytes, fileUti, fileName);
            }
        }

        string? imageUti = FindBestImageUti(primary);
        if (imageUti is not null)
        {
            Trace.Step("src/ExtractIphoneContentAsync.cs:29", "enter if");
            byte[]? bytes = await ResolveBytesAsync(primary, imageUti, fileName ?? "iPhone image", ct).ConfigureAwait(false);
            if (bytes is { Length: > 0 })
            {
                return new IphoneContent(ClipboardContentKind.Image, bytes, imageUti, fileName);
            }
        }

        string? text = snapshot.TryExtractText();
        if (string.IsNullOrEmpty(text) && primary.Data.Any(e => e.Payload is PasteboardPayload.Promised))
        {
            text = await ResolvePromisedTextAsync(primary, ct).ConfigureAwait(false);
        }
        if (!string.IsNullOrEmpty(text))
        {
            Trace.Step("src/ExtractIphoneContentAsync.cs:43", "enter if");
            return new IphoneContent(ClipboardContentKind.Text, Encoding.UTF8.GetBytes(text), PasteboardUtis.Utf8PlainText, null);
        }
        return null;
    }
}

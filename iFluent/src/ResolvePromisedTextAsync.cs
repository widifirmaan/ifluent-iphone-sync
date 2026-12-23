using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    private async Task<string?> ResolvePromisedTextAsync(PasteboardItem item, CancellationToken ct)
    {
        Trace.Step("src/ResolvePromisedTextAsync.cs:12", "enter method");
        foreach (string uti in PasteboardUtis.TextUtis.Concat(PasteboardUtis.RichTextUtis))
        {
            Trace.Step("src/ResolvePromisedTextAsync.cs:14", "enter foreach");
            Trace.Step("src/ResolvePromisedTextAsync.cs:15", "check if");
            if (!item.Types.Contains(uti, StringComparer.Ordinal)) continue;
            byte[]? bytes = await ResolveBytesAsync(item, uti, uti, ct).ConfigureAwait(false);
            if (bytes is not { Length: > 0 }) continue;
            string? s = PasteboardUtis.TextUtis.Contains(uti, StringComparer.OrdinalIgnoreCase)
                ? PasteboardUtis.DecodeTextBytes(uti, bytes)
                : PasteboardUtis.TryRichBytesToPlainText(uti, bytes);
            Trace.Step("src/ResolvePromisedTextAsync.cs:21", "check if");
            if (!string.IsNullOrEmpty(s)) return s;
        }
        return null;
    }
}

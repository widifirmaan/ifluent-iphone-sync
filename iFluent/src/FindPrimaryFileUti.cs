using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    public static string? FindPrimaryFileUti(PasteboardItem item, bool hasExplicitFilename = false)
    {
        Trace.Step("src/FindPrimaryFileUti.cs:12", "enter method");
        bool hasFileMeta = hasExplicitFilename
            || PasteboardUtis.ExtractItemFilename(item) is not null
            || item.Types.Contains(PasteboardUtis.FileUrl, StringComparer.OrdinalIgnoreCase)
            || item.Types.Contains(PasteboardUtis.PromisedSuggestedFileName, StringComparer.OrdinalIgnoreCase)
            || item.Types.Contains(PasteboardUtis.Filename, StringComparer.OrdinalIgnoreCase)
            || item.Types.Contains(PasteboardUtis.FinodeFile, StringComparer.OrdinalIgnoreCase)
            || item.Types.Contains(PasteboardUtis.FinderNoderef, StringComparer.OrdinalIgnoreCase);

        foreach (string uti in item.Types)
        {
            Trace.Step("src/FindPrimaryFileUti.cs:22", "enter foreach");
            Trace.Step("src/FindPrimaryFileUti.cs:23", "check if");
            if (PasteboardUtis.IsInternalReferenceUti(uti) || PasteboardUtis.IsGenericDataUti(uti)) continue;
            if (PasteboardUtis.TextUtis.Contains(uti, StringComparer.OrdinalIgnoreCase) ||
                PasteboardUtis.RichTextUtis.Contains(uti, StringComparer.OrdinalIgnoreCase)) continue;
            Trace.Step("src/FindPrimaryFileUti.cs:26", "check if");
            if (PasteboardUtis.IsImageUti(uti)) continue;
            if (!string.Equals(PasteboardUtis.ExtensionForUti(uti), ".bin", StringComparison.OrdinalIgnoreCase))
            {
                Trace.Step("src/FindPrimaryFileUti.cs:28", "enter if");
                return uti;
            }
        }
        if (hasFileMeta && FindBestImageUti(item) is { } imgFileUti) return imgFileUti;
        bool hasImage = FindBestImageUti(item) is not null;
        bool hasText = item.Types.Any(t => PasteboardUtis.TextUtis.Contains(t, StringComparer.OrdinalIgnoreCase) ||
                                           PasteboardUtis.RichTextUtis.Contains(t, StringComparer.OrdinalIgnoreCase));
        foreach (string uti in item.Types)
        {
            Trace.Step("src/FindPrimaryFileUti.cs:37", "enter foreach");
            Trace.Step("src/FindPrimaryFileUti.cs:38", "check if");
            if (PasteboardUtis.IsInternalReferenceUti(uti)) continue;
            if (PasteboardUtis.TextUtis.Contains(uti, StringComparer.OrdinalIgnoreCase) ||
                PasteboardUtis.RichTextUtis.Contains(uti, StringComparer.OrdinalIgnoreCase))
            {
                Trace.Step("src/FindPrimaryFileUti.cs:41", "enter if");
                Trace.Step("src/FindPrimaryFileUti.cs:42", "check if");
                if (!hasFileMeta) continue;
            }
            Trace.Step("src/FindPrimaryFileUti.cs:44", "check if");
            if (PasteboardUtis.IsImageUti(uti) && !hasFileMeta) continue;
            Trace.Step("src/FindPrimaryFileUti.cs:45", "check if");
            if (!hasFileMeta && (hasImage || hasText)) continue;
            return uti;
        }
        return null;
    }
}

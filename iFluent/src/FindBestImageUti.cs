using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    public static string? FindBestImageUti(PasteboardItem item)
    {
        Trace.Step("src/FindBestImageUti.cs:12", "enter method");
        foreach (string uti in PasteboardUtis.ImageUtis)
        {
            Trace.Step("src/FindBestImageUti.cs:14", "enter foreach");
            Trace.Step("src/FindBestImageUti.cs:15", "check if");
            if (item.Types.Contains(uti, StringComparer.OrdinalIgnoreCase)) return uti;
        }
        return null;
    }
}

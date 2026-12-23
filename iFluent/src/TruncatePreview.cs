using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    private static string TruncatePreview(string s)
    {
        Trace.Step("src/TruncatePreview.cs:12", "enter method");
        string singleLine = s.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length > 72 ? singleLine[..72] + "..." : singleLine;
    }
}

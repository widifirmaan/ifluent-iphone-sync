using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    private static PasteboardChangeId? ChangeId(PasteboardSnapshot snapshot) =>
        snapshot.ChangeCount.HasValue ? new PasteboardChangeId(snapshot.Nonce, snapshot.ChangeCount) : null;
}

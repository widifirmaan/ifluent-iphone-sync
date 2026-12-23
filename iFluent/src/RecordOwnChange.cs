using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    private void RecordOwnChange(PasteboardChangeId change)
    {
        Trace.Step("src/RecordOwnChange.cs:12", "enter method");
        Trace.Step("src/RecordOwnChange.cs:13", "check if");
        if (change.IsEmpty) return;
        lock (_stateLock)
        {
            Trace.Step("src/RecordOwnChange.cs:15", "enter lock");
            _ownChanges.Add(change);
            if (_ownChanges.Count > OwnChangesKept)
            {
                Trace.Step("src/RecordOwnChange.cs:18", "enter if");
                _ownChanges.RemoveRange(0, _ownChanges.Count - OwnChangesKept);
            }
        }
    }
}

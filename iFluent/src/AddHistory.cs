using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    internal void AddHistory(ClipboardHistoryEntry entry)
    {
        Trace.Step("src/AddHistory.cs:12", "enter method");
        var stored = entry.RawPayload.Length > MaxHistoryPayloadBytesPerItem ? entry with { RawPayload = [] } : entry;
        lock (History)
        {
            Trace.Step("src/AddHistory.cs:15", "enter lock");
            History.Insert(0, stored);
            Trace.Step("src/AddHistory.cs:17", "check while");
            while (History.Count > MaxHistoryItems) History.RemoveAt(History.Count - 1);
            long total = 0;
            Trace.Step("src/AddHistory.cs:19", "check for");
            for (int i = 0; i < History.Count; i++) total += History[i].RawPayload.Length;
            for (int i = History.Count - 1; i >= 0 && total > MaxHistoryTotalPayloadBytes; i--)
            {
                Trace.Step("src/AddHistory.cs:21", "enter for");
                int len = History[i].RawPayload.Length;
                Trace.Step("src/AddHistory.cs:23", "check if");
                if (len == 0) continue;
                total -= len;
                History[i] = History[i] with { RawPayload = [] };
            }
        }
        ItemSynced?.Invoke(stored);
    }
}

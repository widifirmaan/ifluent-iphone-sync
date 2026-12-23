using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    public async Task StopAsync()
    {
        Trace.Step("src/StopAsync.cs:12", "enter method");
        Trace.Step("src/StopAsync.cs:13", "check if");
        if (!_started) return;
        _started = false;
        _cts.Cancel();
        try { await _pcBridge.StopWatchingAsync().WaitAsync(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false); }
        catch { _pcBridge.StopWatchingImmediateNoDispatch(); }
    }
}

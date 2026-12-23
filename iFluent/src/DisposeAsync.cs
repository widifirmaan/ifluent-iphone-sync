using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    public async ValueTask DisposeAsync()
    {
        Trace.Step("src/DisposeAsync.cs:12", "enter method");
        Trace.Step("src/DisposeAsync.cs:13", "check if");
        if (_disposed) return;
        _disposed = true;
        _pcBridge.LocalClipboardChanged -= OnLocalClipboardChanged;
        Trace.Step("src/DisposeAsync.cs:16", "before await");
        await StopAsync().ConfigureAwait(false);
        _cts.Dispose();
    }
}

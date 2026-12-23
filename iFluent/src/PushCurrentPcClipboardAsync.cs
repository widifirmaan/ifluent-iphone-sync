using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    public async Task PushCurrentPcClipboardAsync(CancellationToken ct = default)
    {
        Trace.Step("src/PushCurrentPcClipboardAsync.cs:12", "enter method");
        var payload = await _pcBridge.CaptureCurrentAsync().ConfigureAwait(false);
        Trace.Step("src/PushCurrentPcClipboardAsync.cs:14", "check if");
        if (payload is not null) await PushPcPayloadAsync(payload, ct).ConfigureAwait(false);
    }
}

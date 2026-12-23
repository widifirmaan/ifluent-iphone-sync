using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    private async Task<PasteboardServiceClient> OpenPasteboardClientAsync(CancellationToken ct)
    {
        Trace.Step("src/OpenPasteboardClientAsync.cs:12", "enter method");
        var stream = await _session.OpenServiceStreamAsync(PasteboardServiceClient.RsdServiceName, ct).ConfigureAwait(false);
        return await PasteboardServiceClient.CreateAsync(stream, ct).ConfigureAwait(false);
    }
}

using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    private async Task<PasteboardSnapshot> PullSnapshotAsync(PasteboardDataPolicy policy, CancellationToken ct)
    {
        Trace.Step("src/PullSnapshotAsync.cs:12", "enter method");
        await using var client = await OpenPasteboardClientAsync(ct).ConfigureAwait(false);
        return await client.PullAsync(policy, ct: ct).ConfigureAwait(false);
    }
}

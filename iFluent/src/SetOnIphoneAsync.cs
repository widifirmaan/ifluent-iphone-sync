using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    private async Task<PasteboardChangeId> SetOnIphoneAsync(Func<PasteboardServiceClient, Task<PasteboardChangeId>> operation, string fingerprint, CancellationToken ct)
    {
        Trace.Step("src/SetOnIphoneAsync.cs:12", "enter method");
        lock (_stateLock)
        {
            Trace.Step("src/SetOnIphoneAsync.cs:14", "enter lock");
            _recentHostContent[fingerprint] = DateTimeOffset.UtcNow;
        }
        Trace.Step("src/SetOnIphoneAsync.cs:17", "before await");
        await _setLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Trace.Step("src/SetOnIphoneAsync.cs:19", "enter try");
            await using var client = await OpenPasteboardClientAsync(ct).ConfigureAwait(false);
            PasteboardChangeId cc = await operation(client).ConfigureAwait(false);
            lock (_stateLock)
            {
                Trace.Step("src/SetOnIphoneAsync.cs:23", "enter lock");
                // The pasteboard changed now, not when the SET was sent.
                _recentHostContent[fingerprint] = DateTimeOffset.UtcNow;
            }
            return cc;
        }
        finally
        {
            Trace.Step("src/SetOnIphoneAsync.cs:30", "enter finally");
            _setLock.Release();
        }
    }
}

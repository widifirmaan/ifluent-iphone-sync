using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    private async Task CheckIphonePasteboardAsync(CancellationToken ct)
    {
        Trace.Step("src/CheckIphonePasteboardAsync.cs:12", "enter method");
        Trace.Step("src/CheckIphonePasteboardAsync.cs:13", "before await");
        await _checkLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Trace.Step("src/CheckIphonePasteboardAsync.cs:15", "enter try");
            // promiseSecondary returns the primary type of each item at once; a picture that only
            // exists inside a rich representation (Notes) is not pulled (that stalls the daemon).
            var snapshot = await PullSnapshotAsync(PasteboardDataPolicy.PromiseSecondary, ct).ConfigureAwait(false);
            var change = ChangeId(snapshot);
            if (change is not null && change == _lastChange)
            {
                Trace.Step("src/CheckIphonePasteboardAsync.cs:21", "enter if");
                return;
            }
            _lastChange = change;

            var content = await ExtractIphoneContentAsync(snapshot, ct).ConfigureAwait(false);
            if (content is null)
            {
                Trace.Step("src/CheckIphonePasteboardAsync.cs:28", "enter if");
                return;
            }
            lock (_stateLock)
            {
                Trace.Step("src/CheckIphonePasteboardAsync.cs:32", "enter lock");
                if (change is not null && _ownChanges.Contains(change.Value))
                {
                    Trace.Step("src/CheckIphonePasteboardAsync.cs:34", "enter if");
                    return;
                }
                var now = DateTimeOffset.UtcNow;
                PruneRecentHostContentLocked(now);
                if (_recentHostContent.ContainsKey(Fingerprint(content.Value.Bytes)))
                {
                    Trace.Step("src/CheckIphonePasteboardAsync.cs:40", "enter if");
                    return;
                }
            }
            Trace.Step("src/CheckIphonePasteboardAsync.cs:44", "before await");
            await ApplyIphoneContentAsync(content.Value, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Trace.Step("src/CheckIphonePasteboardAsync.cs:47", "enter catch");
        }
        catch (Exception ex)
        {
            Trace.Step("src/CheckIphonePasteboardAsync.cs:50", "enter catch");
            SyncWarning?.Invoke($"iPhone clipboard check skipped: {ex.Message}");
        }
        finally
        {
            Trace.Step("src/CheckIphonePasteboardAsync.cs:54", "enter finally");
            _checkLock.Release();
        }
    }
}

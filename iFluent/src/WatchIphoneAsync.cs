using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    private async Task WatchIphoneAsync(CancellationToken ct)
    {
        Trace.Step("src/WatchIphoneAsync.cs:12", "enter method");
        while (!ct.IsCancellationRequested)
        {
            Trace.Step("src/WatchIphoneAsync.cs:14", "enter while");
            NotificationProxyClient? notifications = null;
            try
            {
                Trace.Step("src/WatchIphoneAsync.cs:17", "enter try");
                var stream = await _session.OpenServiceStreamAsync(NotificationProxyClient.RsdServiceName, ct).ConfigureAwait(false);
                notifications = await NotificationProxyClient.CreateAsync(stream, ct).ConfigureAwait(false);
                Trace.Step("src/WatchIphoneAsync.cs:20", "before await");
                await notifications.ObserveAsync(PasteboardChangedNotification, ct).ConfigureAwait(false);

                if (_lastChange is null)
                {
                    Trace.Step("src/WatchIphoneAsync.cs:23", "enter if");
                    // What the device holds when monitoring starts is not a change.
                    var initial = await PullSnapshotAsync(PasteboardDataPolicy.AllPromised, ct).ConfigureAwait(false);
                    _lastChange = ChangeId(initial);
                }
                else
                {
                    Trace.Step("src/WatchIphoneAsync.cs:29", "enter else");
                    Trace.Step("src/WatchIphoneAsync.cs:30", "before await");
                    await CheckIphonePasteboardAsync(ct).ConfigureAwait(false);
                }

                while (!ct.IsCancellationRequested)
                {
                    Trace.Step("src/WatchIphoneAsync.cs:34", "enter while");
                    var evt = await notifications.ReceiveAsync(ct).ConfigureAwait(false);
                    if (string.Equals(evt.Get("Name")?.AsString(), PasteboardChangedNotification, StringComparison.Ordinal))
                    {
                        Trace.Step("src/WatchIphoneAsync.cs:37", "enter if");
                        Trace.Step("src/WatchIphoneAsync.cs:38", "before await");
                        await CheckIphonePasteboardAsync(ct).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Trace.Step("src/WatchIphoneAsync.cs:43", "enter catch");
                break;
            }
            catch (Exception ex)
            {
                Trace.Step("src/WatchIphoneAsync.cs:47", "enter catch");
                SyncWarning?.Invoke($"iPhone clipboard listener reconnecting: {ex.Message}");
            }
            finally
            {
                Trace.Step("src/WatchIphoneAsync.cs:51", "enter finally");
                if (notifications is not null)
                {
                    Trace.Step("src/WatchIphoneAsync.cs:53", "enter if");
                    try { await notifications.DisposeAsync().ConfigureAwait(false); } catch { }
                }
            }
            try { await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }
}

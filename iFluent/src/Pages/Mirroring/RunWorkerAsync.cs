using iFluent.Services;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Touch and keyboard input forwarding: maps UI gestures to HID reports on a single ordered command queue.
// Moves are coalescible (dropped when the queue is full); down/up always wait for room so taps never stick.
public partial class InputForwarder
{
    private async Task RunWorkerAsync(CancellationToken ct)
    {
        Trace.Step("src/Pages/Mirroring/RunWorkerAsync.cs:12", "enter method");
        try
        {
            Trace.Step("src/Pages/Mirroring/RunWorkerAsync.cs:14", "enter try");
            Trace.Step("src/Pages/Mirroring/RunWorkerAsync.cs:15", "before await");
            await foreach (Func<Task> work in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                if (_disposed || ct.IsCancellationRequested)
                {
                    Trace.Step("src/Pages/Mirroring/RunWorkerAsync.cs:18", "enter if");
                    break;
                }
                Trace.Step("src/Pages/Mirroring/RunWorkerAsync.cs:21", "before await");
                await SafeHidAsync(work).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            Trace.Step("src/Pages/Mirroring/RunWorkerAsync.cs:25", "enter catch");
        }
        finally
        {
            Trace.Step("src/Pages/Mirroring/RunWorkerAsync.cs:28", "enter finally");
            _queue.Writer.TryComplete();
            while (_queue.Reader.TryRead(out var leftover))
            {
                Trace.Step("src/Pages/Mirroring/RunWorkerAsync.cs:31", "enter while");
                try { await leftover().ConfigureAwait(false); } catch { }
            }
        }
    }
}

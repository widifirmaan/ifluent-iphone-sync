using iFluent.Services;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Touch and keyboard input forwarding: maps UI gestures to HID reports on a single ordered command queue.
// Moves are coalescible (dropped when the queue is full); down/up always wait for room so taps never stick.
public partial class InputForwarder
{
    private async Task EnqueueCoreAsync(Func<Task> action, bool allowDropWhenFull)
    {
        Trace.Step("src/Pages/Mirroring/EnqueueCoreAsync.cs:12", "enter method");
        if (_disposed || _lifetimeToken().IsCancellationRequested)
        {
            Trace.Step("src/Pages/Mirroring/EnqueueCoreAsync.cs:14", "enter if");
            return;
        }
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<Task> wrapped = async () =>
        {
            try
            {
                Trace.Step("src/Pages/Mirroring/EnqueueCoreAsync.cs:21", "enter try");
                if (_disposed || _lifetimeToken().IsCancellationRequested)
                {
                    Trace.Step("src/Pages/Mirroring/EnqueueCoreAsync.cs:23", "enter if");
                    return;
                }
                Trace.Step("src/Pages/Mirroring/EnqueueCoreAsync.cs:26", "before await");
                await action().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Trace.Step("src/Pages/Mirroring/EnqueueCoreAsync.cs:29", "enter catch");
                _log($"[HID] Command failed: {ex.Message}");
            }
            finally
            {
                Trace.Step("src/Pages/Mirroring/EnqueueCoreAsync.cs:33", "enter finally");
                tcs.TrySetResult();
            }
        };

        if (allowDropWhenFull)
        {
            Trace.Step("src/Pages/Mirroring/EnqueueCoreAsync.cs:39", "enter if");
            if (!_queue.Writer.TryWrite(wrapped))
            {
                Trace.Step("src/Pages/Mirroring/EnqueueCoreAsync.cs:41", "enter if");
                tcs.TrySetResult();
            }
            return;
        }

        try
        {
            Trace.Step("src/Pages/Mirroring/EnqueueCoreAsync.cs:48", "enter try");
            Trace.Step("src/Pages/Mirroring/EnqueueCoreAsync.cs:49", "before await");
            await _queue.Writer.WriteAsync(wrapped, _lifetimeToken()).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Trace.Step("src/Pages/Mirroring/EnqueueCoreAsync.cs:52", "enter catch");
            tcs.TrySetResult();
            return;
        }
        catch (System.Threading.Channels.ChannelClosedException)
        {
            Trace.Step("src/Pages/Mirroring/EnqueueCoreAsync.cs:57", "enter catch");
            tcs.TrySetResult();
            return;
        }
        Trace.Step("src/Pages/Mirroring/EnqueueCoreAsync.cs:61", "before await");
        await tcs.Task.ConfigureAwait(false);
    }
}

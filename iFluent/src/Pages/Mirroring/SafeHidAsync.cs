using iFluent.Services;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Touch and keyboard input forwarding: maps UI gestures to HID reports on a single ordered command queue.
// Moves are coalescible (dropped when the queue is full); down/up always wait for room so taps never stick.
public partial class InputForwarder
{
    private async Task SafeHidAsync(Func<Task> action)
    {
        Trace.Step("src/Pages/Mirroring/SafeHidAsync.cs:12", "enter method");
        try
        {
            Trace.Step("src/Pages/Mirroring/SafeHidAsync.cs:14", "enter try");
            Trace.Step("src/Pages/Mirroring/SafeHidAsync.cs:15", "before await");
            await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Trace.Step("src/Pages/Mirroring/SafeHidAsync.cs:18", "enter catch");
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Mirroring/SafeHidAsync.cs:21", "enter catch");
            _log($"[HID] {ex.Message}");
        }
    }
}

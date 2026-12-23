using iFluent.Services;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Touch and keyboard input forwarding: maps UI gestures to HID reports on a single ordered command queue.
// Moves are coalescible (dropped when the queue is full); down/up always wait for room so taps never stick.
public partial class InputForwarder
{
    public async ValueTask DisposeAsync()
    {
        Trace.Step("src/Pages/Mirroring/InputForwarder_DisposeAsync_1.cs:12", "enter method");
        _disposed = true;
        _queue.Writer.TryComplete();
        try { await _worker.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); } catch { }
    }
}

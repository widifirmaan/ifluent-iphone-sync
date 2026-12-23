using iFluent.Services;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Touch and keyboard input forwarding: maps UI gestures to HID reports on a single ordered command queue.
// Moves are coalescible (dropped when the queue is full); down/up always wait for room so taps never stick.
public partial class InputForwarder
{
    public Task SwipeAsync(double x1, double y1, double x2, double y2)
    {
        Trace.Step("src/Pages/Mirroring/SwipeAsync.cs:12", "enter method");
        if (_hid() is null)
        {
            Trace.Step("src/Pages/Mirroring/SwipeAsync.cs:14", "enter if");
            return Task.CompletedTask;
        }

        var p1 = HidController.MapNormalizedToIos(x1, y1, _rotationDegrees());
        var p2 = HidController.MapNormalizedToIos(x2, y2, _rotationDegrees());
        return Enqueue(() =>
        {
            if (_hid() is not { } hid)
            {
                return Task.CompletedTask;
            }
            _lastTouchX = p2.X;
            _lastTouchY = p2.Y;
            return hid.SwipeAsync(p1.X, p1.Y, p2.X, p2.Y, steps: 8, stepDelayMs: 12, _lifetimeToken(), pauseBeforeReleaseMs: 55);
        });
    }
}

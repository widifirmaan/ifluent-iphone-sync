using iFluent.Services;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Touch and keyboard input forwarding: maps UI gestures to HID reports on a single ordered command queue.
// Moves are coalescible (dropped when the queue is full); down/up always wait for room so taps never stick.
public partial class InputForwarder
{
    public void ResetSessionState()
    {
        Trace.Step("src/Pages/Mirroring/ResetSessionState.cs:12", "enter method");
        _isCtrlHeldOnPc = false;
        _lastTouchX = 32767;
        _lastTouchY = 32767;
    }
}

using iFluent.Services;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Touch and keyboard input forwarding: maps UI gestures to HID reports on a single ordered command queue.
// Moves are coalescible (dropped when the queue is full); down/up always wait for room so taps never stick.
public partial class InputForwarder
{
    public Task GoHomeAsync()
    {
        Trace.Step("src/Pages/Mirroring/InputForwarder_GoHomeAsync_1.cs:12", "enter method");
        Trace.Step("src/Pages/Mirroring/InputForwarder_GoHomeAsync_1.cs:13", "check if");
        if (_hid() is null) return Task.CompletedTask;
        if (_presenter().IsPrivacyBlurred)
        {
            Trace.Step("src/Pages/Mirroring/InputForwarder_GoHomeAsync_1.cs:15", "enter if");
            _presenter().SetPrivacyBlur(false);
            _stateChanged();
        }
        return Enqueue(() => _hid() is { } h ? h.GoHomeAsync(_lifetimeToken()) : Task.CompletedTask);
    }
}

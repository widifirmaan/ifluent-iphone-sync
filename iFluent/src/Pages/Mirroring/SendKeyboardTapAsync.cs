using iFluent.Services;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Touch and keyboard input forwarding: maps UI gestures to HID reports on a single ordered command queue.
// Moves are coalescible (dropped when the queue is full); down/up always wait for room so taps never stick.
public partial class InputForwarder
{
    public Task SendKeyboardTapAsync(int virtualKey) =>
        _hid() is not null && HidController.TryMapVirtualKeyToHidUsage(virtualKey, out byte u)
            ? Enqueue(() => _hid() is { } h ? h.SendKeyboardTapAsync(u, ct: _lifetimeToken()) : Task.CompletedTask)
            : Task.CompletedTask;
}

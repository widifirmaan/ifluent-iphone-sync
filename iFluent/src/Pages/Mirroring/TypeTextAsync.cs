using iFluent.Services;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Touch and keyboard input forwarding: maps UI gestures to HID reports on a single ordered command queue.
// Moves are coalescible (dropped when the queue is full); down/up always wait for room so taps never stick.
public partial class InputForwarder
{
    public Task TypeTextAsync(string text) =>
        _hid() is not null && !string.IsNullOrEmpty(text)
            ? Enqueue(() => _hid() is { } h ? h.TypeTextAsync(text, _lifetimeToken()) : Task.CompletedTask)
            : Task.CompletedTask;
}

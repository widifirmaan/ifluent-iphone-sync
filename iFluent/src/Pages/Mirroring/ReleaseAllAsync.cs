using iFluent.Services;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Touch and keyboard input forwarding: maps UI gestures to HID reports on a single ordered command queue.
// Moves are coalescible (dropped when the queue is full); down/up always wait for room so taps never stick.
public partial class InputForwarder
{
    // Proses ini melepas semua input saat jendela kehilangan fokus/minimize.
    // Jika ada sentuhan aktif, sentuhan dilepas di koordinat terakhir supaya tidak tertinggal "tertahan".
    public Task ReleaseAllAsync(bool releaseTouch = true) =>
        _hid() is not null
            ? Enqueue(async () =>
            {
                Trace.Step("src/Pages/Mirroring/ReleaseAllAsync.cs:16", "enter method");
                if (_hid() is not { } h)
                {
                    return;
                }
                if (releaseTouch)
                {
                    Trace.Step("src/Pages/Mirroring/ReleaseAllAsync.cs:22", "enter if");
                    Trace.Step("src/Pages/Mirroring/ReleaseAllAsync.cs:23", "before await");
                    await h.SendTouchAsync(false, _lastTouchX, _lastTouchY, _lifetimeToken()).ConfigureAwait(false);
                }
                Trace.Step("src/Pages/Mirroring/ReleaseAllAsync.cs:25", "before await");
                await h.ReleaseAllKeyboardKeysAsync(_lifetimeToken()).ConfigureAwait(false);
            })
            : Task.CompletedTask;
}

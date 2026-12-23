using iFluent.Services;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Touch and keyboard input forwarding: maps UI gestures to HID reports on a single ordered command queue.
// Moves are coalescible (dropped when the queue is full); down/up always wait for room so taps never stick.
public partial class InputForwarder
{
    // Proses ini mengirim sentuhan ke iPhone dari koordinat layar ternormalisasi (0..1).
    // Jika iPhone terkunci atau sedang unlock, sentuhan diabaikan; blur privacy dilepas saat sentuhan pertama.
    public Task SendTouchAsync(bool touching, double normX, double normY, bool isMove = false)
    {
        Trace.Step("src/Pages/Mirroring/SendTouchAsync.cs:14", "enter method");
        if (_hid() is null || _isBlocked())
        {
            Trace.Step("src/Pages/Mirroring/SendTouchAsync.cs:16", "enter if");
            return Task.CompletedTask;
        }

        if (touching && _presenter().IsPrivacyBlurred && !_isBlocked())
        {
            Trace.Step("src/Pages/Mirroring/SendTouchAsync.cs:21", "enter if");
            _presenter().SetPrivacyBlur(false);
            _stateChanged();
        }

        long moveSeq = Interlocked.Increment(ref _pendingTouchMoveSeq);
        var (ix, iy) = HidController.MapNormalizedToIos(normX, normY, _rotationDegrees());
        Func<Task> work = () =>
        {
            if (isMove && moveSeq != Volatile.Read(ref _pendingTouchMoveSeq))
            {
                Trace.Step("src/Pages/Mirroring/SendTouchAsync.cs:31", "enter if");
                return Task.CompletedTask;
            }
            if (_hid() is not { } hid)
            {
                return Task.CompletedTask;
            }
            _lastTouchX = ix;
            _lastTouchY = iy;
            return hid.SendTouchAsync(touching, ix, iy, _lifetimeToken(), isMove);
        };
        return isMove ? TryEnqueue(work) : Enqueue(work);
    }
}

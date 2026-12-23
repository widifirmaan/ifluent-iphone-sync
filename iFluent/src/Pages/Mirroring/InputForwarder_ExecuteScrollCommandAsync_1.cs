using iFluent.Services;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Touch and keyboard input forwarding: maps UI gestures to HID reports on a single ordered command queue.
// Moves are coalescible (dropped when the queue is full); down/up always wait for room so taps never stick.
public partial class InputForwarder
{
    // Proses ini menjalankan satu langkah drag sintetis untuk wheel-scroll trackpad (lihat TrackpadScrollPlanner).
    // Jika iPhone terkunci atau langkah basi (generasi sentuhan sudah berubah), perintah dilewati.
    public Task ExecuteScrollCommandAsync(ScrollStepCommand cmd)
    {
        Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:14", "enter method");
        if (_hid() is null || _isBlocked() || cmd.Kind == ScrollActionKind.None)
        {
            Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:16", "enter if");
            return Task.CompletedTask;
        }

        int rot = _rotationDegrees();
        var pFrom = cmd.Horizontal
            ? HidController.MapNormalizedToIos(cmd.FromY, cmd.AnchorX, rot)
            : HidController.MapNormalizedToIos(cmd.AnchorX, cmd.FromY, rot);
        var pTo = cmd.Horizontal
            ? HidController.MapNormalizedToIos(cmd.ToY, cmd.AnchorX, rot)
            : HidController.MapNormalizedToIos(cmd.AnchorX, cmd.ToY, rot);
        long moveSeq = Interlocked.Increment(ref _pendingTouchMoveSeq);
        bool isPureMove = cmd.Kind == ScrollActionKind.Move;

        return Enqueue(async () =>
        {
            if (isPureMove && moveSeq != Volatile.Read(ref _pendingTouchMoveSeq))
            {
                Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:33", "enter if");
                return;
            }
            if (cmd.Kind == ScrollActionKind.ResetRunwayAndMove && moveSeq != Volatile.Read(ref _pendingTouchMoveSeq))
            {
                Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:37", "enter if");
                return;
            }
            if (_hid() is not { } hid)
            {
                return;
            }
            _lastTouchX = pTo.X;
            _lastTouchY = pTo.Y;
            var ct = _lifetimeToken();

            switch (cmd.Kind)
            {
                case ScrollActionKind.BeginAndMove:
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:50", "case case ScrollActionKind.BeginAndMove");
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:51", "before await");
                    await hid.SendTouchAsync(true, pFrom.X, pFrom.Y, ct, isMove: true).ConfigureAwait(false);
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:52", "before await");
                    await Task.Delay(8, ct).ConfigureAwait(false);
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:53", "before await");
                    await hid.SendTouchAsync(true, pTo.X, pTo.Y, ct, isMove: true).ConfigureAwait(false);
                    break;

                case ScrollActionKind.Move:
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:56", "case case ScrollActionKind.Move");
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:57", "before await");
                    await hid.SendTouchAsync(true, pTo.X, pTo.Y, ct, isMove: true).ConfigureAwait(false);
                    break;

                case ScrollActionKind.ResetRunwayAndMove:
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:60", "case case ScrollActionKind.ResetRunwayAndMove");
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:61", "before await");
                    await hid.SendTouchAsync(true, pFrom.X, pFrom.Y, ct, isMove: true).ConfigureAwait(false);
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:62", "before await");
                    await Task.Delay(18, ct).ConfigureAwait(false);
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:63", "before await");
                    await hid.SendTouchAsync(true, pFrom.X, pFrom.Y, ct, isMove: true).ConfigureAwait(false);
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:64", "before await");
                    await Task.Delay(16, ct).ConfigureAwait(false);
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:65", "before await");
                    await hid.SendTouchAsync(false, pFrom.X, pFrom.Y, ct).ConfigureAwait(false);
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:66", "before await");
                    await Task.Delay(14, ct).ConfigureAwait(false);
                    var pAnchor = cmd.Horizontal
                        ? HidController.MapNormalizedToIos(TrackpadScrollPlanner.RunwayAnchorY, cmd.AnchorX, rot)
                        : HidController.MapNormalizedToIos(cmd.AnchorX, TrackpadScrollPlanner.RunwayAnchorY, rot);
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:70", "before await");
                    await hid.SendTouchAsync(true, pAnchor.X, pAnchor.Y, ct, isMove: true).ConfigureAwait(false);
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:71", "before await");
                    await Task.Delay(8, ct).ConfigureAwait(false);
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:72", "before await");
                    await hid.SendTouchAsync(true, pTo.X, pTo.Y, ct, isMove: true).ConfigureAwait(false);
                    break;

                case ScrollActionKind.BrakeAndRelease:
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:75", "case case ScrollActionKind.BrakeAndRelease");
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:76", "before await");
                    await hid.SendTouchAsync(true, pTo.X, pTo.Y, ct, isMove: true).ConfigureAwait(false);
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:77", "before await");
                    await Task.Delay(16, ct).ConfigureAwait(false);
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:78", "before await");
                    await hid.SendTouchAsync(true, pTo.X, pTo.Y, ct, isMove: true).ConfigureAwait(false);
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:79", "before await");
                    await Task.Delay(16, ct).ConfigureAwait(false);
                    Trace.Step("src/Pages/Mirroring/InputForwarder_ExecuteScrollCommandAsync_1.cs:80", "before await");
                    await hid.SendTouchAsync(false, pTo.X, pTo.Y, ct).ConfigureAwait(false);
                    break;
            }
        });
    }
}

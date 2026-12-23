using iFluent.Services;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Touch and keyboard input forwarding: maps UI gestures to HID reports on a single ordered command queue.
// Moves are coalescible (dropped when the queue is full); down/up always wait for room so taps never stick.
public partial class InputForwarder : IAsyncDisposable
{
    private readonly System.Threading.Channels.Channel<Func<Task>> _queue =
        System.Threading.Channels.Channel.CreateBounded<Func<Task>>(
            new System.Threading.Channels.BoundedChannelOptions(256)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = System.Threading.Channels.BoundedChannelFullMode.Wait
            });
    private readonly Action<string> _log;
    private readonly Func<HidController?> _hid;
    private readonly Func<D3D11VideoPresenter> _presenter;
    private readonly Func<int> _rotationDegrees;
    private readonly Func<bool> _isBlocked;
    private readonly Action _stateChanged;
    private readonly Func<CancellationToken> _lifetimeToken;
    private readonly SyntheticPasteTracker _syntheticPastes = new();
    private readonly Func<ClipboardServer?> _clipboard;
    private readonly Task _worker;

    private long _pendingTouchMoveSeq;
    private long _syntheticPasteGeneration;
    private ushort _lastTouchX = 32767;
    private ushort _lastTouchY = 32767;
    private bool _isCtrlHeldOnPc;
    private volatile bool _disposed;

    public InputForwarder(
        Action<string> log,
        Func<HidController?> hid,
        Func<D3D11VideoPresenter> presenter,
        Func<int> rotationDegrees,
        Func<bool> isBlocked,
        Action stateChanged,
        Func<CancellationToken> lifetimeToken,
        Func<ClipboardServer?>? clipboard = null)
    {
        Trace.Step("src/Pages/Mirroring/InputForwarder.cs:46", "enter method");
        _log = log;
        _hid = hid;
        _presenter = presenter;
        _rotationDegrees = rotationDegrees;
        _isBlocked = isBlocked;
        _stateChanged = stateChanged;
        _lifetimeToken = lifetimeToken;
        _clipboard = clipboard ?? (() => null);
        _worker = Task.Run(() => RunWorkerAsync(_lifetimeToken()));
    }
}

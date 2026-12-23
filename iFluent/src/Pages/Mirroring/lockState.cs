using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Lock state: tracks whether the iPhone screen is locked (by this controller or detected from the video stream)
// and exposes the lock/unlock actions. The UI reacts to IsLocked to show the privacy blur + unlock notice.
public partial class LockState
{
    private readonly Action<string> _log;
    private readonly Action _stateChanged;
    private readonly AutoUnlockPin _autoUnlock;
    private readonly D3D11VideoPresenter _presenter;
    private readonly Func<HidController?> _hid;
    private readonly Func<StoredDeviceRecord?> _pinRecord;
    private readonly Func<DisplayMediaStreamSession?> _display;
    private readonly Func<int> _rotationDegrees;
    private readonly Func<CancellationToken> _lifetimeToken;

    private volatile bool _externallyLocked;
    private volatile bool _autoUnlockInProgress;
    private volatile bool _unlockInProgress;
    private int _unlockGate;

    public LockState(
        Action<string> log,
        Action stateChanged,
        D3D11VideoPresenter presenter,
        Func<HidController?> hid,
        Func<StoredDeviceRecord?> pinRecord,
        Func<DisplayMediaStreamSession?> display,
        Func<int> rotationDegrees,
        Func<CancellationToken> lifetimeToken)
    {
        Trace.Step("src/Pages/Mirroring/lockState.cs:35", "enter method");
        _log = log;
        _stateChanged = stateChanged;
        _presenter = presenter;
        _hid = hid;
        _pinRecord = pinRecord;
        _display = display;
        _rotationDegrees = rotationDegrees;
        _lifetimeToken = lifetimeToken;
        _autoUnlock = new AutoUnlockPin(log);
        _presenter.ExternalLockStateChanged += OnExternalBlackScreenChanged;
    }

    public bool IsExternallyLocked => _externallyLocked;
    public bool IsAutoUnlockInProgress => _autoUnlockInProgress;
    public bool IsUnlocking => _autoUnlockInProgress || _unlockInProgress;
    public bool IsLocked => (_hid()?.IsLockedByController ?? false) || _externallyLocked;
}

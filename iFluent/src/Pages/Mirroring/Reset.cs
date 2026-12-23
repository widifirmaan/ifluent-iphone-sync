using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Lock state: tracks whether the iPhone screen is locked (by this controller or detected from the video stream)
// and exposes the lock/unlock actions. The UI reacts to IsLocked to show the privacy blur + unlock notice.
public partial class LockState
{
    // Proses ini mereset semua flag lock saat sesi ditutup.
    public void Reset()
    {
        Trace.Step("src/Pages/Mirroring/Reset.cs:13", "enter method");
        _externallyLocked = false;
        _autoUnlockInProgress = false;
        _unlockInProgress = false;
    }
}

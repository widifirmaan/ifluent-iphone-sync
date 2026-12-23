using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Lock state: tracks whether the iPhone screen is locked (by this controller or detected from the video stream)
// and exposes the lock/unlock actions. The UI reacts to IsLocked to show the privacy blur + unlock notice.
public partial class LockState
{
    // Proses ini bereaksi saat stream video mendeteksi layar iPhone mati/terkunci.
    // Jika terkunci, blur privacy dinyalakan; jika layar aktif lagi, status lock dibersihkan.
    private void OnExternalBlackScreenChanged(bool locked)
    {
        Trace.Step("src/Pages/Mirroring/OnExternalBlackScreenChanged.cs:14", "enter method");
        if (IsUnlocking)
        {
            Trace.Step("src/Pages/Mirroring/OnExternalBlackScreenChanged.cs:16", "enter if");
            return;
        }

        if (locked)
        {
            Trace.Step("src/Pages/Mirroring/OnExternalBlackScreenChanged.cs:21", "enter if");
            if (!_externallyLocked)
            {
                Trace.Step("src/Pages/Mirroring/OnExternalBlackScreenChanged.cs:23", "enter if");
                _externallyLocked = true;
                _presenter.SetPrivacyBlur(true);
                _log("[Display] iPhone lock/screen off detected; privacy blur enabled.");
                _stateChanged();
            }
        }
        else if (_externallyLocked || (_hid()?.IsLockedByController ?? false))
        {
            Trace.Step("src/Pages/Mirroring/OnExternalBlackScreenChanged.cs:31", "enter else if");
            _externallyLocked = false;
            _hid()?.ClearLockState();
            _presenter.SetPrivacyBlur(false);
            _log("[Display] Active iPhone screen resumed; privacy blur cleared.");
            _stateChanged();
        }
    }
}

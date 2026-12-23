using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Lock state: tracks whether the iPhone screen is locked (by this controller or detected from the video stream)
// and exposes the lock/unlock actions. The UI reacts to IsLocked to show the privacy blur + unlock notice.
public partial class LockState
{
    // Proses ini menandai auto-unlock sedang berjalan sebelum stream dimulai.
    // Jika PIN tersimpan ada, UI menampilkan "Unlocking iPhone..." dan frame pertama ditahan sampai selesai.
    public void BeginAutoUnlock(bool willAutoUnlock) => _autoUnlockInProgress = willAutoUnlock;
}

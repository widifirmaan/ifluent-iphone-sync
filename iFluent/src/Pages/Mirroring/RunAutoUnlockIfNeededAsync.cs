using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Lock state: tracks whether the iPhone screen is locked (by this controller or detected from the video stream)
// and exposes the lock/unlock actions. The UI reacts to IsLocked to show the privacy blur + unlock notice.
public partial class LockState
{
    // Proses ini menjalankan auto-unlock PIN setelah stream tampil.
    // Jika berhasil atau selesai, status auto-unlock direset dan blur privacy diperbarui.
    public async Task RunAutoUnlockIfNeededAsync(HidController? hid, StoredDeviceRecord? pinRecord, CancellationToken ct)
    {
        Trace.Step("src/Pages/Mirroring/RunAutoUnlockIfNeededAsync.cs:14", "enter method");
        try
        {
            Trace.Step("src/Pages/Mirroring/RunAutoUnlockIfNeededAsync.cs:16", "enter try");
            if (hid is not null && pinRecord is not null)
            {
                Trace.Step("src/Pages/Mirroring/RunAutoUnlockIfNeededAsync.cs:18", "enter if");
                Trace.Step("src/Pages/Mirroring/RunAutoUnlockIfNeededAsync.cs:19", "before await");
                await _autoUnlock.TryRunAsync(
                    hid,
                    new AutoUnlockPin.StoredDevicePin(pinRecord.Pin, pinRecord.NoPin),
                    ct).ConfigureAwait(false);
                try { await Task.Delay(320, ct).ConfigureAwait(false); } catch (OperationCanceledException) { }
            }
        }
        finally
        {
            Trace.Step("src/Pages/Mirroring/RunAutoUnlockIfNeededAsync.cs:27", "enter finally");
            _autoUnlockInProgress = false;
            _presenter.ResetExternalLockState();
            _presenter.SuppressExternalLockTransitions(suppressDetectMs: 900);
            if (!IsLocked)
            {
                Trace.Step("src/Pages/Mirroring/RunAutoUnlockIfNeededAsync.cs:32", "enter if");
                _presenter.SetPrivacyBlur(false);
            }
            _stateChanged();
        }
    }
}

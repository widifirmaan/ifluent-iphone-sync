using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Lock state: tracks whether the iPhone screen is locked (by this controller or detected from the video stream)
// and exposes the lock/unlock actions. The UI reacts to IsLocked to show the privacy blur + unlock notice.
public partial class LockState
{
    // Proses ini menangani tombol Lock/Unlock.
    // Jika iPhone terkunci, layar di-blur lalu wake + auto-unlock PIN (atau swipe jika tanpa PIN) dijalankan.
    // Jika tidak terkunci, iPhone dikunci lewat HID PowerLock dan layar langsung di-blur.
    public async Task ToggleAsync()
    {
        Trace.Step("src/Pages/Mirroring/ToggleAsync.cs:15", "enter method");
        if (_hid() is not { } hid)
        {
            return;
        }
        // Atomic single-flight guard: two quick UI clicks must not run two unlock sequences.
        if (Interlocked.CompareExchange(ref _unlockGate, 1, 0) != 0)
        {
            Trace.Step("src/Pages/Mirroring/ToggleAsync.cs:22", "enter if");
            return;
        }
        try
        {
            Trace.Step("src/Pages/Mirroring/ToggleAsync.cs:26", "enter try");
            Trace.Step("src/Pages/Mirroring/ToggleAsync.cs:27", "before await");
            await ToggleCoreAsync(hid).ConfigureAwait(false);
        }
        finally
        {
            Trace.Step("src/Pages/Mirroring/ToggleAsync.cs:30", "enter finally");
            Volatile.Write(ref _unlockGate, 0);
        }
    }
}

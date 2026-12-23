using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Lock state: tracks whether the iPhone screen is locked (by this controller or detected from the video stream)
// and exposes the lock/unlock actions. The UI reacts to IsLocked to show the privacy blur + unlock notice.
public partial class LockState
{
    private async Task SafeHidAsync(Func<Task> action)
    {
        Trace.Step("src/Pages/Mirroring/LockState_SafeHidAsync.cs:12", "enter method");
        try
        {
            Trace.Step("src/Pages/Mirroring/LockState_SafeHidAsync.cs:14", "enter try");
            Trace.Step("src/Pages/Mirroring/LockState_SafeHidAsync.cs:15", "before await");
            await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Trace.Step("src/Pages/Mirroring/LockState_SafeHidAsync.cs:18", "enter catch");
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Mirroring/LockState_SafeHidAsync.cs:21", "enter catch");
            _log($"[HID] {ex.Message}");
        }
    }
}

using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Lock state: tracks whether the iPhone screen is locked (by this controller or detected from the video stream)
// and exposes the lock/unlock actions. The UI reacts to IsLocked to show the privacy blur + unlock notice.
public partial class LockState
{
    private async Task<T> SafeHidAsync<T>(Func<Task<T>> action)
    {
        Trace.Step("src/Pages/Mirroring/LockState_SafeHidAsyncT.cs:12", "enter method");
        try
        {
            Trace.Step("src/Pages/Mirroring/LockState_SafeHidAsyncT.cs:14", "enter try");
            return await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Trace.Step("src/Pages/Mirroring/LockState_SafeHidAsyncT.cs:18", "enter catch");
            return default!;
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Mirroring/LockState_SafeHidAsyncT.cs:22", "enter catch");
            _log($"[HID] {ex.Message}");
            return default!;
        }
    }
}

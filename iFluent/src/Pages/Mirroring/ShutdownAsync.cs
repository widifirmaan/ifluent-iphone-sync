using iFluent.Services;
using System.Collections.ObjectModel;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.AppleProtocol.Services.DisplayStream;
using IphoneFluent.AppleProtocol.Tunnel;
using IphoneFluent.Clipboard;
using IphoneFluent.Media;
using Microsoft.UI.Dispatching;

namespace iFluent.Pages.Mirroring;

// The mirroring page logic: owns the live IphoneSession, display/audio stream, HID, orientation, clipboard server.
// It connects over Wi-Fi/Tailscale (ConnectionWireless), starts mirroring, forwards input (InputForwarder),
// handles lock state (LockState) and keeps the stream alive with retries.
public sealed partial class MirroringController : IAsyncDisposable
{
    public async Task ShutdownAsync(bool fastShutdown)
    {
        Trace.Step("src/Pages/Mirroring/ShutdownAsync.cs:21", "enter method");
        CancelInFlightConnect();
        try { _lifetimeCts.Cancel(); } catch { }

        bool acquired = false;
        try
        {
            Trace.Step("src/Pages/Mirroring/ShutdownAsync.cs:27", "enter try");
            acquired = await _transitionLock.WaitAsync(TimeSpan.FromMilliseconds(650)).ConfigureAwait(false);
        }
        catch
        {
            Trace.Step("src/Pages/Mirroring/ShutdownAsync.cs:31", "enter catch");
        }

        try
        {
            Trace.Step("src/Pages/Mirroring/ShutdownAsync.cs:35", "enter try");
            if (acquired)
            {
                Trace.Step("src/Pages/Mirroring/ShutdownAsync.cs:37", "enter if");
                Trace.Step("src/Pages/Mirroring/ShutdownAsync.cs:38", "before await");
                await TeardownLocked(allowAutoLock: true, fastShutdown: fastShutdown).ConfigureAwait(false);
            }
        }
        finally
        {
            Trace.Step("src/Pages/Mirroring/ShutdownAsync.cs:42", "enter finally");
            if (acquired)
            {
                Trace.Step("src/Pages/Mirroring/ShutdownAsync.cs:44", "enter if");
                try { _transitionLock.Release(); } catch { }
            }
        }
    }
}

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
    public async Task DisconnectAsync(bool cancelOnboarding = true)
    {
        Trace.Step("src/Pages/Mirroring/DisconnectAsync.cs:21", "enter method");
        CancelInFlightConnect();
        if (cancelOnboarding)
        {
            Trace.Step("src/Pages/Mirroring/DisconnectAsync.cs:24", "cancel onboarding flow");
            _app.Onboarding.CancelInFlightFlow(resetDeclinedFlag: true);
        }
        else
        {
            Trace.Step("src/Pages/Mirroring/DisconnectAsync.cs:28", "keep onboarding flow running");
        }

        bool acquired = await _transitionLock.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        try
        {
            Trace.Step("src/Pages/Mirroring/DisconnectAsync.cs:28", "enter try");
            if (acquired)
            {
                Trace.Step("src/Pages/Mirroring/DisconnectAsync.cs:30", "enter if");
                Trace.Step("src/Pages/Mirroring/DisconnectAsync.cs:31", "before await");
                await TeardownLocked(allowAutoLock: true).ConfigureAwait(false);
                if (!_app.IsShuttingDown)
                {
                    Trace.Step("src/Pages/Mirroring/DisconnectAsync.cs:33", "enter if");
                    _app.RefreshSavedDevices();
                    SetStatus(ConnectionPhase.Idle, string.Empty, 0);
                }
            }
            else
            {
                Trace.Step("src/Pages/Mirroring/DisconnectAsync.cs:39", "enter else");
                _app.Log("[Session] Disconnect skipped hardware teardown: another transition is still running.");
            }
        }
        finally
        {
            Trace.Step("src/Pages/Mirroring/DisconnectAsync.cs:44", "enter finally");
            if (acquired)
            {
                Trace.Step("src/Pages/Mirroring/DisconnectAsync.cs:46", "enter if");
                _transitionLock.Release();
            }
        }
    }
}

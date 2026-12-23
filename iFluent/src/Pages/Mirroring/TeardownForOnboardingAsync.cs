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
    // Proses ini memutus sesi wireless yang sedang aktif sebelum setup USB dimulai (tanpa auto-lock).
    public async Task TeardownForOnboardingAsync(CancellationToken ct)
    {
        Trace.Step("src/Pages/Mirroring/TeardownForOnboardingAsync.cs:22", "enter method");
        Trace.Step("src/Pages/Mirroring/TeardownForOnboardingAsync.cs:23", "before await");
        await _transitionLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Trace.Step("src/Pages/Mirroring/TeardownForOnboardingAsync.cs:25", "enter try");
            Trace.Step("src/Pages/Mirroring/TeardownForOnboardingAsync.cs:26", "before await");
            await TeardownLocked(allowAutoLock: false).ConfigureAwait(false);
        }
        finally
        {
            Trace.Step("src/Pages/Mirroring/TeardownForOnboardingAsync.cs:29", "enter finally");
            _transitionLock.Release();
        }
    }
}

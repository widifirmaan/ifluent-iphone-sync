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
    // Proses ini menjaga iOS tetap percaya ada keyboard eksternal selama sesi hidup (supaya on-screen keyboard tidak muncul).
    private async Task RunKeyboardPresenceLoopAsync(HidController hid, IphoneSession session, CancellationToken ct)
    {
        Trace.Step("src/Pages/Mirroring/RunKeyboardPresenceLoopAsync.cs:22", "enter method");
        try
        {
            Trace.Step("src/Pages/Mirroring/RunKeyboardPresenceLoopAsync.cs:24", "enter try");
            while (!ct.IsCancellationRequested)
            {
                Trace.Step("src/Pages/Mirroring/RunKeyboardPresenceLoopAsync.cs:26", "enter while");
                Trace.Step("src/Pages/Mirroring/RunKeyboardPresenceLoopAsync.cs:27", "before await");
                await Task.Delay(KeyboardPresencePulseMs, ct).ConfigureAwait(false);
                if (!ReferenceEquals(Volatile.Read(ref _hid), hid) || !ReferenceEquals(_session, session))
                {
                    Trace.Step("src/Pages/Mirroring/RunKeyboardPresenceLoopAsync.cs:29", "enter if");
                    return;
                }
                try
                {
                    Trace.Step("src/Pages/Mirroring/RunKeyboardPresenceLoopAsync.cs:33", "enter try");
                    Trace.Step("src/Pages/Mirroring/RunKeyboardPresenceLoopAsync.cs:34", "before await");
                    await hid.PulseKeyboardPresenceAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    Trace.Step("src/Pages/Mirroring/RunKeyboardPresenceLoopAsync.cs:37", "enter catch");
                    return;
                }
                catch
                {
                    Trace.Step("src/Pages/Mirroring/RunKeyboardPresenceLoopAsync.cs:41", "enter catch");
                }
            }
        }
        catch (OperationCanceledException)
        {
            Trace.Step("src/Pages/Mirroring/RunKeyboardPresenceLoopAsync.cs:46", "enter catch");
        }
    }
}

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
    // Proses ini mencoba membangun ulang stream video setelah fault (single-flight, retry 5x dengan jeda 5 detik).
    // Jika berhasil, stream baru dipasang dan keyframe diminta; jika tidak, sesi dianggap hilang.
    private async Task HandleDisplayStreamLostAsync(DisplayMediaStreamSession faultedSession, string reason)
    {
        Trace.Step("src/Pages/Mirroring/HandleDisplayStreamLostAsync.cs:23", "enter method");
        Volatile.Write(ref _latestFaultedDisplay, faultedSession);
        if (Interlocked.CompareExchange(ref _displayLossRetryInFlight, 1, 0) != 0)
        {
            Trace.Step("src/Pages/Mirroring/HandleDisplayStreamLostAsync.cs:26", "enter if");
            return;
        }
        try
        {
            Trace.Step("src/Pages/Mirroring/HandleDisplayStreamLostAsync.cs:30", "enter try");
            while (!_app.IsShuttingDown)
            {
                Trace.Step("src/Pages/Mirroring/HandleDisplayStreamLostAsync.cs:32", "enter while");
                bool retryNewerFault = false;
                for (int attempt = 1; attempt <= MaxDisplayRetries && !_app.IsShuttingDown; attempt++)
                {
                    Trace.Step("src/Pages/Mirroring/HandleDisplayStreamLostAsync.cs:35", "enter for");
                    _app.Log($"[Display] Connection lost ({reason}); retrying mirror {attempt}/{MaxDisplayRetries}...");
                    SetStatus(ConnectionPhase.SearchingWifi, $"Retrying mirror {attempt}/{MaxDisplayRetries}...", 0);
                    try
                    {
                        Trace.Step("src/Pages/Mirroring/HandleDisplayStreamLostAsync.cs:39", "enter try");
                        Trace.Step("src/Pages/Mirroring/HandleDisplayStreamLostAsync.cs:40", "before await");
                        await Task.Delay(TimeSpan.FromSeconds(5), _lifetimeCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        Trace.Step("src/Pages/Mirroring/HandleDisplayStreamLostAsync.cs:43", "enter catch");
                        return;
                    }

                    var target = Volatile.Read(ref _latestFaultedDisplay) ?? faultedSession;

                    if (Volatile.Read(ref _displaySession) is { } current && !ReferenceEquals(current, target))
                    {
                        _app.Log("[Display] Mirror already recovered by another retry.");
                        return;
                    }

                    if (await TryReconnectDisplayStreamAsync(target).ConfigureAwait(false))
                    {
                        Trace.Step("src/Pages/Mirroring/HandleDisplayStreamLostAsync.cs:56", "enter if");
                        if (!ReferenceEquals(Volatile.Read(ref _latestFaultedDisplay), target) &&
                            Volatile.Read(ref _latestFaultedDisplay) is { } newer)
                        {
                            faultedSession = newer;
                            retryNewerFault = true;
                            break;
                        }
                        _app.Log("[Display] Mirror reconnected after retry.");
                        return;
                    }
                }

                if (retryNewerFault)
                {
                    Trace.Step("src/Pages/Mirroring/HandleDisplayStreamLostAsync.cs:70", "enter if");
                    continue;
                }

                if (ReferenceEquals(Volatile.Read(ref _latestFaultedDisplay), faultedSession))
                {
                    Trace.Step("src/Pages/Mirroring/HandleDisplayStreamLostAsync.cs:75", "enter if");
                    Trace.Step("src/Pages/Mirroring/HandleDisplayStreamLostAsync.cs:76", "before await");
                    await HandleConnectionLostAsync(
                        reason,
                        "Connection to iPhone lost. Check Wi-Fi and reconnect.",
                        Volatile.Read(ref _latestFaultedDisplay) ?? faultedSession).ConfigureAwait(false);
                    return;
                }
            }
        }
        finally
        {
            Trace.Step("src/Pages/Mirroring/HandleDisplayStreamLostAsync.cs:85", "enter finally");
            Volatile.Write(ref _displayLossRetryInFlight, 0);
        }
    }
}

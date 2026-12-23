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
    // Proses ini memantau stream tetap hidup: mengecek black-screen/lock dan meminta keyframe
    // bila frame berhenti mengalir terlalu lama (tanpa memutus sesi; putusnya koneksi dideteksi liveness HTTP/2).
    private async Task RunDisplayLockMonitorLoopAsync(DisplayMediaStreamSession activeDisplay, CancellationToken ct)
    {
        Trace.Step("src/Pages/Mirroring/RunDisplayLockMonitorLoopAsync.cs:23", "enter method");
        bool everPresented = false;
        long lastPresented = _presenter.FramesPresented;
        long lastProgressMs = Environment.TickCount64;
        long lastKeyframeRequestMs = 0;
        try
        {
            Trace.Step("src/Pages/Mirroring/RunDisplayLockMonitorLoopAsync.cs:29", "enter try");
            while (!ct.IsCancellationRequested && !_app.IsShuttingDown && ReferenceEquals(_displaySession, activeDisplay))
            {
                Trace.Step("src/Pages/Mirroring/RunDisplayLockMonitorLoopAsync.cs:31", "enter while");
                Trace.Step("src/Pages/Mirroring/RunDisplayLockMonitorLoopAsync.cs:32", "before await");
                await Task.Delay(1000, ct).ConfigureAwait(false);
                if (!ReferenceEquals(_displaySession, activeDisplay) || _app.IsShuttingDown)
                {
                    Trace.Step("src/Pages/Mirroring/RunDisplayLockMonitorLoopAsync.cs:34", "enter if");
                    break;
                }
                _presenter.PollBlackScreenCheck();

                long now = Environment.TickCount64;
                long presented = _presenter.FramesPresented;
                if (presented != lastPresented)
                {
                    Trace.Step("src/Pages/Mirroring/RunDisplayLockMonitorLoopAsync.cs:42", "enter if");
                    lastPresented = presented;
                    lastProgressMs = now;
                    lastKeyframeRequestMs = 0;
                    if (presented > 0)
                    {
                        Trace.Step("src/Pages/Mirroring/RunDisplayLockMonitorLoopAsync.cs:47", "enter if");
                        everPresented = true;
                    }
                    continue;
                }

                if (IsIphoneLocked || IsUnlocking || _presenter.IsExternalBlackScreenLocked)
                {
                    Trace.Step("src/Pages/Mirroring/RunDisplayLockMonitorLoopAsync.cs:54", "enter if");
                    lastProgressMs = now;
                    lastKeyframeRequestMs = 0;
                    continue;
                }

                long stalledMs = now - lastProgressMs;
                long keyframeThresholdMs = everPresented ? 8000 : 12000;
                if (stalledMs >= keyframeThresholdMs &&
                    (lastKeyframeRequestMs == 0 || now - lastKeyframeRequestMs >= 8000))
                {
                    Trace.Step("src/Pages/Mirroring/RunDisplayLockMonitorLoopAsync.cs:64", "enter if");
                    if (lastKeyframeRequestMs == 0 || now - lastKeyframeRequestMs >= 60000)
                    {
                        Trace.Step("src/Pages/Mirroring/RunDisplayLockMonitorLoopAsync.cs:66", "enter if");
                        _app.Log($"[Display] No new frame for {stalledMs / 1000.0:F1}s (frames={presented}, locked={IsIphoneLocked}, dimmed={IsScreenDimmed}, unlocking={IsUnlocking}); requesting keyframe...");
                    }
                    lastKeyframeRequestMs = now;
                    _ = activeDisplay.RequestKeyframeAsync();
                }
            }
        }
        catch (OperationCanceledException)
        {
            Trace.Step("src/Pages/Mirroring/RunDisplayLockMonitorLoopAsync.cs:75", "enter catch");
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Mirroring/RunDisplayLockMonitorLoopAsync.cs:78", "enter catch");
            _app.Log($"[Display] Lock monitor loop failed: {ex.Message}");
        }
    }
}

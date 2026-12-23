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
    private async Task<bool> TryReconnectDisplayStreamAsync(DisplayMediaStreamSession? faulted = null)
    {
        Trace.Step("src/Pages/Mirroring/TryReconnectDisplayStreamAsync.cs:21", "enter method");
        if (_app.IsShuttingDown || _isMirrorPaused)
        {
            Trace.Step("src/Pages/Mirroring/TryReconnectDisplayStreamAsync.cs:23", "enter if");
            return false;
        }
        var session = _session;
        if (session is null)
        {
            Trace.Step("src/Pages/Mirroring/TryReconnectDisplayStreamAsync.cs:28", "enter if");
            return false;
        }
        if (!await _transitionLock.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false))
        {
            Trace.Step("src/Pages/Mirroring/TryReconnectDisplayStreamAsync.cs:32", "enter if");
            return false;
        }

        try
        {
            Trace.Step("src/Pages/Mirroring/TryReconnectDisplayStreamAsync.cs:37", "enter try");
            if (_app.IsShuttingDown || _isMirrorPaused || !ReferenceEquals(_session, session))
            {
                Trace.Step("src/Pages/Mirroring/TryReconnectDisplayStreamAsync.cs:39", "enter if");
                return false;
            }

            if (faulted is not null)
            {
                Trace.Step("src/Pages/Mirroring/TryReconnectDisplayStreamAsync.cs:44", "enter if");
                var current = Volatile.Read(ref _displaySession);
                if (current is not null && !ReferenceEquals(current, faulted))
                {
                    Trace.Step("src/Pages/Mirroring/TryReconnectDisplayStreamAsync.cs:47", "enter if");
                    return false;
                }
            }
            var expected = Interlocked.Exchange(ref _displaySession, null);
            if (expected is not null)
            {
                Trace.Step("src/Pages/Mirroring/TryReconnectDisplayStreamAsync.cs:53", "enter if");
                expected.AccessUnitReceived -= OnVideoAccessUnitReceived;
                expected.AudioAccessUnitReceived -= OnAudioAccessUnitReceived;
                try { await expected.DisposeAsync().ConfigureAwait(false); } catch { }
            }

            _hasFirstVideoFrame = false;
            _presenter.ResetStream(preservePrivacyBlur: true);
            RaiseStateChanged();

            using var restartCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
            restartCts.CancelAfter(TimeSpan.FromSeconds(6));
            var fresh = await DisplayMediaStreamSession.StartAsync(session, enableAudio: true, restartCts.Token).ConfigureAwait(false);
            if (_app.IsShuttingDown || !ReferenceEquals(_session, session))
            {
                Trace.Step("src/Pages/Mirroring/TryReconnectDisplayStreamAsync.cs:67", "enter if");
                try { await fresh.DisposeAsync().ConfigureAwait(false); } catch { }
                return false;
            }

            Volatile.Write(ref _displaySession, fresh);
            if (ReferenceEquals(Volatile.Read(ref _latestFaultedDisplay), faulted))
            {
                Trace.Step("src/Pages/Mirroring/TryReconnectDisplayStreamAsync.cs:74", "enter if");
                Volatile.Write(ref _latestFaultedDisplay, null);
            }
            _audioPresenter.ResetStreamBuffer();
            AttachDisplaySessionEvents(fresh);
            if (fresh.AudioStartupError is { } audioErr)
            {
                _app.Log($"[Audio] CoreDevice audio stream unavailable: {audioErr}");
            }
            _ = Task.Run(() => RunDisplayLockMonitorLoopAsync(fresh, _lifetimeCts.Token));
            RaiseStateChanged();
            Trace.Step("src/Pages/Mirroring/TryReconnectDisplayStreamAsync.cs:85", "before await");
            await fresh.RequestKeyframeAsync().ConfigureAwait(false);
            _app.Log("[Display] Screen stream restarted; requested a fresh keyframe.");
            return true;
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Mirroring/TryReconnectDisplayStreamAsync.cs:90", "enter catch");
            _app.Log($"[Display] Screen stream restart failed: {ex.Message}");
            return false;
        }
        finally
        {
            Trace.Step("src/Pages/Mirroring/TryReconnectDisplayStreamAsync.cs:95", "enter finally");
            _transitionLock.Release();
        }
    }
}

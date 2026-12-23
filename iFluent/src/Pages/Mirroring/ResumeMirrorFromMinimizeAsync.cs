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
    // Proses ini menyalakan ulang stream saat jendela dikembalikan dari tray/minimize.
    public async Task ResumeMirrorFromMinimizeAsync()
    {
        Trace.Step("src/Pages/Mirroring/ResumeMirrorFromMinimizeAsync.cs:22", "enter method");
        if (_app.IsShuttingDown || !_isMirrorPaused)
        {
            Trace.Step("src/Pages/Mirroring/ResumeMirrorFromMinimizeAsync.cs:24", "enter if");
            return;
        }
        if (!await _transitionLock.WaitAsync(TimeSpan.FromMilliseconds(1500)).ConfigureAwait(false))
        {
            Trace.Step("src/Pages/Mirroring/ResumeMirrorFromMinimizeAsync.cs:28", "enter if");
            return;
        }
        try
        {
            Trace.Step("src/Pages/Mirroring/ResumeMirrorFromMinimizeAsync.cs:32", "enter try");
            if (_app.IsShuttingDown || !_isMirrorPaused)
            {
                Trace.Step("src/Pages/Mirroring/ResumeMirrorFromMinimizeAsync.cs:34", "enter if");
                return;
            }
            var session = _session;
            if (session is null)
            {
                Trace.Step("src/Pages/Mirroring/ResumeMirrorFromMinimizeAsync.cs:39", "enter if");
                _isMirrorPaused = false;
                _resumeAudioAfterMirrorPause = false;
                return;
            }
            if (_displaySession is not null)
            {
                Trace.Step("src/Pages/Mirroring/ResumeMirrorFromMinimizeAsync.cs:45", "enter if");
                _isMirrorPaused = false;
                return;
            }

            try
            {
                Trace.Step("src/Pages/Mirroring/ResumeMirrorFromMinimizeAsync.cs:51", "enter try");
                using var restartCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
                restartCts.CancelAfter(TimeSpan.FromSeconds(6));
                var fresh = await DisplayMediaStreamSession.StartAsync(session, enableAudio: true, restartCts.Token).ConfigureAwait(false);
                if (_app.IsShuttingDown || !ReferenceEquals(_session, session))
                {
                    Trace.Step("src/Pages/Mirroring/ResumeMirrorFromMinimizeAsync.cs:56", "enter if");
                    try { await fresh.DisposeAsync().ConfigureAwait(false); } catch { }
                    return;
                }
                Volatile.Write(ref _displaySession, fresh);
                _isMirrorPaused = false;
                _presenter.SuppressExternalLockTransitions(suppressDetectMs: 1200);
                _audioPresenter.ResetStreamBuffer();
                AttachDisplaySessionEvents(fresh);
                if (fresh.AudioStartupError is { } audioErr)
                {
                    _app.Log($"[Audio] CoreDevice audio stream unavailable: {audioErr}");
                }
                _ = Task.Run(() => RunDisplayLockMonitorLoopAsync(fresh, _lifetimeCts.Token));
                if (_resumeAudioAfterMirrorPause)
                {
                    Trace.Step("src/Pages/Mirroring/ResumeMirrorFromMinimizeAsync.cs:71", "enter if");
                    _resumeAudioAfterMirrorPause = false;
                    StartAudioForwarding(_app.Preferences.Current);
                }
                _app.Log("[Session] Window restored: resumed mirror.");
                RaiseStateChanged();
                Trace.Step("src/Pages/Mirroring/ResumeMirrorFromMinimizeAsync.cs:77", "before await");
                await fresh.RequestKeyframeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Trace.Step("src/Pages/Mirroring/ResumeMirrorFromMinimizeAsync.cs:80", "enter catch");
                _isMirrorPaused = false;
                _app.Log($"[Session] Resume mirror from minimize failed: {ex.Message}");
                RaiseStateChanged();
            }
        }
        finally
        {
            Trace.Step("src/Pages/Mirroring/ResumeMirrorFromMinimizeAsync.cs:87", "enter finally");
            _transitionLock.Release();
        }
    }
}

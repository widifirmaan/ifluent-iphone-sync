using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.AppleProtocol;

namespace iFluent.Pages.Mirroring;

// Minimize-to-tray behavior: undim + unmute the iPhone, stop audio forwarding and the remote mirror session,
// while keeping the clipboard server and ANCS notification server running in the background.
public sealed partial class MirroringController
{
    // Proses ini dijalankan saat jendela ditutup (X) atau di-minimize.
    // Jika sesi remote aktif, iPhone di-undim dan di-unmute dulu, audio forwarding dihentikan, lalu tunnel ditutup.
    // Server clipboard dan ANCS tetap hidup (tidak di-dispose) supaya sinkronisasi tetap berjalan di tray.
    public async Task MinimizeToTrayAsync()
    {
        Trace.Step("src/Pages/Mirroring/MinimizeToTrayAsync.cs:17", "enter method");
        if (_app.IsShuttingDown)
        {
            Trace.Step("src/Pages/Mirroring/MinimizeToTrayAsync.cs:19", "enter if");
            return;
        }
        if (!await _transitionLock.WaitAsync(TimeSpan.FromMilliseconds(2500)).ConfigureAwait(false))
        {
            Trace.Step("src/Pages/Mirroring/MinimizeToTrayAsync.cs:23", "enter if");
            return;
        }
        try
        {
            Trace.Step("src/Pages/Mirroring/MinimizeToTrayAsync.cs:27", "enter try");
            _hasFirstVideoFrame = false;
            _isMirrorPaused = true;

            var displaySession = Interlocked.Exchange(ref _displaySession, null);
            if (displaySession is not null)
            {
                Trace.Step("src/Pages/Mirroring/MinimizeToTrayAsync.cs:33", "enter if");
                displaySession.AccessUnitReceived -= OnVideoAccessUnitReceived;
                displaySession.AudioAccessUnitReceived -= OnAudioAccessUnitReceived;
                try { await displaySession.DisposeAsync().ConfigureAwait(false); } catch { }
            }

            _resumeAudioAfterMirrorPause = _isAudioForwardedToPc;
            UnforwardAudio();

            if (Volatile.Read(ref _hid) is { } hid)
            {
                Trace.Step("src/Pages/Mirroring/MinimizeToTrayAsync.cs:42", "enter if");
                using var restoreCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1800));
                try
                {
                    if (hid.IsScreenDimmed)
                    {
                        if (await hid.UndimScreenAsync(ct: restoreCts.Token).ConfigureAwait(false))
                        {
                            _app.Log("[HID] Restored iPhone screen brightness (undimmed) for tray.");
                        }
                    }
                }
                catch (Exception ex)
                {
                    _app.Log($"[HID] Undim for tray failed: {ex.Message}");
                }
                try
                {
                    if (_isIphoneSilent)
                    {
                        await hid.PressButtonAsync(IndigoButtonKind.Mute, holdMs: 60, restoreCts.Token).ConfigureAwait(false);
                        _isIphoneSilent = false;
                        _app.Log("[HID] Unmuted iPhone for tray.");
                    }
                }
                catch (Exception ex)
                {
                    _app.Log($"[HID] Unmute for tray failed: {ex.Message}");
                }
            }

            // The tunnel/HID stay attached because the clipboard server keeps using the same session;
            // only the mirror stream and PC audio are stopped. ResumeMirrorFromMinimizeAsync restarts the stream.
            _presenter.ResetStream(preservePrivacyBlur: true);
            _app.Log("[Session] Minimized to tray: mirror paused, clipboard + notifications kept running.");
            RaiseStateChanged();
        }
        finally
        {
            Trace.Step("src/Pages/Mirroring/MinimizeToTrayAsync.cs:95", "enter finally");
            try { _transitionLock.Release(); } catch { }
        }
    }
}

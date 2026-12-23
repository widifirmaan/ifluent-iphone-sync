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
    // Proses ini menghentikan mirror + audio saat jendela di-minimize ke tray untuk menghemat baterai iPhone.
    public async Task PauseMirrorForMinimizeAsync()
    {
        Trace.Step("src/Pages/Mirroring/PauseMirrorForMinimizeAsync.cs:22", "enter method");
        if (_app.IsShuttingDown || _session is null || _isMirrorPaused)
        {
            Trace.Step("src/Pages/Mirroring/PauseMirrorForMinimizeAsync.cs:24", "enter if");
            return;
        }
        if (!await _transitionLock.WaitAsync(TimeSpan.FromMilliseconds(1500)).ConfigureAwait(false))
        {
            Trace.Step("src/Pages/Mirroring/PauseMirrorForMinimizeAsync.cs:28", "enter if");
            return;
        }
        try
        {
            Trace.Step("src/Pages/Mirroring/PauseMirrorForMinimizeAsync.cs:32", "enter try");
            if (_app.IsShuttingDown || _isMirrorPaused || _session is null)
            {
                Trace.Step("src/Pages/Mirroring/PauseMirrorForMinimizeAsync.cs:34", "enter if");
                return;
            }
            _isMirrorPaused = true;
            _resumeAudioAfterMirrorPause = _isAudioForwardedToPc;
            _hasFirstVideoFrame = false;

            UnforwardAudio();

            var displaySession = Interlocked.Exchange(ref _displaySession, null);
            if (displaySession is not null)
            {
                Trace.Step("src/Pages/Mirroring/PauseMirrorForMinimizeAsync.cs:45", "enter if");
                displaySession.AccessUnitReceived -= OnVideoAccessUnitReceived;
                displaySession.AudioAccessUnitReceived -= OnAudioAccessUnitReceived;
                try { await displaySession.DisposeAsync().ConfigureAwait(false); } catch { }
            }
            _presenter.ResetStream(preservePrivacyBlur: true);
            _app.Log("[Session] Window minimized: paused mirror and audio to save battery.");
            RaiseStateChanged();
        }
        finally
        {
            Trace.Step("src/Pages/Mirroring/PauseMirrorForMinimizeAsync.cs:55", "enter finally");
            _transitionLock.Release();
        }
    }
}

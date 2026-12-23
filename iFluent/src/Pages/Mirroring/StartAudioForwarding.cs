using iFluent.Services;

namespace iFluent.Pages.Mirroring;

// Starts PC audio output (AAC-ELD decode + waveOut) for the live display stream.
public sealed partial class MirroringController
{
    // Proses ini memulai decoder AAC-ELD + output waveOut PC dengan volume dari preferensi.
    // Jika stream audio CoreDevice tidak aktif atau waveOut gagal dibuka, status forwarding tetap false dan alasannya dicatat.
    private void StartAudioForwarding(AppPreferencesData prefs)
    {
        Trace.Step("src/Pages/Mirroring/StartAudioForwarding.cs:11", "enter method");
        if (_displaySession is not { IsAudioStreamActive: true })
        {
            _app.Log($"[Audio] CoreDevice audio stream unavailable: {_displaySession?.AudioStartupError ?? "inactive"}");
            return;
        }
        if (_isAudioForwardedToPc && _audioPresenter.IsActive)
        {
            Trace.Step("src/Pages/Mirroring/StartAudioForwarding.cs:18", "enter if");
            return;
        }

        _audioPresenter.VolumePercent = Math.Clamp(prefs.PcAudioVolumePercent, 0, 100);
        _audioPresenter.Muted = false;

        if (!_audioPresenter.Start())
        {
            Trace.Step("src/Pages/Mirroring/StartAudioForwarding.cs:26", "enter if");
            _app.Log($"[Audio] Failed to start PC audio output: {_audioPresenter.LastError ?? "unknown"}");
            _isAudioForwardedToPc = false;
            return;
        }

        _isAudioForwardedToPc = true;
        _app.Log("[Audio] Forwarding iPhone audio -> PC (48 kHz AAC-ELD).");
    }
}

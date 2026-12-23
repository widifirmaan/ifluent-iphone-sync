namespace iFluent.Pages.Mirroring;

// Stops PC audio forwarding (used on disconnect, minimize and audio toggle off).
public sealed partial class MirroringController
{
    // Proses ini menghentikan decoder + output audio PC dan mengosongkan flag forwarding.
    private void UnforwardAudio()
    {
        Trace.Step("src/Pages/Mirroring/UnforwardAudio.cs:8", "enter method");
        bool wasForwarded = _isAudioForwardedToPc;
        _isAudioForwardedToPc = false;
        _audioPresenter.Stop();
        if (wasForwarded)
        {
            Trace.Step("src/Pages/Mirroring/UnforwardAudio.cs:13", "enter if");
            _app.Log("[Audio] Stopped PC audio forwarding.");
        }
    }
}

namespace iFluent.Pages.Mirroring;

// Requests a fresh keyframe from the active video stream.
public sealed partial class MirroringController
{
    // Proses ini meminta keyframe baru dari stream video (misal setelah layar diam lama).
    public async Task RequestKeyframeAsync()
    {
        Trace.Step("src/Pages/Mirroring/RequestKeyframe.cs:8", "enter method");
        if (Volatile.Read(ref _displaySession) is { } display)
        {
            Trace.Step("src/Pages/Mirroring/RequestKeyframe.cs:11", "before await");
            await display.RequestKeyframeAsync().ConfigureAwait(false);
        }
    }
}

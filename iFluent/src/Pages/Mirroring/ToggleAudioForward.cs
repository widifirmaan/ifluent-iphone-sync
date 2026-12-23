namespace iFluent.Pages.Mirroring;

// Toggles forwarding iPhone audio to the PC speakers.
public sealed partial class MirroringController
{
    // Proses ini menyalakan atau mematikan forwarding audio iPhone -> PC.
    // Jika sesi atau stream audio belum siap, tidak ada yang dilakukan.
    public Task ToggleAudioForwardAsync()
    {
        Trace.Step("src/Pages/Mirroring/ToggleAudioForward.cs:9", "enter method");
        if (_session is null || _displaySession is null)
        {
            Trace.Step("src/Pages/Mirroring/ToggleAudioForward.cs:11", "enter if");
            return Task.CompletedTask;
        }

        if (_isAudioForwardedToPc)
        {
            Trace.Step("src/Pages/Mirroring/ToggleAudioForward.cs:16", "enter if");
            UnforwardAudio();
        }
        else
        {
            Trace.Step("src/Pages/Mirroring/ToggleAudioForward.cs:20", "enter else");
            StartAudioForwarding(_app.Preferences.Current);
        }

        RaiseStateChanged();
        return Task.CompletedTask;
    }
}

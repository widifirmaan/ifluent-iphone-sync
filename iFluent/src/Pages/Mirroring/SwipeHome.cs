namespace iFluent.Pages.Mirroring;

// Swipes up from the bottom to go to the iPhone home screen.
public sealed partial class MirroringController
{
    public Task SwipeHomeAsync() => _input.SwipeHomeAsync();
}

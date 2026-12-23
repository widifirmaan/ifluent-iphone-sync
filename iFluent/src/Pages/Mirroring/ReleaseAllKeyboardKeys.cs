namespace iFluent.Pages.Mirroring;

// Releases every keyboard modifier/key currently held on the iPhone HID surface.
public sealed partial class MirroringController
{
    public Task ReleaseAllKeyboardKeysAsync() => _input.ReleaseAllKeyboardKeysAsync();
}

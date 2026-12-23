namespace iFluent.Pages.Mirroring;

// Sends a single Windows virtual-key tap translated to a HID usage.
public sealed partial class MirroringController
{
    public Task SendKeyboardTapAsync(int virtualKey) => _input.SendKeyboardTapAsync(virtualKey);
}

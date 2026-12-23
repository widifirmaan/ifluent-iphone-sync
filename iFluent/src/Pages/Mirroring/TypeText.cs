namespace iFluent.Pages.Mirroring;

// Types a plain text string into the iPhone using HID keyboard reports.
public sealed partial class MirroringController
{
    public Task TypeTextAsync(string text) => _input.TypeTextAsync(text);
}

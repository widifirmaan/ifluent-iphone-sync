using IphoneFluent.AppleProtocol.Services;

namespace iFluent.Pages.Mirroring;

// Presses one Indigo hardware button (Home, Wake, PowerLock, Mute, VolumeUp, ...).
public sealed partial class MirroringController
{
    public Task PressButtonAsync(IndigoButtonKind button) => _input.PressButtonAsync(button);
}

using IphoneFluent.AppleProtocol.Lockdown;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.RemotePairing;
using IphoneFluent.AppleProtocol.RemoteXpc;
using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Tunnel;
using IphoneFluent.AppleProtocol.Usbmux;

namespace iFluent;

public sealed partial class PairingFlow
{
    private async Task EnsureDeveloperModeAsync(UsbDevice device, CancellationToken ct)
    {
        Trace.Step("src/EnsureDeveloperModeAsync.cs:14", "enter method");
        // Proses ini mengecek status Developer Mode lewat Lockdown lalu mencoba mengaktifkannya lewat AMFI.
        // Jika iPhone tetap OFF (perlu restart manual), user diminta menyalakan lewat Settings lalu Retry.
        Report(PairingStep.DeveloperMode, 30, $"Checking Developer Mode on {device.Info.Name}...");
        if (await TryEnableDeveloperModeAsync(device, ct).ConfigureAwait(false))
        {
            Trace.Step("src/EnsureDeveloperModeAsync.cs:19", "enter if");
            return;
        }

        throw new ActionRequiredException(
            "Enable Developer Mode on iPhone",
            $"Developer Mode is OFF on \"{device.Info.Name}\". Open Settings -> Privacy & Security -> Developer Mode on your iPhone, turn it ON, restart & unlock your iPhone while connected via USB, then click Retry.");
    }
}

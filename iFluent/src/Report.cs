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
    private void Report(PairingStep step, int percent, string message)
    {
        Trace.Step("src/Report.cs:14", "enter method");
        StepChanged?.Invoke(step, message);
        _progress?.Report(new PairingProgress(step, percent, message));
    }
}

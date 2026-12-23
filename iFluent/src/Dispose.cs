using IphoneFluent.AppleProtocol.RemoteXpc;
using IphoneFluent.AppleProtocol.Tunnel;

namespace IphoneFluent.AppleProtocol;

// Live tunnel + RSD session to an iPhone over either USB CoreDeviceProxy or Wi-Fi RemotePairing TLS-PSK.
public sealed partial class IphoneSession
{
    public void Dispose()
    {
        Trace.Step("src/Dispose.cs:10", "enter method");
        Tunnel.Dispose();
        try { _rsdRefreshLock.Dispose(); } catch { }
    }
}

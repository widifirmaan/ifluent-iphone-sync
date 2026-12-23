using IphoneFluent.AppleProtocol.RemoteXpc;
using IphoneFluent.AppleProtocol.Tunnel;

namespace IphoneFluent.AppleProtocol;

// Live tunnel + RSD session to an iPhone over either USB CoreDeviceProxy or Wi-Fi RemotePairing TLS-PSK.
public sealed partial class IphoneSession
{
    public async ValueTask DisposeAsync()
    {
        Trace.Step("src/DisposeAsync_1.cs:10", "enter method");
        Trace.Step("src/DisposeAsync_1.cs:11", "before await");
        await Tunnel.DisposeAsync().ConfigureAwait(false);
        try { _rsdRefreshLock.Dispose(); } catch { }
    }
}

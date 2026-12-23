using IphoneFluent.AppleProtocol.RemoteXpc;
using IphoneFluent.AppleProtocol.Tunnel;

namespace IphoneFluent.AppleProtocol;

// Live tunnel + RSD session to an iPhone over either USB CoreDeviceProxy or Wi-Fi RemotePairing TLS-PSK.
public sealed partial class IphoneSession : IAsyncDisposable, IDisposable
{
    private readonly SemaphoreSlim _rsdRefreshLock = new(1, 1);
    private long _lastRsdRefreshTickMs;

    public ConnectedDeviceInfo Device { get; }
    public UserspaceIpv6TunnelStack Tunnel { get; }
    public RsdHandshake Rsd { get; private set; }

    public IphoneSession(ConnectedDeviceInfo device, UserspaceIpv6TunnelStack tunnel, RsdHandshake rsd)
    {
        Trace.Step("src/IphoneSession.cs:17", "enter method");
        Device = device;
        Tunnel = tunnel;
        Rsd = rsd;
    }
}

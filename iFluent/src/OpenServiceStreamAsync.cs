using IphoneFluent.AppleProtocol.RemoteXpc;
using IphoneFluent.AppleProtocol.Tunnel;

namespace IphoneFluent.AppleProtocol;

// Live tunnel + RSD session to an iPhone over either USB CoreDeviceProxy or Wi-Fi RemotePairing TLS-PSK.
public sealed partial class IphoneSession
{
    public async Task<Stream> OpenServiceStreamAsync(string rsdServiceName, CancellationToken ct = default)
    {
        Trace.Step("src/OpenServiceStreamAsync.cs:10", "enter method");
        var svc = Rsd.GetRequiredService(rsdServiceName);
        try
        {
            Trace.Step("src/OpenServiceStreamAsync.cs:13", "enter try");
            return await Tunnel.OpenTcpStreamAsync(svc.Port, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
                                   Tunnel.Info.ServerRsdPort != 0 &&
                                   ex is IOException or TimeoutException)
        {
            Trace.Step("src/OpenServiceStreamAsync.cs:19", "enter catch");
            Trace.Step("src/OpenServiceStreamAsync.cs:20", "before await");
            await RefreshRsdAsync(ct).ConfigureAwait(false);
            var refreshedSvc = Rsd.GetRequiredService(rsdServiceName);
            return await Tunnel.OpenTcpStreamAsync(refreshedSvc.Port, ct).ConfigureAwait(false);
        }
    }
}

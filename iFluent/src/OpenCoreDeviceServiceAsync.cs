using IphoneFluent.AppleProtocol.RemoteXpc;
using IphoneFluent.AppleProtocol.Tunnel;

namespace IphoneFluent.AppleProtocol;

// Live tunnel + RSD session to an iPhone over either USB CoreDeviceProxy or Wi-Fi RemotePairing TLS-PSK.
public sealed partial class IphoneSession
{
    public async Task<CoreDeviceServiceClient> OpenCoreDeviceServiceAsync(string rsdServiceName, CancellationToken ct = default)
    {
        Trace.Step("src/OpenCoreDeviceServiceAsync.cs:10", "enter method");
        var stream = await OpenServiceStreamAsync(rsdServiceName, ct).ConfigureAwait(false);
        return await CoreDeviceServiceClient.CreateAsync(stream, ct).ConfigureAwait(false);
    }
}

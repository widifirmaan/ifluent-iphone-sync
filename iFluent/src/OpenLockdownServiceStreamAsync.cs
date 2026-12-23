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
    // The single place that knows a Lockdown service may require TLS (EnableServiceSsl).
    private static async Task<Stream> OpenLockdownServiceStreamAsync(
        uint deviceId, LockdownServiceEndpoint ep, PairingRecord pairRecord, CancellationToken ct)
    {
        Trace.Step("src/OpenLockdownServiceStreamAsync.cs:16", "enter method");
        Stream stream = await OpenUsbPortAsync(deviceId, ep.Port, ct).ConfigureAwait(false);
        if (!ep.EnableServiceSsl)
        {
            Trace.Step("src/OpenLockdownServiceStreamAsync.cs:19", "enter if");
            return stream;
        }

        try
        {
            Trace.Step("src/OpenLockdownServiceStreamAsync.cs:24", "enter try");
            return await LockdownClient.UpgradeToTlsAsync(stream, pairRecord, ct).ConfigureAwait(false);
        }
        catch
        {
            Trace.Step("src/OpenLockdownServiceStreamAsync.cs:28", "enter catch");
            Trace.Step("src/OpenLockdownServiceStreamAsync.cs:29", "before await");
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}

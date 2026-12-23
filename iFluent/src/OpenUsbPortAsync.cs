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
    private static async Task<Stream> OpenUsbPortAsync(uint deviceId, ushort port, CancellationToken ct)
    {
        Trace.Step("src/OpenUsbPortAsync.cs:14", "enter method");
        var mux = await UsbmuxClient.ConnectAsync(ct: ct).ConfigureAwait(false);
        try
        {
            Trace.Step("src/OpenUsbPortAsync.cs:17", "enter try");
            return await mux.ConnectToPortAsync(deviceId, port, ct).ConfigureAwait(false);
        }
        catch
        {
            Trace.Step("src/OpenUsbPortAsync.cs:21", "enter catch");
            mux.Dispose();
            throw;
        }
    }
}

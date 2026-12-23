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
    private static async Task DisposeQuietlyAsync(IDisposable? disposable, Stream? stream)
    {
        Trace.Step("src/DisposeQuietlyAsync.cs:14", "enter method");
        try { disposable?.Dispose(); } catch { }
        if (stream is not null)
        {
            Trace.Step("src/DisposeQuietlyAsync.cs:17", "enter if");
            try { await stream.DisposeAsync().ConfigureAwait(false); } catch { }
        }
    }
}

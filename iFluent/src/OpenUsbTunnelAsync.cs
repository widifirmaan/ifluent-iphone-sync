using IphoneFluent.AppleProtocol.Ddi;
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
    private async Task<(UserspaceIpv6TunnelStack Stack, RsdHandshake Rsd)> OpenUsbTunnelAsync(UsbDevice device, CancellationToken ct)
    {
        Trace.Step("src/OpenUsbTunnelAsync.cs:15", "enter method");
        // Proses ini memasang Personalized DDI (jika versi iOS memerlukannya), lalu membuka CoreDeviceProxy
        // lewat USB, melakukan handshake CDTunnel, dan memverifikasi RSD.
        // Jika salah satu tahap gagal, stack tunnel dibersihkan dan user diminta memeriksa internet / unlock iPhone.
        var ddiKind = DdiManager.SelectKindForIosVersion(device.Info.ProductVersion);
        UserspaceIpv6TunnelStack? stack = null;
        try
        {
            Trace.Step("src/OpenUsbTunnelAsync.cs:22", "enter try");
            if (ddiKind == DdiKind.Personalized)
            {
                Trace.Step("src/OpenUsbTunnelAsync.cs:24", "enter if");
                Trace.Step("src/OpenUsbTunnelAsync.cs:25", "before await");
                await MountPersonalizedDdiAsync(device, ct).ConfigureAwait(false);
            }

            Report(PairingStep.UsbTunnel, 82, "Opening CoreDevice USB tunnel...");
            var cdpEp = await device.Lockdown
                .StartServiceAsync(CoreDeviceProxyServiceName, device.Record.EscrowBag, ct).ConfigureAwait(false);
            Stream cdpStream = await OpenLockdownServiceStreamAsync(device.UsbDeviceId, cdpEp, device.Record, ct).ConfigureAwait(false);

            CdTunnel cdTunnel;
            try
            {
                Trace.Step("src/OpenUsbTunnelAsync.cs:35", "enter try");
                cdTunnel = await CdTunnel.HandshakeAsync(cdpStream, ct).ConfigureAwait(false);
            }
            catch
            {
                Trace.Step("src/OpenUsbTunnelAsync.cs:39", "enter catch");
                Trace.Step("src/OpenUsbTunnelAsync.cs:40", "before await");
                await cdpStream.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            stack = new UserspaceIpv6TunnelStack(cdTunnel);

            Report(PairingStep.UsbTunnel, 88, "Performing RemoteXPC RSD handshake...");
            await using var rsdStream = await stack.OpenTcpStreamAsync(cdTunnel.Info.ServerRsdPort, ct).ConfigureAwait(false);
            var rsd = await RsdHandshake.PerformAsync(rsdStream, ct).ConfigureAwait(false);

            if (ddiKind == DdiKind.Cryptex)
            {
                Trace.Step("src/OpenUsbTunnelAsync.cs:51", "enter if");
                Trace.Step("src/OpenUsbTunnelAsync.cs:52", "before await");
                await EnsureCryptexDdiInstalledAsync(stack, rsd, ct).ConfigureAwait(false);
            }

            return (stack, rsd);
        }
        catch (Exception ex)
        {
            Trace.Step("src/OpenUsbTunnelAsync.cs:58", "enter catch");
            if (stack is not null)
            {
                Trace.Step("src/OpenUsbTunnelAsync.cs:60", "enter if");
                Trace.Step("src/OpenUsbTunnelAsync.cs:61", "before await");
                await stack.DisposeAsync().ConfigureAwait(false);
            }
            if (ex is OperationCanceledException or ActionRequiredException)
            {
                Trace.Step("src/OpenUsbTunnelAsync.cs:64", "enter if");
                throw;
            }
            throw new ActionRequiredException(
                "Developer Image / CoreDevice Setup Failed",
                $"Failed to mount Developer Disk Image or open CoreDevice tunnel for \"{device.Info.Name}\". Unlock your iPhone, verify Windows has internet access for DDI download, and click Retry.",
                ex);
        }
    }
}

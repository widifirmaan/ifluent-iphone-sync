using IphoneFluent.AppleProtocol.RemoteXpc;
using IphoneFluent.AppleProtocol.Tunnel;

namespace IphoneFluent.AppleProtocol;

// Live tunnel + RSD session to an iPhone over either USB CoreDeviceProxy or Wi-Fi RemotePairing TLS-PSK.
public sealed partial class IphoneSession
{
    public async Task RefreshRsdAsync(CancellationToken ct = default)
    {
        Trace.Step("src/RefreshRsdAsync.cs:10", "enter method");
        if (Tunnel.Info.ServerRsdPort == 0)
        {
            Trace.Step("src/RefreshRsdAsync.cs:12", "enter if");
            return;
        }

        Trace.Step("src/RefreshRsdAsync.cs:16", "before await");
        await _rsdRefreshLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Trace.Step("src/RefreshRsdAsync.cs:18", "enter try");
            long now = Environment.TickCount64;
            if (_lastRsdRefreshTickMs > 0 && now - _lastRsdRefreshTickMs < 800)
            {
                Trace.Step("src/RefreshRsdAsync.cs:21", "enter if");
                return;
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
            await using var rsdStream = await Tunnel.OpenTcpStreamAsync(Tunnel.Info.ServerRsdPort, timeoutCts.Token)
                .ConfigureAwait(false);
            Rsd = await RsdHandshake.PerformAsync(rsdStream, timeoutCts.Token).ConfigureAwait(false);
            _lastRsdRefreshTickMs = Environment.TickCount64;
        }
        finally
        {
            Trace.Step("src/RefreshRsdAsync.cs:33", "enter finally");
            try { _rsdRefreshLock.Release(); } catch (ObjectDisposedException) { }
        }
    }
}

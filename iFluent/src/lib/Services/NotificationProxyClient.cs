using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.RemoteXpc;

namespace IphoneFluent.AppleProtocol.Services;

// Ported from pymobiledevice3 services/notification_proxy.py RemoteNotificationProxyService (GPL-3.0, commit 64bbc80).
// Talks to com.apple.mobile.notification_proxy.remote over RemoteXPC on an RSD tunnel.
public sealed class NotificationProxyClient : IAsyncDisposable, IDisposable
{
    public const string RsdServiceName = "com.apple.mobile.notification_proxy.remote";
    public const string InsecureRsdServiceName = "com.apple.mobile.insecure_notification_proxy.remote";

    private readonly RemoteXpcClient _xpc;
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private NotificationProxyClient(RemoteXpcClient xpc)
    {
        _xpc = xpc;
    }

    public static async Task<NotificationProxyClient> CreateAsync(Stream stream, CancellationToken ct = default)
    {
        var xpc = new RemoteXpcClient(stream);
        try
        {
            await xpc.DoHandshakeAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            xpc.Dispose();
            throw;
        }
        xpc.StartBackgroundPump();
        return new NotificationProxyClient(xpc);
    }

    public bool IsFaulted => _xpc.IsFaulted;

    public async Task ObserveAsync(string name, CancellationToken ct = default)
    {
        await SendAsync(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["Command"] = XpcObject.String("ObserveNotification"),
            ["Name"] = XpcObject.String(name)
        }, ct).ConfigureAwait(false);
    }

    public async Task PostAsync(string name, CancellationToken ct = default)
    {
        await SendAsync(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["Command"] = XpcObject.String("PostNotification"),
            ["Name"] = XpcObject.String(name)
        }, ct).ConfigureAwait(false);
    }

    public async Task<PlistValue> ReceiveAsync(CancellationToken ct = default) =>
        await _xpc.ReceiveRootAsync(ct).ConfigureAwait(false);

    private async Task SendAsync(Dictionary<string, XpcObject> message, CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _xpc.SendObjectAsync(XpcObject.Dict(message), expectReply: false, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public void Dispose() => _xpc.Dispose();

    public ValueTask DisposeAsync() => _xpc.DisposeAsync();
}

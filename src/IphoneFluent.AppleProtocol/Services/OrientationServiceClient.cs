using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.RemoteXpc;

namespace IphoneFluent.AppleProtocol.Services;

public enum RotationDirection
{
    Left,
    Right
}

public sealed record OrientationState(string Orientation, string NonFlatOrientation, bool IsLocked);

/// <summary>
/// Client for com.apple.coredevice.devicecontrol (screen orientation rotation).
/// </summary>
public sealed class OrientationServiceClient : IAsyncDisposable, IDisposable
{
    public const string RsdServiceName = "com.apple.coredevice.devicecontrol";

    private readonly IphoneSession? _session;
    private readonly SemaphoreSlim _rpcLock = new(1, 1);
    private RemoteXpcClient _xpc;
    private int _disposeStarted;

    private OrientationServiceClient(RemoteXpcClient xpc, IphoneSession? session)
    {
        _xpc = xpc;
        _session = session;
    }

    public static async Task<OrientationServiceClient> CreateAsync(Stream stream, CancellationToken ct = default)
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
        return new OrientationServiceClient(xpc, session: null);
    }

    public static async Task<OrientationServiceClient> CreateAsync(IphoneSession session, CancellationToken ct = default)
    {
        var stream = await session.OpenServiceStreamAsync(RsdServiceName, ct).ConfigureAwait(false);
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
        return new OrientationServiceClient(xpc, session);
    }

    public async Task<OrientationState> RotateAsync(RotationDirection direction, CancellationToken ct = default)
    {
        string dirStr = direction == RotationDirection.Left ? "left" : "right";
        var msg = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["featureIdentifier"] = XpcObject.String("com.apple.coredevice.feature.remote.devicecontrol.orientation"),
            ["messageType"] = XpcObject.String("OrientationRequest"),
            ["payload"] = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
            {
                ["rotate"] = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
                {
                    ["_0"] = XpcObject.String(dirStr)
                })
            })
        });

        await _rpcLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposeStarted) != 0)
            {
                throw new ObjectDisposedException(nameof(OrientationServiceClient));
            }
            PlistValue reply;
            try
            {
                if (_xpc.IsFaulted && _session is not null)
                {
                    await ReopenXpcLockedAsync(ct).ConfigureAwait(false);
                }

                await _xpc.SendObjectAsync(msg, expectReply: true, ct).ConfigureAwait(false);
                reply = await _xpc.ReceiveAsync(TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (_session is not null && !ct.IsCancellationRequested && ex is IOException or ObjectDisposedException or TimeoutException or OperationCanceledException)
            {
                await ReopenXpcLockedAsync(ct).ConfigureAwait(false);
                await _xpc.SendObjectAsync(msg, expectReply: true, ct).ConfigureAwait(false);
                reply = await _xpc.ReceiveAsync(TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
            }

            string orient = reply.Get("currentDeviceOrientation")?.AsString() ?? "portrait";
            string nonFlat = reply.Get("currentDeviceNonFlatOrientation")?.AsString() ?? orient;
            bool locked = reply.Get("currentDeviceOrientationLocked")?.AsBool() ?? false;
            return new OrientationState(orient, nonFlat, locked);
        }
        finally
        {
            _rpcLock.Release();
        }
    }

    private async Task ReopenXpcLockedAsync(CancellationToken ct)
    {
        if (_session is null || Volatile.Read(ref _disposeStarted) != 0)
        {
            return;
        }

        RemoteXpcClient old = _xpc;
        Stream freshStream = await _session.OpenServiceStreamAsync(RsdServiceName, ct).ConfigureAwait(false);
        RemoteXpcClient freshXpc;
        try
        {
            freshXpc = new RemoteXpcClient(freshStream);
            await freshXpc.DoHandshakeAsync(ct).ConfigureAwait(false);
            freshXpc.StartBackgroundPump();
        }
        catch
        {
            try { await freshStream.DisposeAsync().ConfigureAwait(false); } catch { }
            throw;
        }
        _xpc = freshXpc;
        await old.DisposeAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
        {
            return;
        }
        _xpc.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
        {
            return;
        }
        await _xpc.DisposeAsync().ConfigureAwait(false);
    }
}

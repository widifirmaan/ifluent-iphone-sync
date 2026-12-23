using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IphoneFluent.AppleProtocol.Plist;

namespace IphoneFluent.AppleProtocol.RemoteXpc;

// Full HTTP/2 + XPC framing client compatible with Apple remoted, CoreDevice services, cryptexd, and RemotePairing over RemoteXPC.
public sealed class RemoteXpcClient : IAsyncDisposable, IDisposable
{
    public const uint RootChannel = 1;
    public const uint ReplyChannel = 3;
    private const long DefaultWindow = 65535;
    private const int MaxFramePayload = 16384;

    private readonly Stream _stream;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _readLock = new(1, 1);
    private readonly object _stateLock = new();
    private readonly object _partialLock = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Dictionary<uint, Queue<byte[]>> _streamQueues = new();
    private readonly Dictionary<uint, List<TaskCompletionSource>> _dataWaiters = new();
    private readonly List<TaskCompletionSource> _windowWaiters = new();
    private readonly Dictionary<uint, ByteQueue> _partialXpc = new();
    private readonly Dictionary<uint, long> _streamQueueBytes = new();
    private readonly Dictionary<uint, long> _streamSendWindows = new();
    private readonly HashSet<uint> _finishedFileTransferStreams = new();
    private readonly Dictionary<long, TaskCompletionSource<bool>> _pingAckWaiters = new();
    private readonly ByteQueue _recvBuffer = new();
    private readonly byte[] _readScratch = new byte[16384];
    private const long MaxQueuedStreamBytes = 16L * 1024 * 1024;
    private const int MaxRecvBufferBytes = 4 * 1024 * 1024;

    private long _connSendWindow = DefaultWindow;
    private long _peerInitialWindow = DefaultWindow;
    private ulong _rootMessageId = 1;
    private long _nextPingToken = 1;
    private uint _nextOutboundFileStream = 5;
    private int _pumpStarted;
    private Task? _pumpTask;
    private Exception? _faultException;
    private long _pingAcksSent;
    private long _windowUpdatesSent;
    private bool _disposed;
    private int _disposeStarted;

    public RemoteXpcClient(Stream stream)
    {
        _stream = stream;
    }

    // Upstream generate_host_id(): uppercase UUIDv3 (namespace DNS) of the machine hostname.
    private static Guid DeterministicHostUuid()
    {
        using var md5 = System.Security.Cryptography.MD5.Create();
        byte[] nameBytes = System.Text.Encoding.UTF8.GetBytes(Environment.MachineName);
        byte[] namespaceBytes = new Guid("6ba7b810-9dad-11d1-80b4-00c04fd430c8").ToByteArray(bigEndian: true);
        byte[] hash = md5.ComputeHash([.. namespaceBytes, .. nameBytes]);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash, bigEndian: true);
    }

    public bool IsFaulted => Volatile.Read(ref _faultException) is not null;
    public string? FaultReason => _faultException?.Message;
    public long PingAcksSent => Interlocked.Read(ref _pingAcksSent);
    public long WindowUpdatesSent => Interlocked.Read(ref _windowUpdatesSent);

    // Starts a dedicated background HTTP/2 reader loop so incoming PINGs, SETTINGS, WINDOW_UPDATEs, GOAWAYs, and server XPC messages are handled continuously even when no caller is actively blocked in ReceiveAsync.
    public void StartBackgroundPump()
    {
        if (_disposed || Interlocked.CompareExchange(ref _pumpStarted, 1, 0) != 0)
        {
            return;
        }

        _pumpTask = Task.Run(BackgroundPumpLoopAsync);
    }

    public async Task SendPingAsync(CancellationToken ct = default)
    {
        byte[] opaque = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(opaque, Environment.TickCount64);
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfFaulted();
            await _stream.WriteAsync(Http2Codec.SerializePing(opaque, flags: 0x00), ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    // Sends an HTTP/2 PING and waits for the peer's PING ACK (requires background pump running), acting as a deterministic TCP RTT barrier so prior one-way XPC frames have landed at iOS. Returns measured round-trip time in milliseconds, or null when pump is inactive or timed out.
    public async Task<long?> PingAndMeasureRttMsAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        if (_disposed || IsFaulted || Volatile.Read(ref _pumpStarted) == 0)
        {
            return null;
        }

        long token = Interlocked.Increment(ref _nextPingToken);
        byte[] opaque = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(opaque, token);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_stateLock)
        {
            if (_faultException is not null || _disposed)
            {
                return null;
            }
            _pingAckWaiters[token] = tcs;
        }

        long startTick = Environment.TickCount64;
        try
        {
            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ThrowIfFaulted();
                await _stream.WriteAsync(Http2Codec.SerializePing(opaque, flags: 0x00), ct).ConfigureAwait(false);
                await _stream.FlushAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            bool acked = await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            return acked ? Math.Max(0, Environment.TickCount64 - startTick) : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            lock (_stateLock)
            {
                _pingAckWaiters.Remove(token);
            }
        }
    }

    public async Task DoHandshakeAsync(CancellationToken ct = default)
    {
        // Ported from pymobiledevice3 remote/remotexpc.py _do_handshake (commit 64bbc80):
        //   HTTP/2 preface, SETTINGS (MAX_CONCURRENT_STREAMS=100, INITIAL_WINDOW_SIZE=16 MiB),
        //   WINDOW_UPDATE(0, 16 MiB - 65535), Headers#1, Data#1(empty init request),
        //   Headers#3, Data#1(term flags 0x0201), Data#3(INIT_HANDSHAKE), then wait for the peer's
        //   SETTINGS frame and ACK it. The receiving daemon rejects connections whose frame order
        //   differs ("Invalid or missing remote device connection version flags").
        const uint InitialWindowSize = 16 * 1024 * 1024;
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await _stream.WriteAsync(Http2Codec.ClientPreface, ct).ConfigureAwait(false);
                await _stream.WriteAsync(Http2Codec.SerializeSettings([
                    new Http2Setting(Http2SettingId.MaxConcurrentStreams, 100),
                    new Http2Setting(Http2SettingId.InitialWindowSize, InitialWindowSize)
                ]), ct).ConfigureAwait(false);
                await _stream.WriteAsync(Http2Codec.SerializeWindowUpdate(0, InitialWindowSize - 65535), ct).ConfigureAwait(false);
                await _stream.WriteAsync(Http2Codec.SerializeHeaders(RootChannel), ct).ConfigureAwait(false);

                // Upstream create_xpc_wrapper({}) sets ALWAYS_SET only (DATA_PRESENT is set only for
                // non-empty dicts), while still carrying the empty dictionary payload.
                var initRequest = new XpcMessage(XpcFlags.AlwaysSet, _rootMessageId, XpcObject.Dict()).Encode();
                await SendHttp2DataWithWriteLockAsync(RootChannel, initRequest, false, ct).ConfigureAwait(false);

                await _stream.WriteAsync(Http2Codec.SerializeHeaders(ReplyChannel), ct).ConfigureAwait(false);
                var termFlags = new XpcMessage((XpcFlags)0x0201, _rootMessageId, null).Encode();
                await SendHttp2DataWithWriteLockAsync(RootChannel, termFlags, false, ct).ConfigureAwait(false);
                var replyInit = new XpcMessage(XpcFlags.InitHandshake | XpcFlags.AlwaysSet, _rootMessageId, null).Encode();
                await SendHttp2DataWithWriteLockAsync(ReplyChannel, replyInit, false, ct).ConfigureAwait(false);
                await _stream.FlushAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }
        finally
        {
            _sendLock.Release();
        }

        // Wait for the peer's SETTINGS frame (ignoring flow-control frames before it), then ACK it.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
        await WaitForPeerSettingsAsync(timeoutCts.Token).ConfigureAwait(false);
        await WriteFrameDirectAsync(Http2Codec.SerializeSettings([], flags: 0x01, streamId: 0), ct).ConfigureAwait(false);
    }

    private async Task WaitForPeerSettingsAsync(CancellationToken ct)
    {
        // Read frames directly until the peer SETTINGS arrives; DataFrames are buffered for later.
        while (true)
        {
            if (!Http2Codec.TryParseFrame(_recvBuffer.Span, out var frame, out int consumed))
            {
                int n = await _stream.ReadAsync(_readScratch, ct).ConfigureAwait(false);
                if (n == 0)
                {
                    throw new EndOfStreamException("RemoteXPC transport closed during handshake.");
                }
                _recvBuffer.Append(_readScratch.AsSpan(0, n));
                continue;
            }
            _recvBuffer.Consume(consumed);
            switch (frame)
            {
                case Http2Frame.SettingsFrame sf:
                    return;
                case Http2Frame.WindowUpdateFrame wu:
                    lock (_stateLock)
                    {
                        if (wu.StreamId == 0) _connSendWindow += wu.IncrementSize;
                        else _streamSendWindows[wu.StreamId] = GetStreamSendWindowLocked(wu.StreamId) + wu.IncrementSize;
                        WakeWaitersLocked(_windowWaiters);
                    }
                    break;
                case Http2Frame.DataFrame df:
                    // Queue for the normal receive path.
                    lock (_stateLock)
                    {
                        if (!_streamQueues.TryGetValue(df.StreamId, out var q))
                        {
                            q = new Queue<byte[]>();
                            _streamQueues[df.StreamId] = q;
                        }
                        q.Enqueue(df.Payload);
                    }
                    break;
                case Http2Frame.GoAwayFrame:
                    throw new IOException("iPhone closed the RemoteXPC connection (GOAWAY) during handshake.");
            }
        }
    }

    public async Task SendDeviceHandshakeAsync(CancellationToken ct = default)
    {
        const ulong RemoteXpcVersionFlags = 0x0100_0000_0000_0006;
        // Ported from pymobiledevice3 remote/remotexpc.py send_device_handshake (commit 64bbc80):
        // the UUID must be stable for this host (default_handshake_uuid = uuid.UUID(host_id from
        // uuid3(NAMESPACE_DNS, hostname))) so iOS's remoted does not re-attach and reset service
        // listeners on reconnect.
        var obj = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["MessageType"] = XpcObject.String("Handshake"),
            ["MessagingProtocolVersion"] = XpcObject.UInt64(7),
            ["UUID"] = XpcObject.Uuid(DeterministicHostUuid()),
            ["Properties"] = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
            {
                ["RemoteXPCVersionFlags"] = XpcObject.UInt64(RemoteXpcVersionFlags),
                ["SensitivePropertiesVisible"] = XpcObject.Bool(true)
            }),
            ["Services"] = XpcObject.Dict()
        });
        await SendObjectAsync(obj, expectReply: false, ct).ConfigureAwait(false);
    }

    public async Task SendObjectAsync(
        XpcObject obj,
        bool expectReply = true,
        CancellationToken ct = default,
        Action<long, long>? onSendProgress = null)
    {
        var flags = XpcFlags.DataFlag | XpcFlags.AlwaysSet;
        if (expectReply)
        {
            flags |= XpcFlags.WantingReply;
        }
        // RemoteXPC numbers each side's messages with its own parity, stepping by two: the
        // initiator's are odd, the listener's even. Advance after each root-channel message.
        ulong messageId = _rootMessageId;
        _rootMessageId = (_rootMessageId + 1) | 1;

        byte[] payload = new XpcMessage(flags, messageId, obj).Encode();

        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ThrowIfFaulted();
                await SendHttp2DataWithWriteLockAsync(RootChannel, payload, endStream: false, ct, onSendProgress)
                    .ConfigureAwait(false);
                await _stream.FlushAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public async Task<PlistValue> ReceiveAsync(
        TimeSpan? timeout = null,
        CancellationToken ct = default,
        long? expectedBytes = null,
        Action<long, long>? onReceiveProgress = null)
    {
        TimeSpan timeoutValue = timeout ?? TimeSpan.FromSeconds(30);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeoutValue != Timeout.InfiniteTimeSpan)
        {
            cts.CancelAfter(timeoutValue);
        }
        try
        {
            return await ReceiveFromChannelAsync(ReplyChannel, cts.Token, expectedBytes, onReceiveProgress)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // A timed-out request may still receive a late reply on the uncorrelated ReplyChannel.
            // Poison the client so follow-up calls cannot consume that stale reply as their own.
            var timeoutEx = new TimeoutException($"Timed out waiting for RemoteXPC reply after {timeoutValue}.");
            MarkFaulted(timeoutEx);
            throw new TimeoutException(timeoutEx.Message, timeoutEx);
        }
    }

    public Task<PlistValue> ReceiveRootAsync(CancellationToken ct = default) =>
        ReceiveFromChannelAsync(RootChannel, ct);

    public async Task SendFileTransferAsync(
        ulong transferId,
        ReadOnlyMemory<byte> data,
        Action<int, int>? onProgress = null,
        CancellationToken ct = default)
    {
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ThrowIfFaulted();
                uint streamId = _nextOutboundFileStream;
                _nextOutboundFileStream += 2;
                lock (_stateLock)
                {
                    _finishedFileTransferStreams.Add(streamId);
                }

                await _stream.WriteAsync(Http2Codec.SerializeHeaders(streamId), ct).ConfigureAwait(false);
                byte[] preamble = new XpcMessage(XpcFlags.FileTxStreamRequest | XpcFlags.AlwaysSet, transferId, null).Encode();
                await SendHttp2DataWithWriteLockAsync(streamId, preamble, endStream: false, ct).ConfigureAwait(false);

                int total = data.Length;
                onProgress?.Invoke(0, total);

                if (total > 0)
                {
                    const int chunkSize = 64 * 1024;
                    int sent = 0;
                    while (sent < total)
                    {
                        int take = Math.Min(chunkSize, total - sent);
                        await SendHttp2DataWithWriteLockAsync(streamId, data.Slice(sent, take).ToArray(), endStream: false, ct)
                            .ConfigureAwait(false);
                        sent += take;
                        onProgress?.Invoke(sent, total);
                    }
                }

                await SendHttp2DataWithWriteLockAsync(streamId, [], endStream: true, ct).ConfigureAwait(false);
                await _stream.FlushAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public async IAsyncEnumerable<byte[]> ReadFileChunksAsync(
        long totalSize,
        uint fileIndex,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        uint streamId = (fileIndex + 1) * 2;
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ThrowIfFaulted();
                await _stream.WriteAsync(Http2Codec.SerializeHeaders(streamId), ct).ConfigureAwait(false);
                byte[] openWrapper = new XpcMessage(XpcFlags.AlwaysSet | XpcFlags.FileTxStreamResponse, 0, null).Encode();
                await SendHttp2DataWithWriteLockAsync(streamId, openWrapper, endStream: false, ct).ConfigureAwait(false);
                await _stream.FlushAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }
        finally
        {
            _sendLock.Release();
        }

        long got = 0;
        while (got < totalSize)
        {
            byte[] chunk = await ReadRawStreamChunkAsync(streamId, ct).ConfigureAwait(false);
            ReadOnlyMemory<byte> slice = StripXpcWrapperPrefix(chunk, out bool stripped);
            if (stripped && slice.Length == 0)
            {
                continue;
            }
            if (slice.Length == 0)
            {
                continue;
            }
            got += slice.Length;
            yield return slice.ToArray();
        }
    }

    private async Task<PlistValue> ReceiveFromChannelAsync(
        uint channel,
        CancellationToken ct,
        long? expectedBytes = null,
        Action<long, long>? onReceiveProgress = null)
    {
        long receivedBytes = 0;
        if (onReceiveProgress is not null && expectedBytes is > 0)
        {
            onReceiveProgress(0, expectedBytes.Value);
        }

        while (true)
        {
            if (TryDequeueXpcMessage(channel, out var xpcMsg))
            {
                if (xpcMsg!.Body is null)
                {
                    continue;
                }
                if (xpcMsg.Body.Kind == XpcKind.Dictionary && xpcMsg.Body.DictValue!.Count == 0)
                {
                    continue;
                }
                if (onReceiveProgress is not null && expectedBytes is > 0)
                {
                    onReceiveProgress(expectedBytes.Value, expectedBytes.Value);
                }
                return xpcMsg.Body.ToPlist();
            }

            byte[] chunk = await ReadRawStreamChunkAsync(channel, ct).ConfigureAwait(false);
            receivedBytes += chunk.Length;
            if (onReceiveProgress is not null && expectedBytes is > 0)
            {
                onReceiveProgress(Math.Min(receivedBytes, expectedBytes.Value), expectedBytes.Value);
            }
            lock (_partialLock)
            {
                if (!_partialXpc.TryGetValue(channel, out var buf))
                {
                    buf = new ByteQueue();
                    _partialXpc[channel] = buf;
                }
                buf.Append(chunk);
                if (buf.Count > XpcMessage.MaxBodyBytes + XpcMessage.HeaderSize)
                {
                    _partialXpc.Remove(channel);
                    throw new IOException("Incoming XPC message exceeds size limit.");
                }
            }
        }
    }

    private bool TryDequeueXpcMessage(uint channel, out XpcMessage? message)
    {
        message = null;
        lock (_partialLock)
        {
            if (!_partialXpc.TryGetValue(channel, out var buf) || buf.Count == 0)
            {
                return false;
            }
            if (XpcMessage.TryDecode(buf.Span, out message, out int consumed))
            {
                buf.Consume(consumed);
                if (buf.Count == 0)
                {
                    _partialXpc.Remove(channel);
                }
                return true;
            }
            return false;
        }
    }

    private async Task<byte[]> ReadRawStreamChunkAsync(uint streamId, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();

            TaskCompletionSource? waiterTcs = null;
            List<TaskCompletionSource>? waiterList = null;
            lock (_stateLock)
            {
                if (_streamQueues.TryGetValue(streamId, out var q) && q.Count > 0)
                {
                    byte[] queued = q.Dequeue();
                    DecrementQueueBytesLocked(streamId, queued.Length);
                    return queued;
                }

                ThrowIfFaultedLocked();

                if (Volatile.Read(ref _pumpStarted) != 0)
                {
                    if (!_dataWaiters.TryGetValue(streamId, out waiterList))
                    {
                        waiterList = new List<TaskCompletionSource>();
                        _dataWaiters[streamId] = waiterList;
                    }
                    waiterTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    waiterList.Add(waiterTcs);
                }
            }

            if (waiterTcs is not null)
            {
                try
                {
                    await waiterTcs.Task.WaitAsync(ct).ConfigureAwait(false);
                }
                finally
                {
                    if (!waiterTcs.Task.IsCompleted && waiterList is not null)
                    {
                        lock (_stateLock)
                        {
                            waiterList.Remove(waiterTcs);
                        }
                    }
                }
                continue;
            }

            await _readLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                lock (_stateLock)
                {
                    if (_streamQueues.TryGetValue(streamId, out var q) && q.Count > 0)
                    {
                        byte[] queued = q.Dequeue();
                        DecrementQueueBytesLocked(streamId, queued.Length);
                        return queued;
                    }
                    ThrowIfFaultedLocked();
                }

                if (Volatile.Read(ref _pumpStarted) == 0)
                {
                    await PumpSingleFrameAsync(ct).ConfigureAwait(false);
                }
            }
            finally
            {
                _readLock.Release();
            }
        }
    }

    // Caller holds _writeLock on entry and still holds it on return (temporarily releasing only if blocked on HTTP/2 flow control).
    private async Task SendHttp2DataWithWriteLockAsync(
        uint streamId,
        byte[] payload,
        bool endStream,
        CancellationToken ct,
        Action<long, long>? onProgress = null)
    {
        if (payload.Length == 0)
        {
            byte[] emptyFrame = Http2Codec.SerializeData(streamId, [], endStream);
            await _stream.WriteAsync(emptyFrame, ct).ConfigureAwait(false);
            return;
        }

        onProgress?.Invoke(0, payload.Length);
        int offset = 0;
        try
        {
            while (offset < payload.Length)
            {
                int take = 0;
                TaskCompletionSource? winTcs = null;
                lock (_stateLock)
                {
                    ThrowIfFaultedLocked();
                    long available = Math.Min(_connSendWindow, GetStreamSendWindowLocked(streamId));
                    if (available > 0)
                    {
                        take = (int)Math.Min(Math.Min(MaxFramePayload, payload.Length - offset), available);
                    }
                    else if (Volatile.Read(ref _pumpStarted) != 0)
                    {
                        winTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        _windowWaiters.Add(winTcs);
                    }
                }

                if (take == 0)
                {
                    await _stream.FlushAsync(ct).ConfigureAwait(false);
                    _writeLock.Release();
                    try
                    {
                        if (winTcs is not null)
                        {
                            try
                            {
                                await winTcs.Task.WaitAsync(ct).ConfigureAwait(false);
                            }
                            finally
                            {
                                if (!winTcs.Task.IsCompleted)
                                {
                                    lock (_stateLock)
                                    {
                                        _windowWaiters.Remove(winTcs);
                                    }
                                }
                            }
                        }
                        else
                        {
                            await _readLock.WaitAsync(ct).ConfigureAwait(false);
                            try
                            {
                                await PumpSingleFrameAsync(ct).ConfigureAwait(false);
                            }
                            finally
                            {
                                _readLock.Release();
                            }
                        }
                    }
                    finally
                    {
                        await _writeLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    continue;
                }

                bool isLast = endStream && (offset + take == payload.Length);
                byte[] frame = Http2Codec.SerializeData(streamId, payload.AsSpan(offset, take), isLast);
                await _stream.WriteAsync(frame, ct).ConfigureAwait(false);

                lock (_stateLock)
                {
                    _connSendWindow -= take;
                    _streamSendWindows[streamId] = GetStreamSendWindowLocked(streamId) - take;
                }
                offset += take;
                onProgress?.Invoke(offset, payload.Length);
            }
        }
        catch (Exception ex) when (offset > 0 || ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
        {
            MarkFaulted(ex);
            throw;
        }
    }

    private long GetStreamSendWindowLocked(uint streamId)
    {
        if (!_streamSendWindows.TryGetValue(streamId, out long win))
        {
            win = _peerInitialWindow;
            _streamSendWindows[streamId] = win;
        }
        return win;
    }

    private async Task BackgroundPumpLoopAsync()
    {
        try
        {
            while (!_disposeCts.IsCancellationRequested)
            {
                await _readLock.WaitAsync(_disposeCts.Token).ConfigureAwait(false);
                try
                {
                    await PumpSingleFrameAsync(_disposeCts.Token).ConfigureAwait(false);
                }
                finally
                {
                    _readLock.Release();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            MarkFaulted(ex);
        }
    }

    private async Task PumpSingleFrameAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                if (Http2Codec.TryParseFrame(_recvBuffer.Span, out var frame, out int consumed))
                {
                    _recvBuffer.Consume(consumed);
                    await HandleInboundFrameAsync(frame!, ct).ConfigureAwait(false);
                    return;
                }

                int n = await _stream.ReadAsync(_readScratch, ct).ConfigureAwait(false);
                if (n == 0)
                {
                    throw new EndOfStreamException("RemoteXPC HTTP/2 transport closed by iPhone.");
                }
                _recvBuffer.Append(_readScratch.AsSpan(0, n));
                if (_recvBuffer.Count > MaxRecvBufferBytes)
                {
                    throw new IOException("RemoteXPC receive buffer exceeded size limit.");
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MarkFaulted(ex);
            throw;
        }
    }

    private async Task HandleInboundFrameAsync(Http2Frame frame, CancellationToken ct)
    {
        switch (frame)
        {
            case Http2Frame.SettingsFrame sf when (sf.Flags & 0x01) == 0:
                lock (_stateLock)
                {
                    foreach (var s in sf.Settings)
                    {
                        if (s.Id == Http2SettingId.InitialWindowSize)
                        {
                            long delta = (long)s.Value - _peerInitialWindow;
                            _peerInitialWindow = s.Value;
                            foreach (uint sid in _streamSendWindows.Keys.ToList())
                            {
                                _streamSendWindows[sid] += delta;
                            }
                        }
                    }
                    WakeWaitersLocked(_windowWaiters);
                }
                await WriteFrameDirectAsync(Http2Codec.SerializeSettings([], flags: 0x01, streamId: sf.StreamId), ct)
                    .ConfigureAwait(false);
                break;

            case Http2Frame.PingFrame pf when (pf.Flags & 0x01) == 0:
                await WriteFrameDirectAsync(Http2Codec.SerializePing(pf.OpaqueData, flags: 0x01), ct)
                    .ConfigureAwait(false);
                Interlocked.Increment(ref _pingAcksSent);
                break;

            case Http2Frame.PingFrame pf when (pf.Flags & 0x01) != 0:
                if (pf.OpaqueData.Length == 8)
                {
                    long token = BinaryPrimitives.ReadInt64LittleEndian(pf.OpaqueData);
                    lock (_stateLock)
                    {
                        if (_pingAckWaiters.Remove(token, out var waiter))
                        {
                            waiter.TrySetResult(true);
                        }
                    }
                }
                break;

            case Http2Frame.WindowUpdateFrame wu:
                lock (_stateLock)
                {
                    if (wu.StreamId == 0)
                    {
                        _connSendWindow += wu.IncrementSize;
                    }
                    else
                    {
                        _streamSendWindows[wu.StreamId] = GetStreamSendWindowLocked(wu.StreamId) + wu.IncrementSize;
                    }
                    WakeWaitersLocked(_windowWaiters);
                }
                break;

            case Http2Frame.RstStreamFrame rst:
                bool expectedClose;
                lock (_stateLock)
                {
                    expectedClose = _finishedFileTransferStreams.Remove(rst.StreamId);
                }
                if (!expectedClose)
                {
                    throw new IOException($"RemoteXPC HTTP/2 stream {rst.StreamId} reset (error={rst.ErrorCode}).");
                }
                break;

            case Http2Frame.GoAwayFrame ga:
                throw new IOException($"RemoteXPC HTTP/2 GOAWAY (error={ga.ErrorCode}): {ga.DebugData}");

            case Http2Frame.DataFrame df:
                bool queueOverflow = false;
                lock (_stateLock)
                {
                    if (!_streamQueues.TryGetValue(df.StreamId, out var q))
                    {
                        q = new Queue<byte[]>();
                        _streamQueues[df.StreamId] = q;
                    }
                    long queuedBytes = _streamQueueBytes.GetValueOrDefault(df.StreamId) + df.Payload.Length;
                    if (queuedBytes > MaxQueuedStreamBytes)
                    {
                        queueOverflow = true;
                    }
                    else
                    {
                        _streamQueueBytes[df.StreamId] = queuedBytes;
                        q.Enqueue(df.Payload);
                        if (_dataWaiters.TryGetValue(df.StreamId, out var waiters))
                        {
                            WakeWaitersLocked(waiters);
                        }
                    }
                }
                if (queueOverflow)
                {
                    throw new IOException("RemoteXPC stream queue exceeded size limit.");
                }
                if (df.Payload.Length > 0)
                {
                    uint len = (uint)df.Payload.Length;
                    await WriteFramesDirectAsync(
                        Http2Codec.SerializeWindowUpdate(0, len),
                        Http2Codec.SerializeWindowUpdate(df.StreamId, len),
                        ct).ConfigureAwait(false);
                    Interlocked.Add(ref _windowUpdatesSent, 2);
                }
                break;
        }
    }

    private async Task WriteFrameDirectAsync(byte[] frame, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            await _stream.WriteAsync(frame, ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task WriteFramesDirectAsync(byte[] f1, byte[] f2, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            await _stream.WriteAsync(f1, ct).ConfigureAwait(false);
            await _stream.WriteAsync(f2, ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private void DecrementQueueBytesLocked(uint streamId, int length)
    {
        long remaining = _streamQueueBytes.GetValueOrDefault(streamId) - length;
        if (remaining > 0)
        {
            _streamQueueBytes[streamId] = remaining;
        }
        else
        {
            _streamQueueBytes.Remove(streamId);
        }
    }

    private sealed class ByteQueue
    {
        private byte[] _buf = [];
        private int _start;
        private int _end;

        public int Count => _end - _start;
        public ReadOnlySpan<byte> Span => _buf.AsSpan(_start, _end - _start);

        public void Append(ReadOnlySpan<byte> chunk)
        {
            if (chunk.IsEmpty)
            {
                return;
            }
            if (_start > 0 && _end + chunk.Length > _buf.Length)
            {
                int count = _end - _start;
                Buffer.BlockCopy(_buf, _start, _buf, 0, count);
                _start = 0;
                _end = count;
            }
            if (_end + chunk.Length > _buf.Length)
            {
                int required = _end + chunk.Length;
                int newCapacity = Math.Max(required, _buf.Length == 0 ? 4096 : _buf.Length * 2);
                byte[] next = new byte[newCapacity];
                Buffer.BlockCopy(_buf, _start, next, 0, _end - _start);
                _end -= _start;
                _start = 0;
                _buf = next;
            }
            chunk.CopyTo(_buf.AsSpan(_end));
            _end += chunk.Length;
        }

        public void Consume(int count)
        {
            _start += count;
            if (_start >= _end)
            {
                _start = 0;
                _end = 0;
            }
            else if (_start > 65536 && _start * 2 >= _end)
            {
                int remaining = _end - _start;
                Buffer.BlockCopy(_buf, _start, _buf, 0, remaining);
                _end = remaining;
                _start = 0;
            }
        }
    }

    private void ThrowIfFaulted()
    {
        if (Volatile.Read(ref _faultException) is { } ex)
        {
            throw new IOException($"RemoteXPC connection is closed: {ex.Message}", ex);
        }
    }

    private void ThrowIfFaultedLocked()
    {
        if (_faultException is not null)
        {
            throw new IOException($"RemoteXPC connection is closed: {_faultException.Message}", _faultException);
        }
    }

    private void MarkFaulted(Exception ex)
    {
        lock (_stateLock)
        {
            _faultException ??= ex;
            WakeWaitersLocked(_windowWaiters);
            foreach (var list in _dataWaiters.Values)
            {
                WakeWaitersLocked(list);
            }
            foreach (var waiter in _pingAckWaiters.Values)
            {
                waiter.TrySetResult(false);
            }
            _pingAckWaiters.Clear();
        }
    }

    private static void WakeWaitersLocked(List<TaskCompletionSource> waiters)
    {
        if (waiters.Count == 0) return;
        foreach (var tcs in waiters)
        {
            tcs.TrySetResult();
        }
        waiters.Clear();
    }

    private static ReadOnlyMemory<byte> StripXpcWrapperPrefix(byte[] buf, out bool stripped)
    {
        stripped = false;
        if (buf.Length < XpcMessage.HeaderSize)
        {
            return buf;
        }
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0, 4));
        if (magic != XpcMessage.Magic)
        {
            return buf;
        }
        ulong bodyLen = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(8, 8));
        ulong wrapperLen = XpcMessage.HeaderSize + bodyLen;
        if ((ulong)buf.Length < wrapperLen)
        {
            return buf;
        }
        stripped = true;
        return buf.AsMemory((int)wrapperLen);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
        {
            return;
        }
        _disposed = true;
        _disposeCts.Cancel();
        MarkFaulted(new ObjectDisposedException(nameof(RemoteXpcClient)));
        _stream.Dispose();
        // Locks are not disposed: background pump/readers may still hold them briefly.
        if (_pumpTask is { IsCompleted: true })
        {
            try { _disposeCts.Dispose(); } catch { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
        {
            return;
        }
        _disposed = true;
        _disposeCts.Cancel();
        MarkFaulted(new ObjectDisposedException(nameof(RemoteXpcClient)));
        await _stream.DisposeAsync().ConfigureAwait(false);
        bool pumpDone = _pumpTask is null;
        if (_pumpTask is not null)
        {
            await Task.WhenAny(_pumpTask, Task.Delay(350)).ConfigureAwait(false);
            pumpDone = _pumpTask.IsCompleted;
        }
        if (pumpDone)
        {
            try { _disposeCts.Dispose(); } catch { }
        }
    }
}

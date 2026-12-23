using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Channels;

namespace IphoneFluent.AppleProtocol.Tunnel;

public readonly record struct TunnelUdpDatagram(ushort RemotePort, byte[] Payload);

public sealed class TunnelUdpSocket : IDisposable
{
    private const int InboundCapacity = 512;
    private readonly UserspaceIpv6TunnelStack _stack;
    private readonly Channel<TunnelUdpDatagram> _inbound = Channel.CreateBounded<TunnelUdpDatagram>(
        new BoundedChannelOptions(InboundCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });

    internal TunnelUdpSocket(UserspaceIpv6TunnelStack stack, ushort localPort)
    {
        _stack = stack;
        LocalPort = localPort;
    }

    public ushort LocalPort { get; }

    public Task SendToAsync(ushort remotePort, ReadOnlyMemory<byte> payload, CancellationToken ct = default) =>
        _stack.SendUdpAsync(LocalPort, remotePort, payload, ct);

    public ValueTask<TunnelUdpDatagram> ReceiveAsync(CancellationToken ct = default) =>
        _inbound.Reader.ReadAsync(ct);

    internal void Enqueue(ushort remotePort, ReadOnlyMemory<byte> payload) =>
        _inbound.Writer.TryWrite(new TunnelUdpDatagram(remotePort, payload.ToArray()));

    internal void Fail(Exception ex) => _inbound.Writer.TryComplete(ex);

    private int _disposeStarted;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
        {
            return;
        }
        _inbound.Writer.TryComplete();
        _stack.ReleaseUdpSocket(LocalPort);
    }
}

// Pure C# userspace IPv6 TCP/UDP multiplexor over CDTunnel. Allows concurrent RemoteXPC TCP streams (RSD, Pasteboard, HID, Cryptexd, DisplayService control) AND UDP sockets (RTP/RTCP video/audio streams) without WinTun or admin drivers.
public sealed class UserspaceIpv6TunnelStack : IAsyncDisposable, IDisposable
{
    private readonly CdTunnel _tunnel;
    private readonly byte[] _hostIpBytes;
    private readonly byte[] _peerIpBytes;
    private readonly ushort _mss;
    private readonly CancellationTokenSource _pumpCts = new();
    private readonly Task _pumpTask;

    private readonly ConcurrentDictionary<(ushort Local, ushort Remote), TunnelTcpStream> _tcpStreams = new();
    private readonly ConcurrentDictionary<ushort, TunnelUdpSocket> _udpSockets = new();
    private int _ephemeralPort = 49152;
    private int _disposed;

    public UserspaceIpv6TunnelStack(CdTunnel tunnel)
    {
        _tunnel = tunnel;
        _hostIpBytes = ParseIpv6(tunnel.Info.ClientAddress);
        _peerIpBytes = ParseIpv6(tunnel.Info.ServerAddress);
        // Upstream userspace_tunnel.py: INTERFACE_MTU = 16000; BASE_MSS_SEED = 1400 (host->device
        // segments start at MTU-60 and never exceed the interface MTU).
        ushort effectiveMtu = (ushort)Math.Min((int)tunnel.Info.Mtu, 16000);
        _mss = (ushort)Math.Clamp(effectiveMtu - 60, 1220, 14000);
        _pumpTask = Task.Run(() => PumpAsync(_pumpCts.Token));
    }

    public TunnelInfo Info => _tunnel.Info;

    public async Task<Stream> OpenTcpStreamAsync(ushort remotePort, CancellationToken ct = default)
    {
        TunnelTcpStream? stream = null;
        ushort localPort = 0;
        for (int attempt = 0; attempt < 16384; attempt++)
        {
            localPort = NextEphemeralPort(udp: false);
            stream = new TunnelTcpStream(this, localPort, remotePort, _mss);
            if (_tcpStreams.TryAdd((localPort, remotePort), stream))
            {
                break;
            }
            stream = null;
        }
        if (stream is null)
        {
            throw new InvalidOperationException("No free ephemeral TCP port available.");
        }
        try
        {
            await stream.ConnectAsync(ct).ConfigureAwait(false);
            return stream;
        }
        catch
        {
            _tcpStreams.TryRemove((localPort, remotePort), out _);
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public TunnelUdpSocket OpenUdpSocket(ushort? localPort = null)
    {
        if (localPort is ushort fixedPort)
        {
            var sock = new TunnelUdpSocket(this, fixedPort);
            if (!_udpSockets.TryAdd(fixedPort, sock))
            {
                throw new InvalidOperationException($"Tunnel UDP port {fixedPort} is already bound.");
            }
            return sock;
        }

        for (int attempt = 0; attempt < 16384; attempt++)
        {
            ushort port = NextEphemeralPort(udp: true);
            var sock = new TunnelUdpSocket(this, port);
            if (_udpSockets.TryAdd(port, sock))
            {
                return sock;
            }
        }
        throw new InvalidOperationException("No free ephemeral UDP port available.");
    }

    internal void ReleaseUdpSocket(ushort localPort) => _udpSockets.TryRemove(localPort, out _);
    internal void ReleaseTcpStream(ushort localPort, ushort remotePort) => _tcpStreams.TryRemove((localPort, remotePort), out _);

    internal async Task SendTcpSegmentBestEffortAsync(
        ushort localPort,
        ushort remotePort,
        uint seq,
        uint ack,
        TcpHeaderFlags flags,
        ushort window,
        ReadOnlyMemory<byte> payload,
        ushort? synMss = null,
        CancellationToken ct = default)
    {
        try
        {
            if (!_pumpCts.IsCancellationRequested)
            {
                await SendTcpSegmentAsync(localPort, remotePort, seq, ack, flags, window, payload, synMss, ct)
                    .ConfigureAwait(false);
            }
        }
        catch
        {
        }
    }

    internal Task SendTcpSegmentAsync(
        ushort localPort,
        ushort remotePort,
        uint seq,
        uint ack,
        TcpHeaderFlags flags,
        ushort window,
        ReadOnlyMemory<byte> payload,
        ushort? synMss = null,
        CancellationToken ct = default)
    {
        byte[] pkt = TunnelPacketCodec.BuildIpv6TcpPacket(
            _hostIpBytes, _peerIpBytes,
            localPort, remotePort, seq, ack, flags, window,
            payload.Span, synMss);
        return _tunnel.SendPacketAsync(pkt, ct);
    }

    internal Task SendUdpAsync(ushort localPort, ushort remotePort, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        byte[] pkt = TunnelPacketCodec.BuildIpv6UdpPacket(
            _hostIpBytes, _peerIpBytes, localPort, remotePort, payload.Span);
        return _tunnel.SendPacketAsync(pkt, ct);
    }

    private ushort NextEphemeralPort(bool udp)
    {
        for (int attempt = 0; attempt < 16384; attempt++)
        {
            int next = Interlocked.Increment(ref _ephemeralPort);
            ushort port = (ushort)(49152 + (next & 0x3FFF));
            bool inUse = udp
                ? _udpSockets.ContainsKey(port)
                : _tcpStreams.Keys.Any(k => k.Local == port);
            if (!inUse)
            {
                return port;
            }
        }
        throw new InvalidOperationException("No free ephemeral port available.");
    }

    private async Task PumpAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                byte[] pkt = await _tunnel.ReceivePacketAsync(ct).ConfigureAwait(false);
                if (!TunnelPacketCodec.TryParseIpv6(pkt, out var ip6))
                {
                    continue;
                }

                if (ip6.NextHeader == TunnelPacketCodec.ProtoTcp &&
                    TunnelPacketCodec.TryParseTcp(ip6.Payload, out var tcp))
                {
                    if (_tcpStreams.TryGetValue((tcp.DestinationPort, tcp.SourcePort), out var stream))
                    {
                        stream.OnInboundSegment(tcp);
                    }
                    else if ((tcp.Flags & TcpHeaderFlags.Rst) == 0)
                    {
                        _ = SendTcpSegmentBestEffortAsync(
                            tcp.DestinationPort, tcp.SourcePort,
                            tcp.AckNumber, tcp.SequenceNumber + 1,
                            TcpHeaderFlags.Rst | TcpHeaderFlags.Ack, 0,
                            ReadOnlyMemory<byte>.Empty, null, ct);
                    }
                }
                else if (ip6.NextHeader == TunnelPacketCodec.ProtoUdp &&
                         TunnelPacketCodec.TryParseUdp(ip6.Payload, out var udp))
                {
                    if (_udpSockets.TryGetValue(udp.DestinationPort, out var sock))
                    {
                        sock.Enqueue(udp.SourcePort, udp.Payload);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            foreach (var s in _tcpStreams.Values)
            {
                s.Fail(ex);
            }
            foreach (var u in _udpSockets.Values)
            {
                u.Fail(ex);
            }
        }
    }

    private static byte[] ParseIpv6(string addr)
    {
        var ip = IPAddress.Parse(addr);
        if (ip.AddressFamily != AddressFamily.InterNetworkV6)
        {
            throw new FormatException($"Expected IPv6 address from CDTunnel, got '{addr}'.");
        }
        return ip.GetAddressBytes();
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        try { _pumpCts.Cancel(); } catch (ObjectDisposedException) { }
        foreach (var sock in _udpSockets.Values) sock.Dispose();
        var streams = _tcpStreams.Values.ToArray();
        foreach (var s in streams)
        {
            s.Fail(new ObjectDisposedException(nameof(UserspaceIpv6TunnelStack)));
        }
        await Task.WhenAll(streams.Select(async s =>
        {
            try { await s.DisposeAsync().ConfigureAwait(false); } catch { }
        })).ConfigureAwait(false);
        await _tunnel.DisposeAsync().ConfigureAwait(false);
        try { await _pumpTask.ConfigureAwait(false); } catch { }
        _pumpCts.Dispose();
    }

    internal sealed class TunnelTcpStream : Stream
    {
        private const ushort AdvertisedWindow = 65535;
        // Upstream userspace_tunnel.py MIN_RTO_MS = 200 (tunnel RTT is single-digit ms).
        private const int InitialRtoMs = 200;
        private const int MaxRtoMs = 4000;
        private const int MaxRetransmits = 8;
        private const int RxChunkCapacity = 256;
        private const int MaxOutOfOrderSegments = 256;
        private const int MaxOutOfOrderBytes = 4 * 1024 * 1024;

        private sealed class SentSegment
        {
            public required uint Seq;
            public required byte[] Data;
            public required TcpHeaderFlags Flags;
            public int RtoMs = InitialRtoMs;
            public int Retransmits;
            public long NextRetryMs;
            public int Length => Data.Length + ((Flags & (TcpHeaderFlags.Syn | TcpHeaderFlags.Fin)) != 0 ? 1 : 0);
        }

        private readonly UserspaceIpv6TunnelStack _stack;
        private readonly ushort _localPort;
        private readonly ushort _remotePort;
        private readonly ushort _mss;

        private readonly Channel<byte[]> _rxChunks = Channel.CreateBounded<byte[]>(
            new BoundedChannelOptions(RxChunkCapacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait
            });
        private readonly SemaphoreSlim _txLock = new(1, 1);
        private readonly SemaphoreSlim _rxReadLock = new(1, 1);
        private readonly TaskCompletionSource _synAckTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _finReceivedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object _stateLock = new();
        private readonly List<SentSegment> _unacked = new();
        private readonly Dictionary<uint, byte[]> _outOfOrder = new();
        private readonly CancellationTokenSource _rtoCts = new();
        private Task? _retransmitTask;

        private TaskCompletionSource<uint> _ackProgressTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private uint _sndUna;
        private uint _sndNxt;
        private uint _rcvNxt;
        private uint? _pendingFinSeq;
        private long _outOfOrderBytes;
        private ushort _remoteWindow = 65535;
        private bool _connected;
        private bool _remoteClosed;
        private Exception? _fault;
        private byte[] _currentChunk = [];
        private int _currentChunkOffset;
        private int _disposedState;

        internal TunnelTcpStream(UserspaceIpv6TunnelStack stack, ushort localPort, ushort remotePort, ushort mss)
        {
            _stack = stack;
            _localPort = localPort;
            _remotePort = remotePort;
            _mss = mss;
            uint isn = BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
            _sndUna = isn;
            _sndNxt = isn;
        }

        internal async Task ConnectAsync(CancellationToken ct)
        {
            _ = _retransmitTask ??= Task.Run(() => RetransmitLoopAsync(_rtoCts.Token));
            uint synSeq = _sndNxt;
            _sndNxt++;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));
            using var reg = timeoutCts.Token.Register(() => _synAckTcs.TrySetCanceled(timeoutCts.Token));

            int rto = InitialRtoMs;
            try
            {
                while (true)
                {
                    if (_synAckTcs.Task.IsCompleted)
                    {
                        await _synAckTcs.Task.ConfigureAwait(false);
                        return;
                    }

                    await _stack.SendTcpSegmentAsync(
                        _localPort, _remotePort,
                        synSeq, 0,
                        TcpHeaderFlags.Syn, AdvertisedWindow,
                        ReadOnlyMemory<byte>.Empty, _mss, timeoutCts.Token).ConfigureAwait(false);

                    Task delay = Task.Delay(rto, timeoutCts.Token);
                    Task completed = await Task.WhenAny(_synAckTcs.Task, delay).ConfigureAwait(false);
                    if (completed == _synAckTcs.Task)
                    {
                        await _synAckTcs.Task.ConfigureAwait(false);
                        return;
                    }
                    rto = Math.Min(rto * 2, MaxRtoMs);
                }
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                throw new TimeoutException($"TCP connect to tunnel port {_remotePort} timed out.");
            }
        }

        internal void OnInboundSegment(TunnelPacketCodec.ParsedTcp tcp)
        {
            bool sendAck = false;
            uint ackToSend = 0;
            uint seqForAck = 0;

            lock (_stateLock)
            {
                if ((tcp.Flags & TcpHeaderFlags.Rst) != 0)
                {
                    var resetEx = new IOException($"TCP connection reset by peer on port {_remotePort}.");
                    _fault ??= resetEx;
                    _synAckTcs.TrySetException(resetEx);
                    _rxChunks.Writer.TryComplete(resetEx);
                    _ackProgressTcs.TrySetException(resetEx);
                    return;
                }

                if ((tcp.Flags & TcpHeaderFlags.Ack) != 0)
                {
                    bool ackAdvanced = SeqAfter(tcp.AckNumber, _sndUna) && !SeqAfter(tcp.AckNumber, _sndNxt);
                    bool windowChanged = _remoteWindow != tcp.Window;
                    _remoteWindow = tcp.Window;
                    if (ackAdvanced)
                    {
                        _sndUna = tcp.AckNumber;
                        RemoveAckedLocked(_sndUna);
                    }

                    if (ackAdvanced || windowChanged)
                    {
                        // A window update can unblock a writer without advancing the ACK number.
                        var prev = _ackProgressTcs;
                        _ackProgressTcs = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
                        prev.TrySetResult(_sndUna);
                    }
                }

                if (!_connected && (tcp.Flags & (TcpHeaderFlags.Syn | TcpHeaderFlags.Ack)) == (TcpHeaderFlags.Syn | TcpHeaderFlags.Ack))
                {
                    _connected = true;
                    _rcvNxt = tcp.SequenceNumber + 1;
                    seqForAck = _sndNxt;
                    ackToSend = _rcvNxt;
                    sendAck = true;
                    _synAckTcs.TrySetResult();
                }
                else if (_connected)
                {
                    if (tcp.Payload.Length > 0)
                    {
                        ReceivePayloadLocked(tcp.SequenceNumber, tcp.Payload.Span);
                    }

                    if ((tcp.Flags & TcpHeaderFlags.Fin) != 0 && !_remoteClosed)
                    {
                        uint finSeq = tcp.SequenceNumber + (uint)tcp.Payload.Length;
                        int finDiff = (int)(finSeq - _rcvNxt);
                        if (finDiff == 0)
                        {
                            CloseFromPeerLocked();
                        }
                        else if (finDiff > 0)
                        {
                            _pendingFinSeq = finSeq;
                        }
                    }

                    if (tcp.Payload.Length > 0 || (tcp.Flags & TcpHeaderFlags.Fin) != 0)
                    {
                        seqForAck = _sndNxt;
                        ackToSend = _rcvNxt;
                        sendAck = true;
                    }
                }
            }

            if (sendAck)
            {
                _ = _stack.SendTcpSegmentBestEffortAsync(
                    _localPort, _remotePort, seqForAck, ackToSend,
                    TcpHeaderFlags.Ack, AdvertisedWindow, ReadOnlyMemory<byte>.Empty);
            }
        }

        private void ReceivePayloadLocked(uint seq, ReadOnlySpan<byte> payload)
        {
            int diff = (int)(seq - _rcvNxt);
            if (diff < 0)
            {
                int skip = -diff;
                if (skip >= payload.Length)
                {
                    // Duplicate segment; ACK will tell the peer where we are.
                    return;
                }
                AcceptInOrderLocked(payload[skip..].ToArray());
                return;
            }

            if (diff == 0)
            {
                AcceptInOrderLocked(payload.ToArray());
                return;
            }

            if (SeqAfter(seq, _rcvNxt + 1024 * 1024))
            {
                // Too far ahead of the receive window.
                return;
            }

            if (_outOfOrder.ContainsKey(seq))
            {
                return;
            }
            if (_outOfOrder.Count >= MaxOutOfOrderSegments ||
                _outOfOrderBytes + payload.Length > MaxOutOfOrderBytes)
            {
                return;
            }
            byte[] copy = payload.ToArray();
            _outOfOrder[seq] = copy;
            _outOfOrderBytes += copy.Length;
        }

        private void AcceptInOrderLocked(byte[] chunk)
        {
            if (!_rxChunks.Writer.TryWrite(chunk))
            {
                // Receive buffer is full; do not advance so the peer retransmits.
                return;
            }
            _rcvNxt += (uint)chunk.Length;
            DrainOutOfOrderLocked();
            if (_pendingFinSeq is uint finSeq && finSeq == _rcvNxt)
            {
                _pendingFinSeq = null;
                CloseFromPeerLocked();
            }
        }

        private void DrainOutOfOrderLocked()
        {
            while (_outOfOrder.TryGetValue(_rcvNxt, out var next))
            {
                _outOfOrder.Remove(_rcvNxt);
                _outOfOrderBytes -= next.Length;
                if (!_rxChunks.Writer.TryWrite(next))
                {
                    _outOfOrder[_rcvNxt] = next;
                    _outOfOrderBytes += next.Length;
                    return;
                }
                _rcvNxt += (uint)next.Length;
            }
        }

        private void CloseFromPeerLocked()
        {
            if (_remoteClosed)
            {
                return;
            }
            _remoteClosed = true;
            _rcvNxt++;
            _rxChunks.Writer.TryComplete();
            _finReceivedTcs.TrySetResult();
        }

        private void RemoveAckedLocked(uint ackNumber)
        {
            for (int i = _unacked.Count - 1; i >= 0; i--)
            {
                var seg = _unacked[i];
                uint segEnd = seg.Seq + (uint)seg.Length;
                if (!SeqAfter(segEnd, ackNumber))
                {
                    _unacked.RemoveAt(i);
                }
            }
        }

        private async Task RetransmitLoopAsync(CancellationToken ct)
        {
            var due = new List<(uint Seq, uint Ack, TcpHeaderFlags Flags, byte[] Data)>();
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(50, ct).ConfigureAwait(false);
                    due.Clear();
                    Exception? timeoutEx = null;
                    bool stopped = false;
                    lock (_stateLock)
                    {
                        if (_fault is not null)
                        {
                            _unacked.Clear();
                            stopped = true;
                        }
                        else if (!_connected || _unacked.Count == 0)
                        {
                            continue;
                        }

                        if (!stopped)
                        {
                            long now = Environment.TickCount64;
                            for (int i = _unacked.Count - 1; i >= 0; i--)
                            {
                                var seg = _unacked[i];
                                if (now < seg.NextRetryMs)
                                {
                                    continue;
                                }
                                seg.Retransmits++;
                                if (seg.Retransmits > MaxRetransmits)
                                {
                                    timeoutEx = new TimeoutException($"TCP segment on port {_remotePort} was not acknowledged after retries.");
                                    break;
                                }
                                seg.RtoMs = Math.Min(seg.RtoMs * 2, MaxRtoMs);
                                seg.NextRetryMs = now + seg.RtoMs;
                                due.Add((seg.Seq, _rcvNxt, seg.Flags, seg.Data));
                            }
                        }
                    }

                    if (stopped)
                    {
                        return;
                    }

                    if (timeoutEx is not null)
                    {
                        Fail(timeoutEx);
                        continue;
                    }

                    foreach (var seg in due)
                    {
                        if (ct.IsCancellationRequested)
                        {
                            return;
                        }
                        await _stack.SendTcpSegmentBestEffortAsync(
                            _localPort, _remotePort,
                            seg.Seq, seg.Ack, seg.Flags, AdvertisedWindow,
                            seg.Data, null, ct).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        internal void Fail(Exception ex)
        {
            lock (_stateLock)
            {
                _fault ??= ex;
                _synAckTcs.TrySetException(ex);
                _ackProgressTcs.TrySetException(ex);
            }
            _rxChunks.Writer.TryComplete(ex);
            try { _rtoCts.Cancel(); } catch (ObjectDisposedException) { }
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await _txLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                int pos = 0;
                while (pos < buffer.Length)
                {
                    uint segSeq;
                    uint segAck;
                    int segLen;
                    Task<uint>? waitAckTask = null;

                    lock (_stateLock)
                    {
                        if (_fault is not null) throw _fault;
                        uint inFlight = _sndNxt - _sndUna;
                        uint windowBudget = _remoteWindow;
                        if (inFlight >= windowBudget)
                        {
                            waitAckTask = _ackProgressTcs.Task;
                            segSeq = 0;
                            segAck = 0;
                            segLen = 0;
                        }
                        else
                        {
                            int availWin = (int)(windowBudget - inFlight);
                            segLen = Math.Min(_mss, Math.Min(availWin, buffer.Length - pos));
                            segSeq = _sndNxt;
                            segAck = _rcvNxt;
                            _sndNxt += (uint)segLen;
                            _unacked.Add(new SentSegment
                            {
                                Seq = segSeq,
                                Data = buffer.Slice(pos, segLen).ToArray(),
                                Flags = TcpHeaderFlags.Ack | TcpHeaderFlags.Psh,
                                NextRetryMs = Environment.TickCount64 + InitialRtoMs
                            });
                        }
                    }

                    if (waitAckTask is not null)
                    {
                        // Bound the window wait: a peer that never ACKs must not hang writers forever.
                        try
                        {
                            await waitAckTask.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
                        }
                        catch (TimeoutException)
                        {
                            throw new IOException("TCP send window stalled: peer did not acknowledge data in time.");
                        }
                        continue;
                    }

                    await _stack.SendTcpSegmentAsync(
                        _localPort, _remotePort,
                        segSeq, segAck,
                        TcpHeaderFlags.Ack | TcpHeaderFlags.Psh, AdvertisedWindow,
                        buffer.Slice(pos, segLen), null, cancellationToken).ConfigureAwait(false);
                    pos += segLen;
                }
            }
            finally
            {
                _txLock.Release();
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Write(byte[] buffer, int offset, int count) =>
            WriteAsync(buffer.AsMemory(offset, count)).GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0) return 0;

            await _rxReadLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                while (_currentChunkOffset >= _currentChunk.Length)
                {
                    if (!await _rxChunks.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        if (_fault is not null) throw _fault;
                        return 0;
                    }
                    if (_rxChunks.Reader.TryRead(out var next))
                    {
                        _currentChunk = next;
                        _currentChunkOffset = 0;
                    }
                }

                int avail = _currentChunk.Length - _currentChunkOffset;
                int take = Math.Min(buffer.Length, avail);
                _currentChunk.AsSpan(_currentChunkOffset, take).CopyTo(buffer.Span);
                _currentChunkOffset += take;
                return take;
            }
            finally
            {
                _rxReadLock.Release();
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).GetAwaiter().GetResult();

        private static bool SeqAfter(uint a, uint b) => (int)(a - b) > 0;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposedState, 1) == 0)
            {
                Fail(new ObjectDisposedException(nameof(TunnelTcpStream)));
                try { _rtoCts.Cancel(); } catch { }
                try
                {
                    uint finSeq;
                    uint finAck;
                    lock (_stateLock)
                    {
                        finSeq = _sndNxt++;
                        finAck = _rcvNxt;
                    }
                    using var finCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
                    _stack.SendTcpSegmentAsync(
                        _localPort, _remotePort,
                        finSeq, finAck,
                        TcpHeaderFlags.Fin | TcpHeaderFlags.Ack, AdvertisedWindow,
                        ReadOnlyMemory<byte>.Empty, null, finCts.Token).GetAwaiter().GetResult();
                }
                catch
                {
                }
                _stack.ReleaseTcpStream(_localPort, _remotePort);
                try { _rtoCts.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposedState, 1) == 0)
            {
                Fail(new ObjectDisposedException(nameof(TunnelTcpStream)));
                try { _rtoCts.Cancel(); } catch { }
                try
                {
                    uint finSeq;
                    uint finAck;
                    lock (_stateLock)
                    {
                        finSeq = _sndNxt++;
                        finAck = _rcvNxt;
                    }
                    using var finCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
                    await _stack.SendTcpSegmentAsync(
                        _localPort, _remotePort,
                        finSeq, finAck,
                        TcpHeaderFlags.Fin | TcpHeaderFlags.Ack, AdvertisedWindow,
                        ReadOnlyMemory<byte>.Empty, null, finCts.Token).ConfigureAwait(false);
                }
                catch
                {
                }
                _stack.ReleaseTcpStream(_localPort, _remotePort);
                try { _rtoCts.Dispose(); } catch { }
            }
            GC.SuppressFinalize(this);
        }
    }
}

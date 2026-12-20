using System.Security.Cryptography;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.RemoteXpc;
using IphoneFluent.AppleProtocol.Services.DisplayStream;
using IphoneFluent.AppleProtocol.Tunnel;

namespace IphoneFluent.AppleProtocol.Services;

/// <summary>
/// Manages CoreDevice displayservice control RPCs and live plaintext RTP/HEVC UDP streaming
/// with RTCP PLI/FIR, RCTL receiver control, and per-frame ACK feedback.
/// </summary>
public sealed class DisplayServiceClient : IAsyncDisposable, IDisposable
{
    public const string RsdServiceName = "com.apple.coredevice.displayservice";
    public const ushort DefaultReceiverAudioPort = 50000;
    public const ushort DefaultReceiverVideoPort = 50001;
    public const ulong DefaultStreamIdleTimeoutSeconds = 15;
    private const ulong ClientSupportedFeatures = 140;

    private readonly RemoteXpcClient _xpc;
    private readonly SemaphoreSlim _rpcLock = new(1, 1);

    private DisplayServiceClient(RemoteXpcClient xpc)
    {
        _xpc = xpc;
    }

    public static async Task<DisplayServiceClient> CreateAsync(Stream stream, CancellationToken ct = default)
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
        return new DisplayServiceClient(xpc);
    }

    public Task<(ushort RtcpRemotePort, uint OurSsrc, uint TheirSsrc)> StartAudioStreamAsync(
        string receiverTunnelIpv6,
        ushort receiverPort,
        string senderTunnelIpv6,
        ushort senderPort = DefaultReceiverAudioPort,
        uint? sessionSsrc = null,
        Guid? clientSessionId = null,
        CancellationToken ct = default)
    {
        uint ourSsrc = sessionSsrc ?? GenerateNonZeroSsrc();
        string callId = Guid.NewGuid().ToString("D").ToUpperInvariant();
        byte[] offerBytes = MediaNegotiation.BuildScreenAudioOffer(callId, ourSsrc);
        return StartMediaStreamCoreAsync(
            streamType: "audio",
            receiverTunnelIpv6: receiverTunnelIpv6,
            receiverPort: receiverPort,
            senderTunnelIpv6: senderTunnelIpv6,
            senderPort: senderPort,
            offerBytes: offerBytes,
            ourSsrc: ourSsrc,
            clientSessionId: clientSessionId ?? Guid.NewGuid(),
            displayId: null,
            ct: ct);
    }

    public Task<(ushort RtcpRemotePort, uint OurSsrc, uint TheirSsrc)> StartVideoStreamAsync(
        string receiverTunnelIpv6,
        ushort receiverPort,
        string senderTunnelIpv6,
        uint? sessionSsrc = null,
        long displayId = 1,
        Guid? clientSessionId = null,
        CancellationToken ct = default)
    {
        uint ourSsrc = sessionSsrc ?? GenerateNonZeroSsrc();
        string callId = Guid.NewGuid().ToString("D").ToUpperInvariant();
        byte[] offerBytes = MediaNegotiation.BuildScreenVideoOffer(callId, ourSsrc);
        return StartMediaStreamCoreAsync(
            streamType: "video",
            receiverTunnelIpv6: receiverTunnelIpv6,
            receiverPort: receiverPort,
            senderTunnelIpv6: senderTunnelIpv6,
            senderPort: DefaultReceiverVideoPort,
            offerBytes: offerBytes,
            ourSsrc: ourSsrc,
            clientSessionId: clientSessionId ?? Guid.NewGuid(),
            displayId: displayId,
            ct: ct);
    }

    private async Task<(ushort RtcpRemotePort, uint OurSsrc, uint TheirSsrc)> StartMediaStreamCoreAsync(
        string streamType,
        string receiverTunnelIpv6,
        ushort receiverPort,
        string senderTunnelIpv6,
        ushort senderPort,
        byte[] offerBytes,
        uint ourSsrc,
        Guid clientSessionId,
        long? displayId,
        CancellationToken ct)
    {
        var options = new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["AVCMediaStreamNegotiatorAccessNetworkType"] = CodableInt(1),
            ["AVCMediaStreamNegotiatorTransportProtocolType"] = CodableInt(2),
            ["avcMediaStreamOptionClientSessionID"] = CodableUuid(clientSessionId)
        };
        if (displayId is long did)
        {
            options["CoreDeviceVideoDisplayMode"] = CodableString("DisplayByID");
            options["VideoStreamForDisplayID"] = CodableInt(did);
        }

        var input = new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["clientSupportedFeatures"] = XpcObject.UInt64(ClientSupportedFeatures),
            ["direction"] = XpcObject.String("output"),
            ["negotiatorOffer"] = XpcObject.Data(offerBytes),
            ["options"] = XpcObject.Dict(options),
            ["receiverIP"] = XpcObject.String(receiverTunnelIpv6),
            ["receiverPort"] = XpcObject.UInt64(receiverPort),
            ["senderIP"] = XpcObject.String(senderTunnelIpv6),
            ["senderPort"] = XpcObject.UInt64(senderPort),
            ["timeout"] = XpcObject.UInt64(DefaultStreamIdleTimeoutSeconds),
            ["type"] = XpcObject.String(streamType)
        };

        var output = await InvokeCoreDeviceAsync(
            "com.apple.coredevice.feature.startmediastream",
            "com.apple.coredevice.action.mediastreamstart",
            input,
            ct).ConfigureAwait(false);

        return MediaNegotiation.ParseStartMediaStreamReply(output, ourSsrc);
    }

    public async Task StopMediaStreamAsync(CancellationToken ct = default)
    {
        var input = new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["stopAll"] = XpcObject.Bool(true)
        };
        await InvokeCoreDeviceAsync(
            "com.apple.coredevice.feature.stopmediastream",
            "com.apple.coredevice.action.mediastreamstop",
            input,
            ct).ConfigureAwait(false);
    }

    public string? FaultReason => _xpc.FaultReason;

    public async Task<bool> PingAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        try
        {
            return await _xpc.PingAndMeasureRttMsAsync(timeout, ct).ConfigureAwait(false) is not null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            return false;
        }
    }

    private async Task<PlistValue> InvokeCoreDeviceAsync(
        string featureId,
        string actionId,
        Dictionary<string, XpcObject> input,
        CancellationToken ct)
    {
        var req = new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["CoreDevice.CoreDeviceDDIProtocolVersion"] = XpcObject.Int64(2),
            ["CoreDevice.action"] = XpcObject.Dict(),
            ["CoreDevice.actionIdentifier"] = XpcObject.String(actionId),
            ["CoreDevice.coreDeviceVersion"] = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
            {
                ["components"] = XpcObject.Array([XpcObject.UInt64(629), XpcObject.UInt64(3)]),
                ["originalComponentsCount"] = XpcObject.Int64(2),
                ["stringValue"] = XpcObject.String("629.3")
            }),
            ["CoreDevice.deviceIdentifier"] = XpcObject.String(Guid.NewGuid().ToString("D")),
            ["CoreDevice.featureIdentifier"] = XpcObject.String(featureId),
            ["CoreDevice.input"] = XpcObject.Dict(input),
            ["CoreDevice.invocationIdentifier"] = XpcObject.String(Guid.NewGuid().ToString("D"))
        };

        // Serialize request/reply pairs: ReplyChannel is an uncorrelated FIFO, so overlapping
        // invocations could hand one call's reply to the other.
        await _rpcLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _xpc.SendObjectAsync(XpcObject.Dict(req), expectReply: true, ct).ConfigureAwait(false);
            var reply = await _xpc.ReceiveAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);

            if (reply.Get("CoreDevice.output") is { } output)
            {
                return output;
            }
            string? err = reply.Get("CoreDevice.error")?.Get("userInfo")?.Get("NSLocalizedDescription")?.AsString();
            throw new CoreDeviceException($"DisplayService {featureId} failed: {err ?? "rejected"}");
        }
        finally
        {
            _rpcLock.Release();
        }
    }

    public static uint GenerateNonZeroSsrc()
    {
        uint val = BinaryPrimitivesReadU32();
        return val == 0 ? 0x2468ACE1U : val;

        static uint BinaryPrimitivesReadU32()
        {
            Span<byte> b = stackalloc byte[4];
            RandomNumberGenerator.Fill(b);
            return System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b);
        }
    }

    private static XpcObject CodableInt(long v) =>
        XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal) { ["int"] = XpcObject.Int64(v) });

    private static XpcObject CodableString(string v) =>
        XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal) { ["string"] = XpcObject.String(v) });

    private static XpcObject CodableUuid(Guid v) =>
        XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal) { ["uuid"] = XpcObject.Uuid(v) });

    public void Dispose() => _xpc.Dispose();
    public ValueTask DisposeAsync() => _xpc.DisposeAsync();
}

/// <summary>
/// Represents one decoded RTP audio access unit (AAC-ELD 48kHz stereo frame) from CoreDevice displayservice.
/// </summary>
public readonly record struct AudioAccessUnit(
    ushort SequenceNumber,
    uint RtpTimestamp,
    byte PayloadType,
    bool Marker,
    byte[] Payload);

/// <summary>
/// Orchestrates live UDP RTP/HEVC video + RTP/AAC-ELD audio reception and RTCP keepalive feedback over the iPhone tunnel.
/// </summary>
public sealed class DisplayMediaStreamSession : IAsyncDisposable
{
    private readonly DisplayServiceClient _controlClient;
    private readonly TunnelUdpSocket _udp;
    private readonly TunnelUdpSocket? _audioUdp;
    private readonly HevcRtpDepacketizer _depacketizer = new();
    private readonly ushort _remoteRtcpPort;
    private readonly uint _ourSsrc;
    private uint _theirSsrc;
    private ushort _baseSeq;
    private int _hasBaseSeq;
    private uint _highestSeq;
    private int _frameCounter;
    private uint _lastSrNtpMid;
    private int _firSeq;

    private readonly ushort _audioRemoteRtcpPort;
    private readonly uint _audioOurSsrc;
    private uint _audioTheirSsrc;
    private uint _audioHighestSeq;
    private uint _audioLastSrNtpMid;
    private long _audioLastSrTimestamp;

    private static readonly TimeSpan LivenessInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LivenessPingTimeout = TimeSpan.FromSeconds(4);
    // Four consecutive misses with no inbound RTP activity before declaring the stream dead:
    // Tailscale/high-RTT links can stall the control stream briefly during HID/auto-unlock bursts.
    private const int MaxMissedPings = 4;
    private const long RecentRxGraceMs = 12_000;
    private long _lastRxTickMs;
    private readonly CancellationTokenSource _cts = new();
    private const int DecodeQueueCapacity = 4;
    private const int MaxConsecutivePFrameDrops = 30;
    private readonly System.Threading.Channels.Channel<VideoAccessUnit> _decodeQueue =
        System.Threading.Channels.Channel.CreateBounded<VideoAccessUnit>(
            new System.Threading.Channels.BoundedChannelOptions(DecodeQueueCapacity)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = System.Threading.Channels.BoundedChannelFullMode.Wait
            });
    private Task? _rxTask;
    private Task? _decodeTask;
    private Task? _rctlTask;
    private Task? _audioRxTask;
    private Task? _audioRtcpTask;
    private Task? _livenessTask;
    private volatile bool _waitingForKeyframe;
    private int _pframesSkipped;
    private long _lastKeyframeRequestTickMs;
    private int _disposed;

    private DisplayMediaStreamSession(
        DisplayServiceClient controlClient,
        TunnelUdpSocket udp,
        ushort remoteRtcpPort,
        uint ourSsrc,
        uint theirSsrc,
        TunnelUdpSocket? audioUdp,
        ushort audioRemoteRtcpPort,
        uint audioOurSsrc,
        uint audioTheirSsrc,
        string? audioStartupError)
    {
        _controlClient = controlClient;
        _udp = udp;
        _remoteRtcpPort = remoteRtcpPort;
        _ourSsrc = ourSsrc;
        _theirSsrc = theirSsrc;
        _audioUdp = audioUdp;
        _audioRemoteRtcpPort = audioRemoteRtcpPort;
        _audioOurSsrc = audioOurSsrc;
        _audioTheirSsrc = audioTheirSsrc;
        AudioStartupError = audioStartupError;
    }

    public bool IsAudioStreamActive => _audioUdp is not null;
    public string? AudioStartupError { get; }

    public event Action<VideoAccessUnit>? AccessUnitReceived;
    public event Action<AudioAccessUnit>? AudioAccessUnitReceived;
    public event Action<string>? StreamFaulted;
    public event Action<string>? LogMessage;

    public static async Task<DisplayMediaStreamSession> StartAsync(
        IphoneSession iphoneSession,
        CancellationToken ct = default) =>
        await StartAsync(iphoneSession, enableAudio: true, ct).ConfigureAwait(false);

    public static async Task<DisplayMediaStreamSession> StartAsync(
        IphoneSession iphoneSession,
        bool enableAudio,
        CancellationToken ct = default)
    {
        var udp = iphoneSession.Tunnel.OpenUdpSocket(DisplayServiceClient.DefaultReceiverVideoPort);
        TunnelUdpSocket? audioUdp = null;
        DisplayServiceClient? client = null;
        try
        {
            var stream = await iphoneSession.OpenServiceStreamAsync(DisplayServiceClient.RsdServiceName, ct).ConfigureAwait(false);
            client = await DisplayServiceClient.CreateAsync(stream, ct).ConfigureAwait(false);

            Guid clientSessionId = Guid.NewGuid();
            ushort audioRtcpPort = 0;
            uint audioOurSsrc = 0;
            uint audioTheirSsrc = 0;
            string? audioStartupError = null;

            if (enableAudio)
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    audioUdp = iphoneSession.Tunnel.OpenUdpSocket(DisplayServiceClient.DefaultReceiverAudioPort);
                    try
                    {
                        uint requestedAudioSsrc = DisplayServiceClient.GenerateNonZeroSsrc();
                        (audioRtcpPort, audioOurSsrc, audioTheirSsrc) = await client.StartAudioStreamAsync(
                            iphoneSession.Tunnel.Info.ClientAddress,
                            audioUdp.LocalPort,
                            iphoneSession.Tunnel.Info.ServerAddress,
                            DisplayServiceClient.DefaultReceiverAudioPort,
                            requestedAudioSsrc,
                            clientSessionId,
                            ct).ConfigureAwait(false);
                        audioStartupError = null;
                        break;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        audioStartupError = ex.Message;
                        audioUdp.Dispose();
                        audioUdp = null;
                        if (attempt == 0)
                        {
                            try { await Task.Delay(250, ct).ConfigureAwait(false); }
                            catch (OperationCanceledException) { throw; }
                        }
                    }
                }
            }

            uint ssrc = DisplayServiceClient.GenerateNonZeroSsrc();
            var (rtcpPort, ourSsrc, theirSsrc) = await client.StartVideoStreamAsync(
                iphoneSession.Tunnel.Info.ClientAddress,
                udp.LocalPort,
                iphoneSession.Tunnel.Info.ServerAddress,
                ssrc,
                1,
                clientSessionId,
                ct).ConfigureAwait(false);

            var session = new DisplayMediaStreamSession(
                client,
                udp,
                rtcpPort,
                ourSsrc,
                theirSsrc,
                audioUdp,
                audioRtcpPort,
                audioOurSsrc,
                audioTheirSsrc,
                audioStartupError);
            session.StartLoops();
            client = null;
            udp = null!;
            audioUdp = null;
            return session;
        }
        finally
        {
            audioUdp?.Dispose();
            udp?.Dispose();
            if (client is not null)
            {
                await client.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    public Task RequestKeyframeAsync()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return Task.CompletedTask;
        }
        uint theirSsrc = Volatile.Read(ref _theirSsrc);
        if (_remoteRtcpPort == 0 || theirSsrc == 0) return Task.CompletedTask;
        byte fir = unchecked((byte)Interlocked.Increment(ref _firSeq));
        uint high = Volatile.Read(ref _highestSeq);
        byte[] pkt = RtcpCodec.BuildKeyframeRequest(_ourSsrc, theirSsrc, high, fir, "IphoneFluent");
        try
        {
            return SendUdpBestEffortAsync(_udp, _remoteRtcpPort, pkt, _cts.Token);
        }
        catch (ObjectDisposedException)
        {
            return Task.CompletedTask;
        }
    }

    private void RequestKeyframeThrottled()
    {
        long now = Environment.TickCount64;
        long last = Interlocked.Read(ref _lastKeyframeRequestTickMs);
        if (now - last < 500)
        {
            return;
        }
        if (Interlocked.CompareExchange(ref _lastKeyframeRequestTickMs, now, last) != last)
        {
            return;
        }
        _ = RequestKeyframeAsync();
    }

    private void StartLoops()
    {
        _rxTask = Task.Run(() => ReceiveLoopAsync(_cts.Token));
        _decodeTask = Task.Run(() => DecodeLoopAsync(_cts.Token));
        _rctlTask = Task.Run(() => FeedbackLoopAsync(_cts.Token));
        if (_audioUdp is not null)
        {
            _audioRxTask = Task.Run(() => ReceiveAudioLoopAsync(_audioUdp, _cts.Token));
            _audioRtcpTask = Task.Run(() => AudioFeedbackLoopAsync(_audioUdp, _cts.Token));
        }
        _livenessTask = Task.Run(() => LivenessLoopAsync(_cts.Token));
    }

    private async Task LivenessLoopAsync(CancellationToken ct)
    {
        int missedPings = 0;
        Volatile.Write(ref _lastRxTickMs, Environment.TickCount64);
        try
        {
            await Task.Delay(LivenessInterval, ct).ConfigureAwait(false);
            while (!ct.IsCancellationRequested)
            {
                // Ping the HTTP/2 control channel, not the RTP stream: iOS pauses video frames
                // while the iPhone is locked, but the control connection stays alive.
                bool alive;
                try
                {
                    alive = await _controlClient.PingAsync(LivenessPingTimeout, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    alive = false;
                }
                if (alive)
                {
                    missedPings = 0;
                }
                else if (Environment.TickCount64 - Volatile.Read(ref _lastRxTickMs) < RecentRxGraceMs)
                {
                    // RTP video/audio is still arriving, so the tunnel itself is alive even if the
                    // control stream's PING ACK was delayed. Do not count it as a missed keepalive.
                    missedPings = 0;
                }
                else
                {
                    missedPings++;
                    long rxAgeMs = Environment.TickCount64 - Volatile.Read(ref _lastRxTickMs);
                    RaiseLog($"Liveness ping missed ({missedPings}/{MaxMissedPings}, rxAge={rxAgeMs}ms, fault={_controlClient.FaultReason ?? "none"}).");
                    if (missedPings >= MaxMissedPings || _controlClient.FaultReason is not null)
                    {
                        RaiseStreamFaulted(
                            $"Display connection lost: no response from iPhone to {missedPings} keepalive pings.");
                        return;
                    }
                }

                await Task.Delay(LivenessInterval, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            RaiseStreamFaulted($"Display liveness monitor failed: {ex.Message}");
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var datagram = await _udp.ReceiveAsync(ct).ConfigureAwait(false);
                Volatile.Write(ref _lastRxTickMs, Environment.TickCount64);
                if (RtcpCodec.IsRtcp(datagram.Payload))
                {
                    if (RtcpCodec.ParseFirstSenderReport(datagram.Payload) is { } sr)
                    {
                        if (Volatile.Read(ref _theirSsrc) == 0) Volatile.Write(ref _theirSsrc, sr.Ssrc);
                        Volatile.Write(ref _lastSrNtpMid, sr.NtpMiddle);
                    }
                    continue;
                }

                if (!RtpPacket.TryParse(datagram.Payload, out var rtp)) continue;
                if (Volatile.Read(ref _theirSsrc) == 0) Volatile.Write(ref _theirSsrc, rtp.Ssrc);
                if (Interlocked.CompareExchange(ref _hasBaseSeq, 1, 0) == 0)
                {
                    _baseSeq = rtp.SequenceNumber;
                }
                // Only advance the extended highest sequence: late out-of-order packets must not
                // regress it (which corrupts RCTL relative-seq and RR/REMB across wrap).
                uint prevHigh = Volatile.Read(ref _highestSeq);
                uint extSeq = ExtendSequence(prevHigh, rtp.SequenceNumber);
                if (extSeq > prevHigh)
                {
                    Volatile.Write(ref _highestSeq, extSeq);
                }

                var units = _depacketizer.PushPacket(in rtp);
                if (_depacketizer.TakeLossDetected())
                {
                    _waitingForKeyframe = true;
                    RequestKeyframeThrottled();
                }
                foreach (var au in units)
                {
                    if (au.IsKeyframe)
                    {
                        _waitingForKeyframe = false;
                        _pframesSkipped = 0;
                    }
                    else if (_waitingForKeyframe)
                    {
                        // If the keyframe request itself is lost in a weak-link burst, waiting
                        // forever freezes the screen. Request again and, after enough skipped
                        // frames, decode the next P-frame anyway so the picture can recover.
                        if (++_pframesSkipped > MaxConsecutivePFrameDrops)
                        {
                            _pframesSkipped = 0;
                            _waitingForKeyframe = false;
                            RequestKeyframeThrottled();
                        }
                        else
                        {
                            if (_pframesSkipped % 3 == 0) RequestKeyframeThrottled();
                            continue;
                        }
                    }
                    if (!au.IsKeyframe && _decodeQueue.Reader.Count >= DecodeQueueCapacity - 1)
                    {
                        // Dropping a P-frame breaks the decode reference chain; wait for a
                        // fresh keyframe instead of letting the picture freeze permanently.
                        _waitingForKeyframe = true;
                        RequestKeyframeThrottled();
                        continue;
                    }
                    Interlocked.Increment(ref _frameCounter);
                    if (_remoteRtcpPort != 0)
                    {
                        byte[] ack = RtcpCodec.BuildFrameAck(_ourSsrc, au.RtpTimestamp);
                        _ = SendUdpBestEffortAsync(_udp, _remoteRtcpPort, ack, ct);
                    }
                    // Hand decoding/presentation to a dedicated consumer so slow decoder or GPU
                    // work never stalls UDP reception, ACK feedback, or causes an unbounded
                    // backlog. When the bounded queue is full, drop this frame and request a
                    // fresh keyframe instead of blocking reception or increasing latency.
                    if (!_decodeQueue.Writer.TryWrite(au))
                    {
                        _waitingForKeyframe = true;
                        RequestKeyframeThrottled();
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            RaiseStreamFaulted($"Display UDP receiver stopped: {ex.Message}");
        }
    }

    private async Task DecodeLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var au in _decodeQueue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                // A throwing subscriber must not kill the decode loop: that surfaced as a
                // "display disconnected by itself" stream fault from an app-layer exception.
                // Drop the frame instead of faulting the stream, which would reconnect-loop.
                try
                {
                    AccessUnitReceived?.Invoke(au);
                }
                catch
                {
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ReceiveAudioLoopAsync(TunnelUdpSocket audioUdp, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var datagram = await audioUdp.ReceiveAsync(ct).ConfigureAwait(false);
                Volatile.Write(ref _lastRxTickMs, Environment.TickCount64);
                if (RtcpCodec.IsRtcp(datagram.Payload))
                {
                    if (RtcpCodec.ParseFirstSenderReport(datagram.Payload) is { } sr)
                    {
                        if (Volatile.Read(ref _audioTheirSsrc) == 0) Volatile.Write(ref _audioTheirSsrc, sr.Ssrc);
                        Volatile.Write(ref _audioLastSrNtpMid, sr.NtpMiddle);
                        Interlocked.Exchange(ref _audioLastSrTimestamp, System.Diagnostics.Stopwatch.GetTimestamp());
                    }
                    continue;
                }

                if (!RtpPacket.TryParse(datagram.Payload, out var rtp) || rtp.Payload.Length == 0)
                {
                    continue;
                }

                if (Volatile.Read(ref _audioTheirSsrc) == 0) Volatile.Write(ref _audioTheirSsrc, rtp.Ssrc);
                {
                    uint prevHigh = Volatile.Read(ref _audioHighestSeq);
                    uint audioExt = ExtendSequence(prevHigh, rtp.SequenceNumber);
                    if (audioExt > prevHigh)
                    {
                        Volatile.Write(ref _audioHighestSeq, audioExt);
                    }
                }

                try
                {
                    AudioAccessUnitReceived?.Invoke(new AudioAccessUnit(
                        rtp.SequenceNumber,
                        rtp.Timestamp,
                        rtp.PayloadType,
                        rtp.Marker,
                        rtp.Payload.ToArray()));
                }
                catch
                {
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            RaiseStreamFaulted($"Audio UDP receiver stopped: {ex.Message}");
        }
    }

    private async Task FeedbackLoopAsync(CancellationToken ct)
    {
        int ticks = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await Task.Delay(100, ct).ConfigureAwait(false);
            try { await RequestKeyframeAsync().ConfigureAwait(false); } catch { }

            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(50, ct).ConfigureAwait(false);
                ticks++;
                if (_remoteRtcpPort == 0) continue;

                ushort clockMs = unchecked((ushort)sw.ElapsedMilliseconds);
                uint highSeq = Volatile.Read(ref _highestSeq);
                ushort relSeq = Volatile.Read(ref _hasBaseSeq) != 0 ? unchecked((ushort)(highSeq - _baseSeq)) : (ushort)0;
                ushort frames = unchecked((ushort)Volatile.Read(ref _frameCounter));
                byte[] rctl = RtcpCodec.BuildRctl(_ourSsrc, clockMs, frames, relSeq);
                await SendUdpBestEffortAsync(_udp, _remoteRtcpPort, rctl, ct).ConfigureAwait(false);

                uint theirSsrc = Volatile.Read(ref _theirSsrc);
                if (ticks % 20 == 0 && theirSsrc != 0)
                {
                    byte[] rr = RtcpCodec.BuildLivenessAndRemb(
                        _ourSsrc, theirSsrc, highSeq, Volatile.Read(ref _lastSrNtpMid), 0, 12_000_000, "IphoneFluent");
                    await SendUdpBestEffortAsync(_udp, _remoteRtcpPort, rr, ct).ConfigureAwait(false);
                }
                if (_waitingForKeyframe)
                {
                    RequestKeyframeThrottled();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task AudioFeedbackLoopAsync(TunnelUdpSocket audioUdp, CancellationToken ct)
    {
        int idleTicks = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(1000, ct).ConfigureAwait(false);
                idleTicks++;
                uint audioTheirSsrc = Volatile.Read(ref _audioTheirSsrc);
                if (_audioRemoteRtcpPort == 0 || _audioOurSsrc == 0)
                {
                    continue;
                }
                if (audioTheirSsrc == 0)
                {
                    if (idleTicks % 4 == 0)
                    {
                        byte[] sdes = RtcpCodec.BuildSdes(_audioOurSsrc, "IphoneFluent");
                        await SendUdpBestEffortAsync(audioUdp, _audioRemoteRtcpPort, sdes, ct).ConfigureAwait(false);
                    }
                    continue;
                }

                uint dlsr = 0;
                uint srNtpMid = Volatile.Read(ref _audioLastSrNtpMid);
                long srTs = Interlocked.Read(ref _audioLastSrTimestamp);
                if (srNtpMid != 0 && srTs != 0)
                {
                    double elapsedSec = (double)(System.Diagnostics.Stopwatch.GetTimestamp() - srTs)
                        / System.Diagnostics.Stopwatch.Frequency;
                    dlsr = (uint)Math.Min(uint.MaxValue, Math.Max(0.0, elapsedSec * 65536.0));
                }

                byte[] rr = RtcpCodec.BuildReceiverReportAndSdes(
                    _audioOurSsrc,
                    audioTheirSsrc,
                    Volatile.Read(ref _audioHighestSeq),
                    srNtpMid,
                    dlsr,
                    "IphoneFluent");
                await SendUdpBestEffortAsync(audioUdp, _audioRemoteRtcpPort, rr, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void RaiseStreamFaulted(string message)
    {
        try { StreamFaulted?.Invoke(message); } catch { }
    }

    private void RaiseLog(string message)
    {
        try { LogMessage?.Invoke(message); } catch { }
    }

    private static async Task SendUdpBestEffortAsync(TunnelUdpSocket sock, ushort remotePort, byte[] payload, CancellationToken ct)
    {
        try
        {
            if (!ct.IsCancellationRequested)
            {
                await sock.SendToAsync(remotePort, payload, ct).ConfigureAwait(false);
            }
        }
        catch
        {
        }
    }
    internal static uint ExtendSequence(uint previousExtended, ushort currentSeq)
    {
        ushort prevLow = (ushort)(previousExtended & 0xFFFF);
        uint high = previousExtended & 0xFFFF0000U;
        int diff = currentSeq - prevLow;
        if (diff < -32768) high += 0x10000U;
        else if (diff > 32768 && high >= 0x10000U) high -= 0x10000U;
        return high | currentSeq;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _cts.Cancel();
        try
        {
            using var stopCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(900));
            await _controlClient.StopMediaStreamAsync(stopCts.Token).ConfigureAwait(false);
        }
        catch
        {
        }
        _audioUdp?.Dispose();
        _udp.Dispose();
        await _controlClient.DisposeAsync().ConfigureAwait(false);
        _decodeQueue.Writer.TryComplete();
        if (_rxTask is not null) { try { await _rxTask.ConfigureAwait(false); } catch { } }
        if (_decodeTask is not null) { try { await _decodeTask.ConfigureAwait(false); } catch { } }
        if (_rctlTask is not null) { try { await _rctlTask.ConfigureAwait(false); } catch { } }
        if (_audioRxTask is not null) { try { await _audioRxTask.ConfigureAwait(false); } catch { } }
        if (_audioRtcpTask is not null) { try { await _audioRtcpTask.ConfigureAwait(false); } catch { } }
        if (_livenessTask is not null) { try { await _livenessTask.ConfigureAwait(false); } catch { } }
        _cts.Dispose();
    }
}

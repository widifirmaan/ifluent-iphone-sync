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

    public async Task<bool> PingAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        pingCts.CancelAfter(timeout);
        try
        {
            return await _xpc.PingAndMeasureRttMsAsync(timeout, pingCts.Token).ConfigureAwait(false) is not null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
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

        await _xpc.SendObjectAsync(XpcObject.Dict(req), expectReply: true, ct).ConfigureAwait(false);
        var reply = await _xpc.ReceiveAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);

        if (reply.Get("CoreDevice.output") is { } output)
        {
            return output;
        }
        string? err = reply.Get("CoreDevice.error")?.Get("userInfo")?.Get("NSLocalizedDescription")?.AsString();
        throw new CoreDeviceException($"DisplayService {featureId} failed: {err ?? "rejected"}");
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
    private int _firSeq = 1;

    private readonly ushort _audioRemoteRtcpPort;
    private readonly uint _audioOurSsrc;
    private uint _audioTheirSsrc;
    private uint _audioHighestSeq;
    private uint _audioLastSrNtpMid;
    private long _audioLastSrTimestamp;

    private static readonly TimeSpan LivenessInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LivenessPingTimeout = TimeSpan.FromSeconds(2);
    private const int MaxMissedPings = 2;
    private readonly CancellationTokenSource _cts = new();
    private Task? _rxTask;
    private Task? _rctlTask;
    private Task? _audioRxTask;
    private Task? _audioRtcpTask;
    private Task? _livenessTask;
    private volatile bool _waitingForKeyframe;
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
        uint theirSsrc = Volatile.Read(ref _theirSsrc);
        if (_remoteRtcpPort == 0 || theirSsrc == 0) return Task.CompletedTask;
        byte fir = unchecked((byte)Interlocked.Increment(ref _firSeq));
        uint high = Volatile.Read(ref _highestSeq);
        byte[] pkt = RtcpCodec.BuildKeyframeRequest(_ourSsrc, theirSsrc, high, fir, "IphoneFluent");
        return SendUdpBestEffortAsync(_udp, _remoteRtcpPort, pkt, _cts.Token);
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
                else if (++missedPings >= MaxMissedPings)
                {
                    StreamFaulted?.Invoke(
                        "Display connection lost: no response from iPhone to keepalive pings.");
                    return;
                }

                await Task.Delay(LivenessInterval, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var datagram = await _udp.ReceiveAsync(ct).ConfigureAwait(false);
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
                uint extSeq = ExtendSequence(Volatile.Read(ref _highestSeq), rtp.SequenceNumber);
                Volatile.Write(ref _highestSeq, extSeq);

                var units = _depacketizer.PushPacket(in rtp);
                if (_depacketizer.TakeLossDetected())
                {
                    _waitingForKeyframe = true;
                    RequestKeyframeThrottled();
                }
                foreach (var au in units)
                {
                    if (_waitingForKeyframe)
                    {
                        if (!au.IsKeyframe)
                        {
                            continue;
                        }
                        _waitingForKeyframe = false;
                    }
                    Interlocked.Increment(ref _frameCounter);
                    if (_remoteRtcpPort != 0)
                    {
                        byte[] ack = RtcpCodec.BuildFrameAck(_ourSsrc, au.RtpTimestamp);
                        _ = SendUdpBestEffortAsync(_udp, _remoteRtcpPort, ack, ct);
                    }
                    AccessUnitReceived?.Invoke(au);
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
            StreamFaulted?.Invoke($"Display UDP receiver stopped: {ex.Message}");
        }
    }

    private async Task ReceiveAudioLoopAsync(TunnelUdpSocket audioUdp, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var datagram = await audioUdp.ReceiveAsync(ct).ConfigureAwait(false);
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
                Volatile.Write(ref _audioHighestSeq, ExtendSequence(Volatile.Read(ref _audioHighestSeq), rtp.SequenceNumber));

                AudioAccessUnitReceived?.Invoke(new AudioAccessUnit(
                    rtp.SequenceNumber,
                    rtp.Timestamp,
                    rtp.PayloadType,
                    rtp.Marker,
                    rtp.Payload.ToArray()));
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
            StreamFaulted?.Invoke($"Audio UDP receiver stopped: {ex.Message}");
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
        if (_rxTask is not null) { try { await _rxTask.ConfigureAwait(false); } catch { } }
        if (_rctlTask is not null) { try { await _rctlTask.ConfigureAwait(false); } catch { } }
        if (_audioRxTask is not null) { try { await _audioRxTask.ConfigureAwait(false); } catch { } }
        if (_audioRtcpTask is not null) { try { await _audioRtcpTask.ConfigureAwait(false); } catch { } }
        if (_livenessTask is not null) { try { await _livenessTask.ConfigureAwait(false); } catch { } }
        _cts.Dispose();
    }
}

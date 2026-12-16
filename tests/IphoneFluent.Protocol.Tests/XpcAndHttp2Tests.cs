using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.RemoteXpc;

namespace IphoneFluent.Protocol.Tests;

public sealed class XpcAndHttp2Tests
{
    [Fact]
    public void XpcObject_And_XpcMessage_RoundTrip_AllTypes()
    {
        var guid = Guid.Parse("12345678-9abc-4def-8123-456789abcdef");
        var date = new DateTimeOffset(2026, 8, 20, 12, 0, 0, TimeSpan.Zero);

        var obj = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["str"] = XpcObject.String("hello"),
            ["i64"] = XpcObject.Int64(-99),
            ["u64"] = XpcObject.UInt64(0x0100_0000_0000_0006UL),
            ["dbl"] = XpcObject.Double(3.14),
            ["flag"] = XpcObject.Bool(true),
            ["bin"] = XpcObject.Data([1, 2, 3, 4, 5]),
            ["uuid"] = XpcObject.Uuid(guid),
            ["when"] = XpcObject.Date(date),
            ["arr"] = XpcObject.Array([XpcObject.Int64(1), XpcObject.String("two")]),
            ["ft"] = XpcObject.FileTransfer(9, XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
            {
                ["s"] = XpcObject.UInt64(4096)
            }))
        });

        byte[] encodedMsg = new XpcMessage(XpcFlags.DataFlag | XpcFlags.AlwaysSet | XpcFlags.WantingReply, 77, obj).Encode();
        Assert.Equal(XpcMessage.Magic, BinaryPrimitives.ReadUInt32LittleEndian(encodedMsg.AsSpan(0, 4)));

        Assert.True(XpcMessage.TryDecode(encodedMsg, out var decodedMsg, out int consumed));
        Assert.Equal(encodedMsg.Length, consumed);
        Assert.Equal(77UL, decodedMsg!.MessageId);

        var dict = decodedMsg.Body!.DictValue!;
        Assert.Equal("hello", dict["str"].StringValue);
        Assert.Equal(-99L, dict["i64"].Int64Value);
        Assert.Equal(0x0100_0000_0000_0006UL, dict["u64"].UInt64Value);
        Assert.True(dict["flag"].BoolValue);
        Assert.Equal(guid, dict["uuid"].UuidValue);
        Assert.Equal(date, dict["when"].DateValue);
        Assert.Equal([1, 2, 3, 4, 5], dict["bin"].DataValue);
        Assert.Equal(9UL, dict["ft"].TransferMsgId);

        var roundPlist = decodedMsg.Body.ToPlist();
        Assert.Equal("hello", roundPlist.Get("str")?.AsString());
        Assert.Equal(guid.ToString("D"), roundPlist.Get("uuid")?.AsString());
    }

    [Fact]
    public void Http2Codec_RoundTripsSettingsWindowUpdateAndData()
    {
        byte[] sBytes = Http2Codec.SerializeSettings([
            new Http2Setting(Http2SettingId.MaxConcurrentStreams, 100),
            new Http2Setting(Http2SettingId.InitialWindowSize, 1048576)
        ]);
        byte[] wBytes = Http2Codec.SerializeWindowUpdate(3, 983041);
        byte[] dBytes = Http2Codec.SerializeData(1, "abc"u8, endStream: true);

        byte[] combined = [.. sBytes, .. wBytes, .. dBytes];
        int offset = 0;

        Assert.True(Http2Codec.TryParseFrame(combined.AsSpan(offset), out var f1, out int c1));
        offset += c1;
        var sf = Assert.IsType<Http2Frame.SettingsFrame>(f1);
        Assert.Equal(2, sf.Settings.Count);
        Assert.Equal(1048576u, sf.Settings[1].Value);

        Assert.True(Http2Codec.TryParseFrame(combined.AsSpan(offset), out var f2, out int c2));
        offset += c2;
        var wu = Assert.IsType<Http2Frame.WindowUpdateFrame>(f2);
        Assert.Equal(3u, wu.StreamId);
        Assert.Equal(983041u, wu.IncrementSize);

        Assert.True(Http2Codec.TryParseFrame(combined.AsSpan(offset), out var f3, out int c3));
        offset += c3;
        var df = Assert.IsType<Http2Frame.DataFrame>(f3);
        Assert.True(df.EndStream);
        Assert.Equal("abc", Encoding.UTF8.GetString(df.Payload));
        Assert.Equal(combined.Length, offset);
    }

    [Fact]
    public void Http2Codec_RoundTripsPingAndPingAck()
    {
        byte[] nonce = [1, 2, 3, 4, 5, 6, 7, 8];
        byte[] ping = Http2Codec.SerializePing(nonce, flags: 0x00);
        byte[] pong = Http2Codec.SerializePing(nonce, flags: 0x01);

        Assert.True(Http2Codec.TryParseFrame(ping, out var f1, out int c1));
        Assert.Equal(17, c1);
        var pf1 = Assert.IsType<Http2Frame.PingFrame>(f1);
        Assert.Equal((byte)0x00, pf1.Flags);
        Assert.Equal(nonce, pf1.OpaqueData);

        Assert.True(Http2Codec.TryParseFrame(pong, out var f2, out int c2));
        Assert.Equal(17, c2);
        var pf2 = Assert.IsType<Http2Frame.PingFrame>(f2);
        Assert.Equal((byte)0x01, pf2.Flags);
        Assert.Equal(nonce, pf2.OpaqueData);
    }

    [Fact]
    public async Task RemoteXpcClient_BackgroundPump_AcksServerPingPromptly()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            byte[] expectedNonce = [0xAA, 0xBB, 0xCC, 0xDD, 0x11, 0x22, 0x33, 0x44];
            Http2Frame.PingFrame? observedAck = null;

            Task serverTask = Task.Run(async () =>
            {
                using TcpClient srv = await listener.AcceptTcpClientAsync();
                NetworkStream ns = srv.GetStream();

                // Drain client preface + handshake quickly, then send server PING (flags=0).
                byte[] junk = new byte[1024];
                await ns.ReadAsync(junk);
                await ns.WriteAsync(Http2Codec.SerializeSettings([]));
                await ns.WriteAsync(Http2Codec.SerializePing(expectedNonce, flags: 0x00));
                await ns.FlushAsync();

                var buf = new List<byte>();
                byte[] scratch = new byte[512];
                DateTime deadline = DateTime.UtcNow.AddSeconds(3);
                while (DateTime.UtcNow < deadline && observedAck is null)
                {
                    int n = await ns.ReadAsync(scratch);
                    if (n == 0) break;
                    buf.AddRange(scratch.AsSpan(0, n));
                    while (Http2Codec.TryParseFrame(buf.ToArray(), out var frame, out int consumed))
                    {
                        buf.RemoveRange(0, consumed);
                        if (frame is Http2Frame.PingFrame pf && (pf.Flags & 0x01) != 0)
                        {
                            observedAck = pf;
                            break;
                        }
                    }
                }
            });

            using var cli = new TcpClient();
            await cli.ConnectAsync(IPAddress.Loopback, port);
            await using var xpc = new RemoteXpcClient(cli.GetStream());
            await xpc.DoHandshakeAsync();
            xpc.StartBackgroundPump();

            await serverTask;
            Assert.NotNull(observedAck);
            Assert.Equal(expectedNonce, observedAck!.OpaqueData);
            Assert.True(xpc.PingAcksSent >= 1);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task RemoteXpcClient_PingAndMeasureRttMsAsync_ResolvesOnMatchingAck()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Task serverTask = Task.Run(async () =>
            {
                using TcpClient srv = await listener.AcceptTcpClientAsync();
                NetworkStream ns = srv.GetStream();
                byte[] preface = new byte[Http2Codec.ClientPreface.Length];
                await ns.ReadExactlyAsync(preface);
                await ns.WriteAsync(Http2Codec.SerializeSettings([]));
                await ns.FlushAsync();

                var buf = new List<byte>();
                byte[] scratch = new byte[1024];
                DateTime deadline = DateTime.UtcNow.AddSeconds(4);
                while (DateTime.UtcNow < deadline)
                {
                    int n = await ns.ReadAsync(scratch);
                    if (n == 0) break;
                    buf.AddRange(scratch.AsSpan(0, n));
                    while (Http2Codec.TryParseFrame(buf.ToArray(), out var frame, out int consumed))
                    {
                        buf.RemoveRange(0, consumed);
                        if (frame is Http2Frame.PingFrame pf && (pf.Flags & 0x01) == 0)
                        {
                            await Task.Delay(15);
                            await ns.WriteAsync(Http2Codec.SerializePing(pf.OpaqueData, flags: 0x01));
                            await ns.FlushAsync();
                            return;
                        }
                    }
                }
            });

            using var cli = new TcpClient();
            await cli.ConnectAsync(IPAddress.Loopback, port);
            await using var xpc = new RemoteXpcClient(cli.GetStream());
            await xpc.DoHandshakeAsync();
            xpc.StartBackgroundPump();

            long? rtt = await xpc.PingAndMeasureRttMsAsync(TimeSpan.FromSeconds(2));
            await serverTask.WaitAsync(TimeSpan.FromSeconds(4));

            Assert.NotNull(rtt);
            Assert.InRange(rtt!.Value, 0, 1500);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task RemoteXpcClient_ReceiveAsyncCancellation_DoesNotLeakWaitersAndParsesNextFrame()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var readyToSend = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            Task serverTask = Task.Run(async () =>
            {
                using TcpClient srv = await listener.AcceptTcpClientAsync();
                NetworkStream ns = srv.GetStream();
                byte[] preface = new byte[Http2Codec.ClientPreface.Length];
                await ns.ReadExactlyAsync(preface);
                await ns.WriteAsync(Http2Codec.SerializeSettings([]));
                await ns.FlushAsync();

                await readyToSend.Task.WaitAsync(TimeSpan.FromSeconds(4));

                byte[] replyPayload = new XpcMessage(
                    XpcFlags.DataFlag | XpcFlags.AlwaysSet | XpcFlags.Reply,
                    42,
                    XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
                    {
                        ["ok"] = XpcObject.Bool(true)
                    })).Encode();
                await ns.WriteAsync(Http2Codec.SerializeData(RemoteXpcClient.ReplyChannel, replyPayload, endStream: false));
                await ns.FlushAsync();
            });

            using var cli = new TcpClient();
            await cli.ConnectAsync(IPAddress.Loopback, port);
            await using var xpc = new RemoteXpcClient(cli.GetStream());
            await xpc.DoHandshakeAsync();
            xpc.StartBackgroundPump();

            using (var timeoutCts = new CancellationTokenSource(60))
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => xpc.ReceiveAsync(TimeSpan.FromSeconds(5), timeoutCts.Token));
            }

            readyToSend.SetResult();
            PlistValue reply = await xpc.ReceiveAsync(TimeSpan.FromSeconds(3));
            Assert.True(reply.Get("ok")?.AsBool() ?? false);
            await serverTask.WaitAsync(TimeSpan.FromSeconds(4));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task RemoteXpcClient_DisposeAsyncWhilePumpBlocked_CompletesCleanly()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Task<TcpClient> acceptTask = listener.AcceptTcpClientAsync();

            using var cli = new TcpClient();
            await cli.ConnectAsync(IPAddress.Loopback, port);
            using TcpClient srv = await acceptTask.WaitAsync(TimeSpan.FromSeconds(3));

            var xpc = new RemoteXpcClient(cli.GetStream());
            await xpc.DoHandshakeAsync();
            xpc.StartBackgroundPump();

            await xpc.DisposeAsync();
        }
        finally
        {
            listener.Stop();
        }
    }
}

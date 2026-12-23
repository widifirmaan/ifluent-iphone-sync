using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using IphoneFluent.AppleProtocol.Plist;

namespace IphoneFluent.AppleProtocol.Usbmux;

public enum UsbmuxConnectionKind
{
    Usb,
    Network,
    Unknown
}

public sealed record UsbmuxDeviceInfo(
    uint DeviceId,
    string Udid,
    UsbmuxConnectionKind ConnectionKind,
    IPAddress? NetworkAddress,
    string RawConnectionType);

public abstract record UsbmuxListenEvent
{
    public sealed record Attached(UsbmuxDeviceInfo Device) : UsbmuxListenEvent;
    public sealed record Detached(uint DeviceId) : UsbmuxListenEvent;
}

public sealed class UsbmuxException : Exception
{
    public int? ErrorCode { get; }

    public UsbmuxException(string message, int? errorCode = null) : base(message)
    {
        ErrorCode = errorCode;
    }
}

// Pure C# client for Apple Mobile Device Service / usbmuxd (TCP 127.0.0.1:27015 on Windows).
public sealed class UsbmuxClient : IAsyncDisposable, IDisposable
{
    public const string DefaultHost = "127.0.0.1";
    public const int DefaultPort = 27015;
    private const uint ProtocolVersion = 1;
    private const uint PlistMessageType = 8;
    private const int HeaderSize = 16;
    private const int MaxPacketBytes = 16 * 1024 * 1024;

    private readonly TcpClient _tcpClient;
    private readonly NetworkStream _stream;
    private readonly SemaphoreSlim _rpcLock = new(1, 1);
    private int _tagCounterAsInt;
    private bool _disposed;

    private UsbmuxClient(TcpClient tcpClient, uint initialTag = 1)
    {
        _tcpClient = tcpClient;
        _stream = tcpClient.GetStream();
        _tagCounterAsInt = unchecked((int)initialTag);
    }

    public static async Task<UsbmuxClient> ConnectAsync(
        string host = DefaultHost,
        int port = DefaultPort,
        CancellationToken ct = default)
    {
        // Upstream (pymobiledevice3 usbmux.MuxConnection.create): probe with ReadBUID and read the
        // protocol version from the reply header. Version 0 = binary (legacy), 1 = plist; anything
        // else is unsupported. We only speak the plist protocol, so reject binary explicitly.
        var probeTcp = new TcpClient { NoDelay = true };
        try
        {
            await probeTcp.ConnectAsync(host, port, ct).ConfigureAwait(false);
            var probe = new UsbmuxClient(probeTcp);
            try
            {
                await probe.SendPlistAsync(probe.CreateBaseRequest("ReadBUID"), probe.NextTag(), ct).ConfigureAwait(false);
                uint version = await probe.ReadHeaderVersionAsync(ct).ConfigureAwait(false);
                if (version != ProtocolVersion)
                {
                    throw new UsbmuxException($"Unsupported usbmuxd protocol version {version}.");
                }
            }
            finally
            {
                probe.Dispose();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not UsbmuxException)
        {
            probeTcp.Dispose();
            throw new UsbmuxException($"Could not reach usbmuxd at {host}:{port}: {ex.Message}");
        }
        catch (UsbmuxException)
        {
            probeTcp.Dispose();
            throw;
        }

        var tcp = new TcpClient { NoDelay = true };
        try
        {
            await tcp.ConnectAsync(host, port, ct).ConfigureAwait(false);
            return new UsbmuxClient(tcp);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    private async Task<uint> ReadHeaderVersionAsync(CancellationToken ct)
    {
        byte[] header = new byte[HeaderSize];
        await _stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);
        uint totalLen = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0, 4));
        if (totalLen < HeaderSize || totalLen > MaxPacketBytes)
        {
            throw new UsbmuxException($"Invalid usbmuxd packet length {totalLen}.");
        }
        int payloadLen = (int)totalLen - HeaderSize;
        if (payloadLen > 0)
        {
            byte[] skip = new byte[payloadLen];
            await _stream.ReadExactlyAsync(skip, ct).ConfigureAwait(false);
        }
        return BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
    }

    public Stream DetachStream()
    {
        // The TcpClient owns the socket. Hand ownership of the underlying stream to the caller
        // without disposing it here; the client is disposed by the caller along with the stream.
        _disposed = true;
        return _stream;
    }

    public Task<IReadOnlyList<UsbmuxDeviceInfo>> ListDevicesAsync(CancellationToken ct = default)
    {
        var req = CreateBaseRequest("ListDevices");
        return SendRequestAsync(req, res =>
        {
            var listVal = res.Get("DeviceList")?.AsArray();
            if (listVal is null)
            {
                return (IReadOnlyList<UsbmuxDeviceInfo>)Array.Empty<UsbmuxDeviceInfo>();
            }

            var devices = new List<UsbmuxDeviceInfo>(listVal.Count);
            foreach (var item in listVal)
            {
                if (ParseDeviceEntry(item) is { } dev)
                {
                    devices.Add(dev);
                }
            }
            return devices;
        }, ct);
    }

    public Task<string> ReadBuidAsync(CancellationToken ct = default)
    {
        var req = CreateBaseRequest("ReadBUID");
        return SendRequestAsync(req, res =>
            res.Get("BUID")?.AsString()
            ?? throw new UsbmuxException("Missing BUID in ReadBUID response."), ct);
    }

    public Task<byte[]?> TryReadPairRecordAsync(string udid, CancellationToken ct = default)
    {
        var req = CreateBaseRequest("ReadPairRecord");
        req["PairRecordID"] = PlistValue.String(udid);
        return SendRequestAsync(req, res => res.Get("PairRecordData")?.AsData(), ct);
    }

    public async Task SavePairRecordAsync(
        string udid,
        uint deviceId,
        byte[] pairRecordXml,
        CancellationToken ct = default)
    {
        var req = CreateBaseRequest("SavePairRecord");
        req["PairRecordID"] = PlistValue.String(udid);
        req["DeviceID"] = PlistValue.Integer(deviceId);
        req["PairRecordData"] = PlistValue.Data(pairRecordXml);
        await SendRequestAsync(req, res =>
        {
            ThrowIfUsbmuxResultFailed(res, "SavePairRecord");
            return true;
        }, ct).ConfigureAwait(false);
    }

    public async Task DeletePairRecordAsync(string udid, CancellationToken ct = default)
    {
        var req = CreateBaseRequest("DeletePairRecord");
        req["PairRecordID"] = PlistValue.String(udid);
        await SendRequestAsync(req, res =>
        {
            ThrowIfUsbmuxResultFailed(res, "DeletePairRecord");
            return true;
        }, ct).ConfigureAwait(false);
    }

    // Upgrades this usbmuxd socket into a raw byte stream tunneled to the specified iPhone TCP port. After calling this method, the caller owns the returned stream and should not send more usbmuxd commands on this instance.
    public Task<Stream> ConnectToPortAsync(uint deviceId, ushort port, CancellationToken ct = default)
    {
        // Upstream passes socket.htons(port) in the plist PortNumber field; usbmuxd expects network byte order.
        ushort wirePort = BitConverter.IsLittleEndian
            ? BinaryPrimitives.ReverseEndianness(port)
            : port;

        var req = CreateBaseRequest("Connect");
        req["DeviceID"] = PlistValue.Integer(deviceId);
        req["PortNumber"] = PlistValue.Integer(wirePort);
        return SendRequestAsync<Stream>(req, res =>
        {
            ThrowIfUsbmuxResultFailed(res, $"Connect(port={port})");
            return DetachStream();
        }, ct);
    }

    public async IAsyncEnumerable<UsbmuxListenEvent> ListenAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var req = CreateBaseRequest("Listen");
        await _rpcLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed) throw new ObjectDisposedException(nameof(UsbmuxClient));
            uint tag = NextTag();
            await SendPlistAsync(req, tag, ct).ConfigureAwait(false);
            var ack = await ReadPlistAsync(tag, ct).ConfigureAwait(false);
            ThrowIfUsbmuxResultFailed(ack, "Listen");
        }
        finally
        {
            _rpcLock.Release();
        }

        while (!ct.IsCancellationRequested)
        {
            var msg = await ReadPlistAsync(expectedTag: null, ct).ConfigureAwait(false);
            string? msgType = msg.Get("MessageType")?.AsString();
            if (string.Equals(msgType, "Attached", StringComparison.Ordinal))
            {
                if (ParseDeviceEntry(msg) is { } dev)
                {
                    yield return new UsbmuxListenEvent.Attached(dev);
                }
            }
            else if (string.Equals(msgType, "Detached", StringComparison.Ordinal))
            {
                if (msg.Get("DeviceID")?.AsUInt64() is ulong id)
                {
                    yield return new UsbmuxListenEvent.Detached((uint)id);
                }
            }
        }
    }

    internal static byte[] FramePacket(uint tag, byte[] payload)
    {
        int totalLen = HeaderSize + payload.Length;
        byte[] packet = new byte[totalLen];
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0, 4), (uint)totalLen);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4, 4), ProtocolVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8, 4), PlistMessageType);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(12, 4), tag);
        Buffer.BlockCopy(payload, 0, packet, HeaderSize, payload.Length);
        return packet;
    }

    internal static UsbmuxDeviceInfo? ParseDeviceEntry(PlistValue entry)
    {
        var dict = entry.AsDict();
        if (dict is null) return null;

        var props = entry.Get("Properties")?.AsDict();
        if (props is null) return null;

        ulong? rawId = entry.Get("DeviceID")?.AsUInt64()
            ?? (props.TryGetValue("DeviceID", out var pid) ? pid.AsUInt64() : null);
        if (rawId is null) return null;

        string udid = props.TryGetValue("SerialNumber", out var sn) ? sn.AsString() ?? string.Empty : string.Empty;
        string connStr = props.TryGetValue("ConnectionType", out var ct) ? ct.AsString() ?? string.Empty : string.Empty;

        UsbmuxConnectionKind kind;
        IPAddress? ip = null;

        if (string.Equals(connStr, "USB", StringComparison.OrdinalIgnoreCase))
        {
            kind = UsbmuxConnectionKind.Usb;
        }
        else if (string.Equals(connStr, "Network", StringComparison.OrdinalIgnoreCase))
        {
            kind = UsbmuxConnectionKind.Network;
            if (props.TryGetValue("NetworkAddress", out var na) && na.AsData() is { } addrBytes)
            {
                ip = ParseSockAddr(addrBytes);
            }
        }
        else
        {
            kind = UsbmuxConnectionKind.Unknown;
        }

        return new UsbmuxDeviceInfo((uint)rawId.Value, udid, kind, ip, connStr);
    }

    internal static IPAddress? ParseSockAddr(ReadOnlySpan<byte> addr)
    {
        if (addr.Length < 8) return null;

        // macOS/iOS sends sockaddr with sin_len as byte 0; Windows sometimes puts sin_family at byte 0.
        byte family = addr[0] switch
        {
            0x10 or 0x1C => addr[1],
            _ => addr[0]
        };

        // AF_INET == 2
        if (family == 2 && addr.Length >= 8)
        {
            return new IPAddress(addr.Slice(4, 4));
        }

        // AF_INET6: Windows = 23, Linux = 10, Darwin = 30
        if ((family == 23 || family == 30 || family == 10) && addr.Length >= 24)
        {
            return new IPAddress(addr.Slice(8, 16));
        }

        return null;
    }

    private Dictionary<string, PlistValue> CreateBaseRequest(string messageType) => new(StringComparer.Ordinal)
    {
        ["MessageType"] = PlistValue.String(messageType),
        ["ProgName"] = PlistValue.String("IphoneFluent"),
        ["ClientVersionString"] = PlistValue.String("IphoneFluent-1.0"),
        ["kLibUSBMuxVersion"] = PlistValue.Integer(3)
    };

    private async Task<T> SendRequestAsync<T>(
        Dictionary<string, PlistValue> request,
        Func<PlistValue, T> handleResponse,
        CancellationToken ct)
    {
        await _rpcLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed) throw new ObjectDisposedException(nameof(UsbmuxClient));
            uint tag = NextTag();
            await SendPlistAsync(request, tag, ct).ConfigureAwait(false);
            var response = await ReadPlistAsync(tag, ct).ConfigureAwait(false);
            return handleResponse(response);
        }
        finally
        {
            _rpcLock.Release();
        }
    }

    private uint NextTag() => unchecked((uint)Interlocked.Increment(ref _tagCounterAsInt));

    private async Task SendPlistAsync(Dictionary<string, PlistValue> dict, uint tag, CancellationToken ct)
    {
        byte[] payload = PlistCodec.ToXmlBytes(PlistValue.Dict(dict));
        byte[] frame = FramePacket(tag, payload);
        await _stream.WriteAsync(frame, ct).ConfigureAwait(false);
        await _stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private async Task<PlistValue> ReadPlistAsync(uint? expectedTag, CancellationToken ct)
    {
        byte[] header = new byte[HeaderSize];
        await _stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);

        uint totalLen = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0, 4));
        if (totalLen < HeaderSize || totalLen > MaxPacketBytes)
        {
            throw new UsbmuxException($"Invalid usbmuxd packet length {totalLen}.");
        }

        if (expectedTag is uint tag)
        {
            uint responseTag = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12, 4));
            // Some implementations leave the tag at 0; reject only mismatched non-zero tags.
            if (responseTag != 0 && responseTag != tag)
            {
                throw new UsbmuxException($"usbmuxd response tag {responseTag} did not match request tag {tag}.");
            }
        }

        int payloadLen = (int)totalLen - HeaderSize;
        byte[] payload = new byte[payloadLen];
        if (payloadLen > 0)
        {
            await _stream.ReadExactlyAsync(payload, ct).ConfigureAwait(false);
        }
        return PlistCodec.Parse(payload);
    }

    private static void ThrowIfUsbmuxResultFailed(PlistValue res, string operation)
    {
        if (res.Get("Number")?.AsInt64() is not long code)
        {
            throw new UsbmuxException($"Missing Number status in usbmuxd {operation} response.");
        }
        if (code == 0) return;

        // Upstream UsbmuxdResult: 0 OK, 1 BadCommand, 2 BadDev, 3 ConnRefused, 4 NoSuchService, 6 BadVersion.
        string detail = code switch
        {
            1 => "BadCommand",
            2 => "BadDevice",
            3 => "ConnectionRefused",
            4 => "NoSuchService",
            6 => "BadVersion",
            _ => $"ErrorCode={code}"
        };
        throw new UsbmuxException($"usbmuxd {operation} failed: {detail}", (int)code);
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _tcpClient.Dispose();
            _disposed = true;
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}

using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace IphoneFluent.AppleProtocol.Tunnel;

public sealed record TunnelInfo(
    string ClientAddress,
    string Netmask,
    string ServerAddress,
    ushort Mtu,
    ushort ServerRsdPort,
    ushort? RsdLoopbackPort);

/// <summary>
/// Apple CDTunnel Layer-3 IPv6 packet framing over USB CoreDeviceProxy or Wi-Fi TLS-PSK.
/// </summary>
public sealed class CdTunnel : IAsyncDisposable, IDisposable
{
    private static readonly byte[] Magic = "CDTunnel"u8.ToArray();
    private const int Ipv6HeaderSize = 40;
    private const ushort DefaultMtu = 16000;

    private readonly Stream _stream;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private int _disposed;

    private CdTunnel(Stream stream, TunnelInfo info)
    {
        _stream = stream;
        Info = info;
    }

    public TunnelInfo Info { get; }

    public static async Task<CdTunnel> HandshakeAsync(Stream stream, CancellationToken ct = default)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "clientHandshakeRequest",
            mtu = DefaultMtu
        });

        byte[] frame = new byte[Magic.Length + 2 + body.Length];
        Buffer.BlockCopy(Magic, 0, frame, 0, Magic.Length);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(Magic.Length, 2), (ushort)body.Length);
        Buffer.BlockCopy(body, 0, frame, Magic.Length + 2, body.Length);

        await stream.WriteAsync(frame, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        byte[] header = new byte[Magic.Length + 2];
        await stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);
        if (!header.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            throw new InvalidDataException("Invalid CDTunnel handshake magic in response.");
        }

        int respLen = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(Magic.Length, 2));
        byte[] respBytes = new byte[respLen];
        await stream.ReadExactlyAsync(respBytes, ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(respBytes);
        var root = doc.RootElement;
        if (!root.TryGetProperty("clientParameters", out var clientParams))
        {
            throw new InvalidDataException("Missing clientParameters in CDTunnel handshake response.");
        }

        string clientAddr = clientParams.GetProperty("address").GetString()
            ?? throw new InvalidDataException("Missing CDTunnel client address.");
        string netmask = clientParams.TryGetProperty("netmask", out var nm) ? nm.GetString() ?? string.Empty : string.Empty;
        ushort mtu = clientParams.TryGetProperty("mtu", out var mv) && mv.TryGetUInt16(out ushort parsedMtu)
            ? parsedMtu
            : (ushort)1500;

        string serverAddr = root.GetProperty("serverAddress").GetString()
            ?? throw new InvalidDataException("Missing CDTunnel serverAddress.");
        ushort rsdPort = root.TryGetProperty("serverRSDPort", out var rp) && rp.TryGetUInt16(out ushort parsedRsd)
            ? parsedRsd
            : (ushort)0;
        ushort? loopbackPort = root.TryGetProperty("rsdLoopbackPort", out var lp) && lp.TryGetUInt16(out ushort parsedLb)
            ? parsedLb
            : null;

        return new CdTunnel(stream, new TunnelInfo(clientAddr, netmask, serverAddr, mtu, rsdPort, loopbackPort));
    }

    public async Task SendPacketAsync(ReadOnlyMemory<byte> ipv6Packet, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }
            await _stream.WriteAsync(ipv6Packet, ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public async Task<byte[]> ReceivePacketAsync(CancellationToken ct = default)
    {
        byte[] header = new byte[Ipv6HeaderSize];
        await _stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);
        ushort payloadLen = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4, 2));

        byte[] packet = new byte[Ipv6HeaderSize + payloadLen];
        Buffer.BlockCopy(header, 0, packet, 0, Ipv6HeaderSize);
        if (payloadLen > 0)
        {
            await _stream.ReadExactlyAsync(packet.AsMemory(Ipv6HeaderSize, payloadLen), ct).ConfigureAwait(false);
        }
        return packet;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _stream.Dispose();
            _sendLock.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            await _stream.DisposeAsync().ConfigureAwait(false);
            _sendLock.Dispose();
        }
    }
}

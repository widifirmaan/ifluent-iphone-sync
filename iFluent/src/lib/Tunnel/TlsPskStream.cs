using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace IphoneFluent.AppleProtocol.Tunnel;

public enum TlsPskCipherSuite : ushort
{
    Aes128CbcSha = 0x008C,
    Aes128GcmSha256 = 0x00A8,
    Aes256GcmSha384 = 0x00A9,
    Aes256CbcSha384 = 0x00AF
}

// Pure managed TLS 1.2 PSK stream (0x00A9 AES-256-GCM-SHA384, 0x00A8 AES-128-GCM-SHA256, 0x00AF AES-256-CBC-SHA384, 0x008C AES-128-CBC-SHA) compatible with Apple RemotePairing CDTunnel over Wi-Fi/Tailscale. iOS 18.2+ negotiates 0x00A9 (TLS_PSK_WITH_AES_256_GCM_SHA384).
public sealed class TlsPskStream : Stream
{
    private const byte ContentChangeCipherSpec = 0x14;
    private const byte ContentAlert = 0x15;
    private const byte ContentHandshake = 0x16;
    private const byte ContentApplicationData = 0x17;

    private const byte HsClientHello = 0x01;
    private const byte HsServerHello = 0x02;
    private const byte HsServerHelloDone = 0x0E;
    private const byte HsClientKeyExchange = 0x10;
    private const byte HsFinished = 0x14;

    private const int MaxRecordPlaintext = 16384;
    private const int MaxRecordPayload = MaxRecordPlaintext + 2048;

    private readonly Stream _inner;
    private readonly TlsPskCipherSuite _suite;
    private readonly byte[] _clientMacKey;
    private readonly byte[] _serverMacKey;
    private readonly byte[] _clientWriteKey;
    private readonly byte[] _serverWriteKey;
    private readonly byte[] _clientWriteIv;
    private readonly byte[] _serverWriteIv;
    private readonly AesGcm? _clientAesGcm;
    private readonly AesGcm? _serverAesGcm;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _readLock = new(1, 1);

    private ulong _writeSeq = 1; // Seq 0 consumed by Client Finished
    private ulong _readSeq;
    private readonly List<byte> _decryptedBuffer = new();
    private readonly byte[] _recordHeaderScratch = new byte[5];
    private int _decryptedReadPos;
    private int _disposeStarted;

    private TlsPskStream(
        Stream inner,
        TlsPskCipherSuite suite,
        byte[] clientMacKey,
        byte[] serverMacKey,
        byte[] clientWriteKey,
        byte[] serverWriteKey,
        byte[] clientWriteIv,
        byte[] serverWriteIv,
        ulong serverReadSeq)
    {
        _inner = inner;
        _suite = suite;
        _clientMacKey = clientMacKey;
        _serverMacKey = serverMacKey;
        _clientWriteKey = clientWriteKey;
        _serverWriteKey = serverWriteKey;
        _clientWriteIv = clientWriteIv;
        _serverWriteIv = serverWriteIv;
        _readSeq = serverReadSeq;
        if (suite is TlsPskCipherSuite.Aes128GcmSha256 or TlsPskCipherSuite.Aes256GcmSha384)
        {
            _clientAesGcm = new AesGcm(clientWriteKey, 16);
            _serverAesGcm = new AesGcm(serverWriteKey, 16);
        }
    }

    public static async Task<TlsPskStream> AuthenticateAsClientAsync(
        Stream stream,
        byte[] psk,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(psk);
        if (psk.Length == 0) throw new ArgumentException("PSK must not be empty.", nameof(psk));

        byte[] clientRandom = RandomNumberGenerator.GetBytes(32);
        byte[] serverRandom = new byte[32];
        ushort selectedSuiteRaw = 0;
        var transcript = new List<byte>();
        // 1. ClientHello offering 0x00A8 (AES-128-GCM-SHA256, iOS default), 0x00AF, and 0x008C
        byte[] chBody =
        [
            0x03, 0x03, // TLS 1.2
            .. clientRandom,
            0x00,       // session_id len = 0
            0x00, 0x08, // cipher suites byte len = 8
            0x00, 0xA9, // TLS_PSK_WITH_AES_256_GCM_SHA384 (iOS 18.2+ default)
            0x00, 0xA8,
            0x00, 0xAF,
            0x00, 0x8C,
            0x01, 0x00  // compression: null
        ];
        byte[] ch = MakeHandshake(HsClientHello, chBody);
        transcript.AddRange(ch);
        await stream.WriteAsync(MakeRecord(ContentHandshake, ch), ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        // 2. Read ServerHello + optional ServerKeyExchange + ServerHelloDone.
        // A fragmented handshake may span multiple TLS records; accumulate bytes until the
        // ServerHelloDone message is complete instead of rejecting records whose first message
        // is only partially present.
        var handshakeBuf = new List<byte>();
        while (true)
        {
            var (ctType, payload) = await ReadRecordAsync(stream, ct).ConfigureAwait(false);
            if (ctType == ContentAlert)
            {
                byte lvl = payload.Length > 0 ? payload[0] : (byte)0;
                byte desc = payload.Length > 1 ? payload[1] : (byte)0;
                throw new IOException($"TLS-PSK handshake alert (level={lvl}, desc={desc}).");
            }
            if (ctType != ContentHandshake)
            {
                throw new IOException($"Expected TLS handshake record, got 0x{ctType:X2}.");
            }

            handshakeBuf.AddRange(payload);
            byte[] hs = handshakeBuf.ToArray();
            int pos = 0;
            bool sawServerHelloDone = false;
            while (pos + 4 <= hs.Length)
            {
                byte msgType = hs[pos];
                int msgLen = (hs[pos + 1] << 16) | (hs[pos + 2] << 8) | hs[pos + 3];
                if (pos + 4 + msgLen > hs.Length) break;

                if (msgType == HsServerHello && msgLen >= 35)
                {
                    Buffer.BlockCopy(hs, pos + 6, serverRandom, 0, 32);
                    int sidLen = hs[pos + 38];
                    if (pos + 39 + sidLen + 2 <= pos + 4 + msgLen)
                    {
                        selectedSuiteRaw = BinaryPrimitives.ReadUInt16BigEndian(hs.AsSpan(pos + 39 + sidLen, 2));
                    }
                }
                else if (msgType == HsServerHelloDone && msgLen == 0)
                {
                    sawServerHelloDone = true;
                }

                pos += 4 + msgLen;
            }

            if (sawServerHelloDone)
            {
                transcript.AddRange(hs.AsSpan(0, pos));
                break;
            }
        }

        if (selectedSuiteRaw is not ((ushort)TlsPskCipherSuite.Aes256GcmSha384
            or (ushort)TlsPskCipherSuite.Aes128GcmSha256
            or (ushort)TlsPskCipherSuite.Aes256CbcSha384
            or (ushort)TlsPskCipherSuite.Aes128CbcSha))
        {
            throw new IOException($"Server selected unsupported PSK cipher suite 0x{selectedSuiteRaw:X4}.");
        }
        var suite = (TlsPskCipherSuite)selectedSuiteRaw;

        // 3. Key derivation (RFC 4279 + RFC 5246 + RFC 5487 GCM)
        byte[] premaster = BuildPskPremaster(psk);
        byte[] masterSeed = [.. clientRandom, .. serverRandom];
        byte[] masterSecret = Prf(premaster, "master secret"u8, masterSeed, 48, suite);

        byte[] kbSeed = [.. serverRandom, .. clientRandom];
        byte[] clientMacKey = Array.Empty<byte>();
        byte[] serverMacKey = Array.Empty<byte>();
        byte[] clientWriteKey;
        byte[] serverWriteKey;
        byte[] clientWriteIv = Array.Empty<byte>();
        byte[] serverWriteIv = Array.Empty<byte>();

        if (suite == TlsPskCipherSuite.Aes256GcmSha384)
        {
            // RFC 5487: key_block = client_write_key(32) | server_write_key(32) | client_write_IV(4) | server_write_IV(4)
            byte[] keyBlock = Prf(masterSecret, "key expansion"u8, kbSeed, 72, suite);
            clientWriteKey = keyBlock[0..32];
            serverWriteKey = keyBlock[32..64];
            clientWriteIv = keyBlock[64..68];
            serverWriteIv = keyBlock[68..72];
        }
        else if (suite == TlsPskCipherSuite.Aes128GcmSha256)
        {
            byte[] keyBlock = Prf(masterSecret, "key expansion"u8, kbSeed, 40, suite);
            clientWriteKey = keyBlock[0..16];
            serverWriteKey = keyBlock[16..32];
            clientWriteIv = keyBlock[32..36];
            serverWriteIv = keyBlock[36..40];
        }
        else
        {
            int macLen = suite == TlsPskCipherSuite.Aes256CbcSha384 ? 48 : 20;
            int keyLen = suite == TlsPskCipherSuite.Aes256CbcSha384 ? 32 : 16;
            byte[] keyBlock = Prf(masterSecret, "key expansion"u8, kbSeed, macLen * 2 + keyLen * 2, suite);
            int offset = 0;
            clientMacKey = keyBlock[offset..(offset + macLen)]; offset += macLen;
            serverMacKey = keyBlock[offset..(offset + macLen)]; offset += macLen;
            clientWriteKey = keyBlock[offset..(offset + keyLen)]; offset += keyLen;
            serverWriteKey = keyBlock[offset..(offset + keyLen)];
        }

        // 4. ClientKeyExchange (empty PSK identity)
        byte[] cke = MakeHandshake(HsClientKeyExchange, [0x00, 0x00]);
        transcript.AddRange(cke);
        await stream.WriteAsync(MakeRecord(ContentHandshake, cke), ct).ConfigureAwait(false);

        // 5. ChangeCipherSpec
        await stream.WriteAsync(MakeRecord(ContentChangeCipherSpec, [0x01]), ct).ConfigureAwait(false);

        // 6. Encrypted Client Finished (seq=0)
        byte[] transcriptHash = HashTranscript([.. transcript], suite);
        byte[] clientVerify = Prf(masterSecret, "client finished"u8, transcriptHash, 12, suite);
        byte[] finishedMsg = MakeHandshake(HsFinished, clientVerify);
        transcript.AddRange(finishedMsg);

        byte[] encFinished = EncryptRecord(clientWriteKey, clientWriteIv, clientMacKey, 0, ContentHandshake, finishedMsg, suite, null);
        await stream.WriteAsync(MakeRecord(ContentHandshake, encFinished), ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        // 7. Read server ChangeCipherSpec + Encrypted Server Finished
        byte[] expectedServerVerify = Prf(
            masterSecret, "server finished"u8, HashTranscript([.. transcript], suite), 12, suite);
        ulong serverSeq = 0;
        while (true)
        {
            var (ctType, payload) = await ReadRecordAsync(stream, ct).ConfigureAwait(false);
            if (ctType == ContentAlert)
            {
                byte lvl = payload.Length > 0 ? payload[0] : (byte)0;
                byte desc = payload.Length > 1 ? payload[1] : (byte)0;
                throw new IOException($"TLS-PSK server alert after Finished (level={lvl}, desc={desc}).");
            }
            if (ctType == ContentChangeCipherSpec)
            {
                continue;
            }
            if (ctType is ContentHandshake or ContentApplicationData)
            {
                byte[] plain = DecryptRecord(serverWriteKey, serverWriteIv, serverMacKey, serverSeq, ContentHandshake, payload, suite, null);
                serverSeq++;
                if (plain.Length == 4 + expectedServerVerify.Length && plain[0] == HsFinished)
                {
                    if (!CryptographicOperations.FixedTimeEquals(
                        plain.AsSpan(4, expectedServerVerify.Length), expectedServerVerify))
                    {
                        throw new IOException("TLS-PSK server Finished verification failed.");
                    }
                    break;
                }
            }
        }

        return new TlsPskStream(stream, suite, clientMacKey, serverMacKey, clientWriteKey, serverWriteKey, clientWriteIv, serverWriteIv, serverSeq);
    }

    public async Task WriteApplicationDataAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            int pos = 0;
            while (pos < data.Length)
            {
                int take = Math.Min(MaxRecordPlaintext, data.Length - pos);
                byte[] enc = EncryptRecord(
                    _clientWriteKey,
                    _clientWriteIv,
                    _clientMacKey,
                    _writeSeq++,
                    ContentApplicationData,
                    data.Slice(pos, take).Span,
                    _suite,
                    _clientAesGcm);
                await _inner.WriteAsync(MakeRecord(ContentApplicationData, enc), ct).ConfigureAwait(false);
                pos += take;
            }
            await _inner.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await WriteApplicationDataAsync(buffer, cancellationToken).ConfigureAwait(false);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteApplicationDataAsync(buffer.AsMemory(offset, count), cancellationToken);

    public override void Write(byte[] buffer, int offset, int count) =>
        WriteApplicationDataAsync(buffer.AsMemory(offset, count)).GetAwaiter().GetResult();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.Length == 0) return 0;

        await _readLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (_decryptedReadPos >= _decryptedBuffer.Count)
            {
                _decryptedBuffer.Clear();
                _decryptedReadPos = 0;

                int hdrRead = await ReadExactlyOrEofAsync(_inner, _recordHeaderScratch, cancellationToken).ConfigureAwait(false);
                if (hdrRead == 0)
                {
                    return 0;
                }

                byte ctType = _recordHeaderScratch[0];
                if (_recordHeaderScratch[1] != 0x03 && _recordHeaderScratch[1] != 0x02)
                {
                    throw new IOException($"Invalid TLS-PSK record major version 0x{_recordHeaderScratch[1]:X2}.");
                }
                int len = BinaryPrimitives.ReadUInt16BigEndian(_recordHeaderScratch.AsSpan(3, 2));
                if (len > MaxRecordPayload)
                {
                    throw new IOException($"TLS-PSK record length {len} exceeds maximum.");
                }
                byte[] payload = new byte[len];
                await _inner.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);

                if (ctType == ContentAlert)
                {
                    // After ChangeCipherSpec, TLS 1.2 alert records are encrypted like application data.
                    byte[] alertPlain = DecryptRecord(
                        _serverWriteKey, _serverWriteIv, _serverMacKey, _readSeq,
                        ContentAlert, payload, _suite, _serverAesGcm);
                    _readSeq++;
                    if (alertPlain.Length >= 2 && alertPlain[1] == 0) return 0; // close_notify
                    throw new IOException($"TLS-PSK alert received during data transfer (desc={(alertPlain.Length > 1 ? alertPlain[1] : 0)}).");
                }
                if (ctType != ContentApplicationData)
                {
                    throw new IOException($"Expected TLS ApplicationData (0x17), got 0x{ctType:X2}.");
                }

                byte[] plain = DecryptRecord(_serverWriteKey, _serverWriteIv, _serverMacKey, _readSeq++, ContentApplicationData, payload, _suite, _serverAesGcm);
                _decryptedBuffer.AddRange(plain);
            }

            int avail = _decryptedBuffer.Count - _decryptedReadPos;
            int toCopy = Math.Min(buffer.Length, avail);
            CollectionsMarshal.AsSpan(_decryptedBuffer).Slice(_decryptedReadPos, toCopy).CopyTo(buffer.Span);
            _decryptedReadPos += toCopy;
            return toCopy;
        }
        finally
        {
            _readLock.Release();
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).GetAwaiter().GetResult();

    public override void Flush() => _inner.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

    private static async Task<int> ReadExactlyOrEofAsync(Stream s, byte[] dest, CancellationToken ct)
    {
        int read = 0;
        while (read < dest.Length)
        {
            int n = await s.ReadAsync(dest.AsMemory(read), ct).ConfigureAwait(false);
            if (n == 0)
            {
                if (read == 0) return 0;
                throw new EndOfStreamException("Unexpected EOF mid-TLS record header.");
            }
            read += n;
        }
        return read;
    }

    private static async Task<(byte ContentType, byte[] Payload)> ReadRecordAsync(Stream stream, CancellationToken ct)
    {
        byte[] header = new byte[5];
        await stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);
        if (header[1] != 0x03 && header[1] != 0x02)
        {
            throw new IOException($"Invalid TLS-PSK record major version 0x{header[1]:X2}.");
        }
        int len = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(3, 2));
        if (len > MaxRecordPayload)
        {
            throw new IOException($"TLS-PSK record length {len} exceeds maximum.");
        }
        byte[] payload = new byte[len];
        if (len > 0)
        {
            await stream.ReadExactlyAsync(payload, ct).ConfigureAwait(false);
        }
        return (header[0], payload);
    }

    private static byte[] MakeRecord(byte contentType, byte[] payload)
    {
        byte[] rec = new byte[5 + payload.Length];
        rec[0] = contentType;
        rec[1] = 0x03;
        rec[2] = 0x03;
        BinaryPrimitives.WriteUInt16BigEndian(rec.AsSpan(3, 2), (ushort)payload.Length);
        Buffer.BlockCopy(payload, 0, rec, 5, payload.Length);
        return rec;
    }

    private static byte[] MakeHandshake(byte msgType, byte[] body)
    {
        byte[] msg = new byte[4 + body.Length];
        msg[0] = msgType;
        msg[1] = (byte)((body.Length >> 16) & 0xFF);
        msg[2] = (byte)((body.Length >> 8) & 0xFF);
        msg[3] = (byte)(body.Length & 0xFF);
        Buffer.BlockCopy(body, 0, msg, 4, body.Length);
        return msg;
    }

    private static byte[] BuildPskPremaster(byte[] psk)
    {
        byte[] pm = new byte[4 + psk.Length * 2];
        BinaryPrimitives.WriteUInt16BigEndian(pm.AsSpan(0, 2), (ushort)psk.Length);
        BinaryPrimitives.WriteUInt16BigEndian(pm.AsSpan(2 + psk.Length, 2), (ushort)psk.Length);
        Buffer.BlockCopy(psk, 0, pm, 4 + psk.Length, psk.Length);
        return pm;
    }

    private static byte[] Prf(byte[] secret, ReadOnlySpan<byte> label, byte[] seed, int length, TlsPskCipherSuite suite)
    {
        byte[] labelSeed = new byte[label.Length + seed.Length];
        label.CopyTo(labelSeed);
        Buffer.BlockCopy(seed, 0, labelSeed, label.Length, seed.Length);

        byte[] a = ComputePrfHmac(secret, labelSeed, suite);
        using var ms = new MemoryStream(length);
        while (ms.Length < length)
        {
            byte[] input = [.. a, .. labelSeed];
            ms.Write(ComputePrfHmac(secret, input, suite));
            a = ComputePrfHmac(secret, a, suite);
        }
        byte[] result = ms.ToArray();
        return result.Length == length ? result : result[..length];
    }

    private static byte[] ComputePrfHmac(byte[] key, byte[] data, TlsPskCipherSuite suite) =>
        suite is TlsPskCipherSuite.Aes256CbcSha384 or TlsPskCipherSuite.Aes256GcmSha384
            ? HMACSHA384.HashData(key, data)
            : HMACSHA256.HashData(key, data);

    private static byte[] ComputeRecordMac(
        byte[] macKey,
        ulong seq,
        byte contentType,
        ReadOnlySpan<byte> data,
        TlsPskCipherSuite suite)
    {
        byte[] macInput = new byte[13 + data.Length];
        BinaryPrimitives.WriteUInt64BigEndian(macInput.AsSpan(0, 8), seq);
        macInput[8] = contentType;
        macInput[9] = 0x03;
        macInput[10] = 0x03;
        BinaryPrimitives.WriteUInt16BigEndian(macInput.AsSpan(11, 2), (ushort)data.Length);
        data.CopyTo(macInput.AsSpan(13));

        return suite == TlsPskCipherSuite.Aes256CbcSha384
            ? HMACSHA384.HashData(macKey, macInput)
            : HMACSHA1.HashData(macKey, macInput);
    }

    private static byte[] HashTranscript(byte[] transcript, TlsPskCipherSuite suite) =>
        suite is TlsPskCipherSuite.Aes256CbcSha384 or TlsPskCipherSuite.Aes256GcmSha384
            ? SHA384.HashData(transcript)
            : SHA256.HashData(transcript);

    private static byte[] EncryptRecord(
        byte[] writeKey,
        byte[] iv4,
        byte[] macKey,
        ulong seq,
        byte contentType,
        ReadOnlySpan<byte> plaintext,
        TlsPskCipherSuite suite,
        AesGcm? aesGcm)
    {
        if (suite is TlsPskCipherSuite.Aes128GcmSha256 or TlsPskCipherSuite.Aes256GcmSha384)
        {
            Span<byte> nonce = stackalloc byte[12];
            iv4.CopyTo(nonce[..4]);
            BinaryPrimitives.WriteUInt64BigEndian(nonce[4..], seq);

            Span<byte> aad = stackalloc byte[13];
            BinaryPrimitives.WriteUInt64BigEndian(aad[..8], seq);
            aad[8] = contentType;
            aad[9] = 0x03;
            aad[10] = 0x03;
            BinaryPrimitives.WriteUInt16BigEndian(aad[11..], (ushort)plaintext.Length);

            byte[] output = new byte[8 + plaintext.Length + 16];
            nonce[4..].CopyTo(output.AsSpan(0, 8));
            if (aesGcm is null)
            {
                using var oneShot = new AesGcm(writeKey, 16);
                oneShot.Encrypt(nonce, plaintext, output.AsSpan(8, plaintext.Length), output.AsSpan(8 + plaintext.Length, 16), aad);
            }
            else
            {
                aesGcm.Encrypt(nonce, plaintext, output.AsSpan(8, plaintext.Length), output.AsSpan(8 + plaintext.Length, 16), aad);
            }
            return output;
        }

        byte[] mac = ComputeRecordMac(macKey, seq, contentType, plaintext, suite);
        int baseLen = plaintext.Length + mac.Length;
        int padLen = 16 - (baseLen % 16);
        byte padByte = (byte)(padLen - 1);

        byte[] padded = new byte[baseLen + padLen];
        plaintext.CopyTo(padded);
        mac.CopyTo(padded.AsSpan(plaintext.Length));
        padded.AsSpan(baseLen).Fill(padByte);

        byte[] iv = RandomNumberGenerator.GetBytes(16);
        using var aes = Aes.Create();
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.None;
        aes.Key = writeKey;
        aes.IV = iv;

        using var enc = aes.CreateEncryptor();
        byte[] cipher = enc.TransformFinalBlock(padded, 0, padded.Length);
        return [.. iv, .. cipher];
    }

    private static byte[] DecryptRecord(
        byte[] readKey,
        byte[] iv4,
        byte[] macKey,
        ulong seq,
        byte contentType,
        byte[] encrypted,
        TlsPskCipherSuite suite,
        AesGcm? aesGcm)
    {
        if (suite is TlsPskCipherSuite.Aes128GcmSha256 or TlsPskCipherSuite.Aes256GcmSha384)
        {
            if (encrypted.Length < 24)
            {
                throw new IOException($"Invalid TLS GCM record length {encrypted.Length}.");
            }

            Span<byte> nonce = stackalloc byte[12];
            iv4.CopyTo(nonce[..4]);
            encrypted.AsSpan(0, 8).CopyTo(nonce[4..]);

            int ctLen = encrypted.Length - 24;
            Span<byte> aad = stackalloc byte[13];
            BinaryPrimitives.WriteUInt64BigEndian(aad[..8], seq);
            aad[8] = contentType;
            aad[9] = 0x03;
            aad[10] = 0x03;
            BinaryPrimitives.WriteUInt16BigEndian(aad[11..], (ushort)ctLen);

            byte[] gcmPlain = new byte[ctLen];
            if (aesGcm is null)
            {
                using var oneShot = new AesGcm(readKey, 16);
                oneShot.Decrypt(nonce, encrypted.AsSpan(8, ctLen), encrypted.AsSpan(encrypted.Length - 16, 16), gcmPlain, aad);
            }
            else
            {
                aesGcm.Decrypt(nonce, encrypted.AsSpan(8, ctLen), encrypted.AsSpan(encrypted.Length - 16, 16), gcmPlain, aad);
            }
            return gcmPlain;
        }

        if (encrypted.Length < 32 || (encrypted.Length % 16) != 0)
        {
            throw new IOException($"Invalid TLS CBC record length {encrypted.Length}.");
        }

        byte[] iv = encrypted[..16];
        using var aes = Aes.Create();
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.None;
        aes.Key = readKey;
        aes.IV = iv;

        using var dec = aes.CreateDecryptor();
        byte[] decrypted = dec.TransformFinalBlock(encrypted, 16, encrypted.Length - 16);
        if (decrypted.Length == 0)
        {
            throw new IOException("Empty decrypted TLS record.");
        }

        int padVal = decrypted[^1];
        int contentLen = decrypted.Length - (padVal + 1);
        int macLen = suite == TlsPskCipherSuite.Aes256CbcSha384 ? 48 : 20;
        if (contentLen < macLen)
        {
            throw new IOException("TLS padding exceeds decrypted record size.");
        }
        for (int i = contentLen; i < decrypted.Length; i++)
        {
            if (decrypted[i] != padVal)
            {
                throw new IOException("Invalid TLS PKCS#7 padding byte.");
            }
        }

        var plaintext = decrypted.AsSpan(0, contentLen - macLen);
        var actualMac = decrypted.AsSpan(contentLen - macLen, macLen);
        byte[] expectedMac = ComputeRecordMac(macKey, seq, contentType, plaintext, suite);
        if (!CryptographicOperations.FixedTimeEquals(actualMac, expectedMac))
        {
            throw new IOException("TLS MAC verification failed.");
        }

        return plaintext.ToArray();
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    private bool _disposedResources;

    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _disposeStarted, 1) == 0)
        {
            DisposeCryptoResources();
            _inner.Dispose();
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) == 0)
        {
            DisposeCryptoResources();
            await _inner.DisposeAsync().ConfigureAwait(false);
        }
        await base.DisposeAsync().ConfigureAwait(false);
    }

    private void DisposeCryptoResources()
    {
        if (_disposedResources) return;
        _disposedResources = true;
        _clientAesGcm?.Dispose();
        _serverAesGcm?.Dispose();
    }
}

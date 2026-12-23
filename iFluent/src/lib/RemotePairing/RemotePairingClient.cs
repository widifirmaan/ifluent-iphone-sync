using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.Security;

namespace IphoneFluent.AppleProtocol.RemotePairing;

public sealed record PeerDeviceInfo(
    string AccountId,
    byte[] AltIrk,
    string Model,
    string Name,
    string RemotePairingUdid);

public sealed class RemotePairingException : Exception
{
    public RemotePairingException(string message) : base(message) { }
}

// Pure C# RemotePairing protocol client over RPPairing JSON-framed TCP/Lockdown stream. Performs Pair-Verify, pinless/consent SRP Pair-Setup, and createListener for TLS-PSK CDTunnel.
public sealed class RemotePairingClient : IAsyncDisposable, IDisposable
{
    private static readonly byte[] Magic = "RPPairing"u8.ToArray();
    private const int WireProtocolVersion = 19;

    private readonly Stream _stream;
    private readonly string _sendingHost;
    private readonly byte[] _localAltIrk;
    private int _sequenceNumber;
    private ulong _encryptedSequenceNumber;
    private byte[] _encryptionKey = new byte[32];
    private byte[] _clientCipherKey = new byte[32];
    private byte[] _serverCipherKey = new byte[32];

    public RemotePairingClient(Stream stream, string sendingHost)
    {
        _stream = stream;
        _sendingHost = sendingHost;
        _localAltIrk = RandomNumberGenerator.GetBytes(16);
        DeriveMainCiphers();
    }

    public byte[] EncryptionKey => _encryptionKey;
    public PeerDeviceInfo? PairedPeer { get; private set; }

    public async Task<(RemotePairingIdentity Identity, PeerDeviceInfo? Peer)> PairOrVerifyAsync(
        RemotePairingIdentity? existingIdentity,
        Func<Task<string>>? pinCallback = null,
        CancellationToken ct = default)
    {
        if (existingIdentity is not null)
        {
            await AttemptPairVerifyAsync(attemptPairVerify: true, ct).ConfigureAwait(false);
            bool verified = await TryValidatePairingAsync(existingIdentity, ct).ConfigureAwait(false);
            if (!verified)
            {
                throw new RemotePairingException("Stored RemotePairing identity rejected; reopen connection for fresh Pair-Setup.");
            }
            return (existingIdentity, PairedPeer);
        }

        await AttemptPairVerifyAsync(attemptPairVerify: false, ct).ConfigureAwait(false);

        var (priv, pub) = AppleCrypto.GenerateEd25519KeyPair();
        var fresh = new RemotePairingIdentity(
            AppleCrypto.CreateUuidV3DnsUpper(_sendingHost),
            pub,
            priv,
            null,
            null);

        var peer = await PairSetupAsync(fresh, pinCallback, ct).ConfigureAwait(false);
        var updatedIdentity = fresh with
        {
            AltIrk = peer.AltIrk,
            AccountId = peer.AccountId
        };
        return (updatedIdentity, peer);
    }

    public Task AttemptPairVerifyAsync(CancellationToken ct = default) =>
        AttemptPairVerifyAsync(attemptPairVerify: true, ct);

    public async Task AttemptPairVerifyAsync(bool attemptPairVerify, CancellationToken ct = default)
    {
        var req = new JsonObject
        {
            ["request"] = new JsonObject
            {
                ["_0"] = new JsonObject
                {
                    ["handshake"] = new JsonObject
                    {
                        ["_0"] = new JsonObject
                        {
                            ["hostOptions"] = new JsonObject
                            {
                                ["attemptPairVerify"] = attemptPairVerify
                            },
                            ["wireProtocolVersion"] = WireProtocolVersion
                        }
                    }
                }
            }
        };

        await SendPlainJsonAsync(req, ct).ConfigureAwait(false);
        var resp = await ReceiveJsonAsync(ct).ConfigureAwait(false);
        if (resp["message"]?["plain"]?["_0"]?["response"]?["_1"]?["handshake"]?["_0"] is null)
        {
            throw new RemotePairingException("Missing handshake._0 in attemptPairVerify response.");
        }
    }

    public async Task<bool> TryValidatePairingAsync(RemotePairingIdentity identity, CancellationToken ct = default)
    {
        var (xPriv, xPub) = AppleCrypto.GenerateX25519KeyPair();

        byte[] m1Tlv = Tlv8Codec.Serialize([
            new TlvEntry(TlvTag.State, [0x01]),
            new TlvEntry(TlvTag.PublicKey, xPub)
        ]);
        await SendPairingDataAsync(m1Tlv, "verifyManualPairing", startNewSession: true, includeSendingHost: false, ct)
            .ConfigureAwait(false);

        byte[] m2Raw = await ReceivePairingDataBytesAsync(ct).ConfigureAwait(false);
        var m2Tlv = Tlv8Codec.Deserialize(m2Raw);
        if (Tlv8Codec.Contains(m2Tlv, TlvTag.ErrorResponse))
        {
            await SendPairVerifyFailedAsync(ct).ConfigureAwait(false);
            return false;
        }

        byte[] peerPub = Tlv8Codec.Collect(m2Tlv, TlvTag.PublicKey);
        if (peerPub.Length != 32)
        {
            throw new RemotePairingException($"Unexpected X25519 peer public key length {peerPub.Length}.");
        }

        byte[] sharedSecret = AppleCrypto.ComputeX25519SharedSecret(xPriv, peerPub);
        _encryptionKey = sharedSecret;

        byte[] pvKey = AppleCrypto.HkdfSha512(
            sharedSecret,
            "Pair-Verify-Encrypt-Salt"u8,
            "Pair-Verify-Encrypt-Info"u8,
            32);

        byte[] idBytes = Encoding.UTF8.GetBytes(identity.Identifier);
        byte[] signBuf = new byte[32 + idBytes.Length + 32];
        Buffer.BlockCopy(xPub, 0, signBuf, 0, 32);
        Buffer.BlockCopy(idBytes, 0, signBuf, 32, idBytes.Length);
        Buffer.BlockCopy(peerPub, 0, signBuf, 32 + idBytes.Length, 32);

        byte[] sig = AppleCrypto.SignEd25519(identity.PrivateKey, signBuf);
        byte[] m3Plain = Tlv8Codec.Serialize([
            new TlvEntry(TlvTag.Identifier, idBytes),
            new TlvEntry(TlvTag.Signature, sig)
        ]);

        byte[] m3Cipher = AppleCrypto.ChaCha20Poly1305Encrypt(
            pvKey,
            "\0\0\0\0PV-Msg03"u8,
            m3Plain);

        byte[] m3Tlv = Tlv8Codec.Serialize([
            new TlvEntry(TlvTag.State, [0x03]),
            new TlvEntry(TlvTag.EncryptedData, m3Cipher)
        ]);
        await SendPairingDataAsync(m3Tlv, "verifyManualPairing", startNewSession: false, includeSendingHost: false, ct)
            .ConfigureAwait(false);

        byte[] m4Raw = await ReceivePairingDataBytesAsync(ct).ConfigureAwait(false);
        var m4Tlv = Tlv8Codec.Deserialize(m4Raw);
        if (Tlv8Codec.Contains(m4Tlv, TlvTag.ErrorResponse))
        {
            await SendPairVerifyFailedAsync(ct).ConfigureAwait(false);
            return false;
        }

        DeriveMainCiphers();
        return true;
    }

    public async Task<PeerDeviceInfo> PairSetupAsync(
        RemotePairingIdentity identity,
        Func<Task<string>>? pinCallback = null,
        CancellationToken ct = default)
    {
        byte[] m1Tlv = Tlv8Codec.Serialize([
            new TlvEntry(TlvTag.Method, [0x00]),
            new TlvEntry(TlvTag.State, [0x01])
        ]);
        await SendPairingDataAsync(m1Tlv, "setupManualPairing", startNewSession: true, includeSendingHost: true, ct)
            .ConfigureAwait(false);

        var env = await ReceiveJsonAsync(ct).ConfigureAwait(false);
        var ev = env["message"]?["plain"]?["_0"]?["event"]?["_0"]
            ?? throw new RemotePairingException("Missing event._0 in pair consent response.");

        if (ev["pairingRejectedWithError"] is JsonNode errNode)
        {
            string? desc = errNode["wrappedError"]?["userInfo"]?["NSLocalizedDescription"]?.GetValue<string>();
            throw new RemotePairingException($"Pairing rejected by iPhone: {desc ?? "unknown"}");
        }

        string pin;
        byte[] m2Raw;
        if (ev["awaitingUserConsent"] is not null)
        {
            pin = "000000";
            m2Raw = await ReceivePairingDataBytesAsync(ct).ConfigureAwait(false);
        }
        else
        {
            string b64 = ev["pairingData"]?["_0"]?["data"]?.GetValue<string>()
                ?? throw new RemotePairingException("Missing pairingData in pair consent response.");
            m2Raw = Convert.FromBase64String(b64);
            pin = pinCallback is not null ? await pinCallback().ConfigureAwait(false) : "000000";
        }

        var m2Tlv = Tlv8Codec.Deserialize(m2Raw);
        if (Tlv8Codec.Contains(m2Tlv, TlvTag.ErrorResponse))
        {
            // Upstream describe_pairing_error: ERROR code + optional RETRY_DELAY (little-endian seconds).
            byte[] errCode = Tlv8Codec.Collect(m2Tlv, TlvTag.ErrorResponse);
            string codeName = errCode.Length > 0 ? (errCode[0] switch
            {
                0x01 => "UNKNOWN", 0x02 => "AUTHENTICATION", 0x03 => "BACKOFF", 0x04 => "UNKNOWN_PEER",
                0x05 => "MAX_PEERS", 0x06 => "MAX_TRIES", 0x07 => "PERMISSION", 0x08 => "OWNERSHIP_FAILURE",
                0x09 => "ACCESS", 0x0A => "UNSUPPORTED", _ => $"0x{errCode[0]:X2}"
            }) : "UNKNOWN";
            string delay = string.Empty;
            byte[] retry = Tlv8Codec.Collect(m2Tlv, TlvTag.RetryDelay);
            if (retry.Length > 0)
            {
                ulong seconds = 0;
                for (int i = 0; i < Math.Min(8, retry.Length); i++) seconds |= (ulong)retry[i] << (8 * i);
                delay = $"; retry in {seconds} seconds";
            }
            throw new RemotePairingException($"iPhone rejected pair-setup: {codeName}{delay}.");
        }

        byte[] salt = Tlv8Codec.Collect(m2Tlv, TlvTag.Salt);
        byte[] serverB = Tlv8Codec.Collect(m2Tlv, TlvTag.PublicKey);
        if (salt.Length == 0 || serverB.Length == 0)
        {
            throw new RemotePairingException("Missing SRP salt or public key in pair-setup M2.");
        }

        byte[] aPriv = RandomNumberGenerator.GetBytes(32);
        byte[] aPub = AppleSrp6a.ComputePublicEphemeral(aPriv);
        var srp = AppleSrp6a.ProcessServerChallenge(aPriv, "Pair-Setup", pin.Length > 6 ? pin[..6] : pin, salt, serverB);

        byte[] m3Tlv = Tlv8Codec.Serialize([
            new TlvEntry(TlvTag.State, [0x03]),
            new TlvEntry(TlvTag.PublicKey, aPub),
            new TlvEntry(TlvTag.Proof, srp.ClientProofM1)
        ]);
        await SendPairingDataAsync(m3Tlv, "setupManualPairing", startNewSession: false, includeSendingHost: true, ct)
            .ConfigureAwait(false);

        byte[] m4Raw = await ReceivePairingDataBytesAsync(ct).ConfigureAwait(false);
        var m4Tlv = Tlv8Codec.Deserialize(m4Raw);
        byte[] serverM2 = Tlv8Codec.Collect(m4Tlv, TlvTag.Proof);
        if (serverM2.Length == 0 || !AppleSrp6a.VerifyServerProof(srp, serverM2))
        {
            throw new RemotePairingException("SRP-6a server proof verification failed.");
        }

        _encryptionKey = srp.SessionKey;
        DeriveMainCiphers();

        byte[] setupKey = AppleCrypto.HkdfSha512(
            _encryptionKey,
            "Pair-Setup-Encrypt-Salt"u8,
            "Pair-Setup-Encrypt-Info"u8,
            32);

        byte[] ctrlX = AppleCrypto.HkdfSha512(
            _encryptionKey,
            "Pair-Setup-Controller-Sign-Salt"u8,
            "Pair-Setup-Controller-Sign-Info"u8,
            32);

        byte[] idBytes = Encoding.UTF8.GetBytes(identity.Identifier);
        byte[] signBuf = new byte[ctrlX.Length + idBytes.Length + identity.PublicKey.Length];
        Buffer.BlockCopy(ctrlX, 0, signBuf, 0, ctrlX.Length);
        Buffer.BlockCopy(idBytes, 0, signBuf, ctrlX.Length, idBytes.Length);
        Buffer.BlockCopy(identity.PublicKey, 0, signBuf, ctrlX.Length + idBytes.Length, identity.PublicKey.Length);
        byte[] sig = AppleCrypto.SignEd25519(identity.PrivateKey, signBuf);

        var opackDict = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["altIRK"] = PlistValue.Data(_localAltIrk),
            ["btAddr"] = PlistValue.String("11:22:33:44:55:66"),
            ["mac"] = PlistValue.Data([0x11, 0x22, 0x33, 0x44, 0x55, 0x66]),
            ["remotepairing_serial_number"] = PlistValue.String("AAAAAAAAAAAA"),
            ["accountID"] = PlistValue.String(identity.Identifier),
            ["model"] = PlistValue.String("computer-model"),
            ["name"] = PlistValue.String(_sendingHost)
        });
        byte[] opackInfo = OpackCodec.Encode(opackDict);

        byte[] m5Plain = Tlv8Codec.Serialize([
            new TlvEntry(TlvTag.Identifier, idBytes),
            new TlvEntry(TlvTag.PublicKey, identity.PublicKey),
            new TlvEntry(TlvTag.Signature, sig),
            new TlvEntry(TlvTag.Info, opackInfo)
        ]);
        byte[] m5Cipher = AppleCrypto.ChaCha20Poly1305Encrypt(setupKey, "\0\0\0\0PS-Msg05"u8, m5Plain);

        byte[] m5Tlv = Tlv8Codec.Serialize([
            new TlvEntry(TlvTag.EncryptedData, m5Cipher),
            new TlvEntry(TlvTag.State, [0x05])
        ]);
        await SendPairingDataAsync(m5Tlv, "setupManualPairing", startNewSession: false, includeSendingHost: true, ct)
            .ConfigureAwait(false);

        byte[] m6Raw = await ReceivePairingDataBytesAsync(ct).ConfigureAwait(false);
        var m6Tlv = Tlv8Codec.Deserialize(m6Raw);
        if (Tlv8Codec.Contains(m6Tlv, TlvTag.ErrorResponse))
        {
            throw new RemotePairingException("iPhone returned TLV ErrorResponse during pair-setup M6.");
        }

        byte[] m6Cipher = Tlv8Codec.Collect(m6Tlv, TlvTag.EncryptedData);
        byte[] m6Plain = AppleCrypto.ChaCha20Poly1305Decrypt(setupKey, "\0\0\0\0PS-Msg06"u8, m6Cipher);
        var peerTlv = Tlv8Codec.Deserialize(m6Plain);
        byte[] peerInfoRaw = Tlv8Codec.Collect(peerTlv, TlvTag.Info);
        if (peerInfoRaw.Length == 0)
        {
            throw new RemotePairingException("Missing OPACK peer info in pair-setup M6.");
        }

        var peerDict = OpackCodec.Decode(peerInfoRaw);
        // Upstream pair_setup device_info uses remotepairing_serial_number (not remotepairing_udid).
        var peerInfo = new PeerDeviceInfo(
            peerDict.Get("accountID")?.AsString() ?? string.Empty,
            peerDict.Get("altIRK")?.AsData() ?? throw new RemotePairingException("Missing altIRK in peer info."),
            peerDict.Get("model")?.AsString() ?? string.Empty,
            peerDict.Get("name")?.AsString() ?? string.Empty,
            peerDict.Get("remotepairing_serial_number")?.AsString()
                ?? peerDict.Get("remotepairing_udid")?.AsString()
                ?? string.Empty);

        PairedPeer = peerInfo;
        return peerInfo;
    }

    public async Task<ushort> CreateTcpTunnelListenerAsync(CancellationToken ct = default)
    {
        var req = new JsonObject
        {
            ["request"] = new JsonObject
            {
                ["_0"] = new JsonObject
                {
                    ["createListener"] = new JsonObject
                    {
                        ["key"] = Convert.ToBase64String(_encryptionKey),
                        ["peerConnectionsInfo"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["owningPID"] = Environment.ProcessId,
                                ["owningProcessName"] = "CoreDeviceService"
                            }
                        },
                        ["transportProtocolType"] = "tcp"
                    }
                }
            }
        };

        var resp = await SendReceiveEncryptedRequestAsync(req, ct).ConfigureAwait(false);
        var portNode = resp["createListener"]?["port"]
            ?? throw new RemotePairingException($"Missing createListener.port in response: {resp.ToJsonString()}");
        return portNode.GetValue<ushort>();
    }

    // Ported from pymobiledevice3 remote/tunnel_service.py _create_remote_unlock(): request the device's remote-unlock host key (used as EscrowBag for RSD lockdown service check-in). Returns null when the device does not support remote unlock (e.g. tvOS).
    public async Task<byte[]?> TryCreateRemoteUnlockKeyAsync(CancellationToken ct = default)
    {
        var req = new JsonObject
        {
            ["request"] = new JsonObject
            {
                ["_0"] = new JsonObject
                {
                    ["createRemoteUnlockKey"] = new JsonObject()
                }
            }
        };
        try
        {
            var resp = await SendReceiveEncryptedRequestAsync(req, ct).ConfigureAwait(false);
            string? hostKey = resp["createRemoteUnlockKey"]?["hostKey"]?.GetValue<string>();
            return string.IsNullOrEmpty(hostKey) ? null : Convert.FromBase64String(hostKey);
        }
        catch (RemotePairingException)
        {
            return null;
        }
    }

    private async Task<JsonNode> SendReceiveEncryptedRequestAsync(JsonObject request, CancellationToken ct)
    {
        byte[] plaintext = Encoding.UTF8.GetBytes(request.ToJsonString());
        byte[] nonce = new byte[12];
        BinaryPrimitives.WriteUInt64LittleEndian(nonce.AsSpan(0, 8), _encryptedSequenceNumber);

        byte[] ciphertext = AppleCrypto.ChaCha20Poly1305Encrypt(_clientCipherKey, nonce, plaintext);
        var envelope = new JsonObject
        {
            ["message"] = new JsonObject
            {
                ["streamEncrypted"] = new JsonObject
                {
                    ["_0"] = Convert.ToBase64String(ciphertext)
                }
            },
            ["originatedBy"] = "host",
            ["sequenceNumber"] = _sequenceNumber++
        };
        await WriteFrameJsonAsync(envelope, ct).ConfigureAwait(false);

        var respEnv = await ReceiveJsonAsync(ct).ConfigureAwait(false);
        string b64 = respEnv["message"]?["streamEncrypted"]?["_0"]?.GetValue<string>()
            ?? throw new RemotePairingException("Missing streamEncrypted._0 in encrypted response.");

        byte[] decBytes = AppleCrypto.ChaCha20Poly1305Decrypt(
            _serverCipherKey,
            nonce,
            Convert.FromBase64String(b64));
        _encryptedSequenceNumber++;

        var respNode = JsonNode.Parse(decBytes)
            ?? throw new RemotePairingException("Invalid JSON in decrypted RemotePairing response.");
        return respNode["response"]?["_1"]
            ?? throw new RemotePairingException("Missing response._1 in decrypted RemotePairing response.");
    }

    private async Task SendPairVerifyFailedAsync(CancellationToken ct)
    {
        var ev = new JsonObject
        {
            ["event"] = new JsonObject
            {
                ["_0"] = new JsonObject
                {
                    ["pairVerifyFailed"] = new JsonObject()
                }
            }
        };
        await SendPlainJsonAsync(ev, ct).ConfigureAwait(false);
    }

    private Task SendPairingDataAsync(
        byte[] tlvData,
        string kind,
        bool startNewSession,
        bool includeSendingHost,
        CancellationToken ct)
    {
        var inner = new JsonObject
        {
            ["data"] = Convert.ToBase64String(tlvData),
            ["kind"] = kind,
            ["startNewSession"] = startNewSession
        };
        if (includeSendingHost)
        {
            inner["sendingHost"] = _sendingHost;
        }

        var payload = new JsonObject
        {
            ["event"] = new JsonObject
            {
                ["_0"] = new JsonObject
                {
                    ["pairingData"] = new JsonObject
                    {
                        ["_0"] = inner
                    }
                }
            }
        };
        return SendPlainJsonAsync(payload, ct);
    }

    private Task SendPlainJsonAsync(JsonObject plainValue, CancellationToken ct)
    {
        var envelope = new JsonObject
        {
            ["message"] = new JsonObject
            {
                ["plain"] = new JsonObject
                {
                    ["_0"] = plainValue
                }
            },
            ["originatedBy"] = "host",
            ["sequenceNumber"] = _sequenceNumber++
        };
        return WriteFrameJsonAsync(envelope, ct);
    }

    private async Task WriteFrameJsonAsync(JsonObject envelope, CancellationToken ct)
    {
        byte[] json = Encoding.UTF8.GetBytes(envelope.ToJsonString());
        if (json.Length > ushort.MaxValue)
        {
            throw new RemotePairingException($"RPPairing frame too large ({json.Length} bytes).");
        }
        byte[] frame = new byte[Magic.Length + 2 + json.Length];
        Buffer.BlockCopy(Magic, 0, frame, 0, Magic.Length);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(Magic.Length, 2), (ushort)json.Length);
        Buffer.BlockCopy(json, 0, frame, Magic.Length + 2, json.Length);

        await _stream.WriteAsync(frame, ct).ConfigureAwait(false);
        await _stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private async Task<JsonNode> ReceiveJsonAsync(CancellationToken ct)
    {
        byte[] hdr = new byte[Magic.Length + 2];
        await _stream.ReadExactlyAsync(hdr, ct).ConfigureAwait(false);
        if (!hdr.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            throw new RemotePairingException("Invalid RPPairing magic header in response.");
        }
        int len = BinaryPrimitives.ReadUInt16BigEndian(hdr.AsSpan(Magic.Length, 2));
        byte[] body = new byte[len];
        if (len > 0)
        {
            await _stream.ReadExactlyAsync(body, ct).ConfigureAwait(false);
        }
        return JsonNode.Parse(body) ?? throw new RemotePairingException("Empty JSON in RPPairing frame.");
    }

    private async Task<byte[]> ReceivePairingDataBytesAsync(CancellationToken ct)
    {
        var env = await ReceiveJsonAsync(ct).ConfigureAwait(false);
        var ev0 = env["message"]?["plain"]?["_0"]?["event"]?["_0"]
            ?? throw new RemotePairingException("Missing event._0 in pairingData response.");

        if (ev0["pairingRejectedWithError"] is JsonNode errNode)
        {
            string? desc = errNode["wrappedError"]?["userInfo"]?["NSLocalizedDescription"]?.GetValue<string>();
            throw new RemotePairingException($"Pairing rejected by iPhone: {desc ?? "unknown"}");
        }

        string b64 = ev0["pairingData"]?["_0"]?["data"]?.GetValue<string>()
            ?? throw new RemotePairingException("Missing pairingData._0.data in response.");
        return Convert.FromBase64String(b64);
    }

    private void DeriveMainCiphers()
    {
        _clientCipherKey = AppleCrypto.HkdfSha512(_encryptionKey, ReadOnlySpan<byte>.Empty, "ClientEncrypt-main"u8, 32);
        _serverCipherKey = AppleCrypto.HkdfSha512(_encryptionKey, ReadOnlySpan<byte>.Empty, "ServerEncrypt-main"u8, 32);
    }

    public void Dispose() => _stream.Dispose();
    public ValueTask DisposeAsync() => _stream.DisposeAsync();
}

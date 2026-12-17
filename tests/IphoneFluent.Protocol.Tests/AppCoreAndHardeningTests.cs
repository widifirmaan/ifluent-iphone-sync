using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using IphoneFluent.App.Services;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.RemoteXpc;
using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Tunnel;
using IphoneFluent.Clipboard;

namespace IphoneFluent.Protocol.Tests;

public sealed class AppCoreAndHardeningTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "IphoneFluentHardening_" + Guid.NewGuid().ToString("N"));

    private string NewTempSubdir()
    {
        string dir = Path.Combine(_tempDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void AppPreferencesStore_FlushesPendingUpdate_AndDisposePersists()
    {
        string dir = NewTempSubdir();
        using (var store = new AppPreferencesStore(dir))
        {
            store.Update(p => p with { AutoForwardAudioOnConnect = true });
            store.Flush();
            string path = Path.Combine(dir, "settings.json");
            Assert.True(File.Exists(path));
            Assert.Contains("\"AutoForwardAudioOnConnect\": true", File.ReadAllText(path));
        }

        string dir2 = NewTempSubdir();
        var store2 = new AppPreferencesStore(dir2);
        store2.Update(p => p with { PcAudioVolumePercent = 42 });
        store2.Dispose();
        Assert.Contains("\"PcAudioVolumePercent\": 42",
            File.ReadAllText(Path.Combine(dir2, "settings.json")));

        using var reloaded = new AppPreferencesStore(dir2);
        Assert.Equal(42, reloaded.Current.PcAudioVolumePercent);
    }

    [Fact]
    public async Task SessionLogWriter_WritesQueuedLines_AndRotatesFiles()
    {
        string dir = NewTempSubdir();
        string path = Path.Combine(dir, "session.log");
        var writer = new SessionLogWriter(path, maxBytes: 4096, maxBackups: 2);
        writer.StartSession("--- session ---");
        string payload = new('x', 900);
        for (int i = 0; i < 12; i++)
        {
            writer.Enqueue($"{i}-{payload}");
        }
        writer.Flush(2000);
        Assert.True(File.Exists(path));
        Assert.True(File.Exists(path + ".1"));

        // Flush must not close the writer permanently.
        writer.Enqueue("after-flush");
        writer.Flush(2000);
        Assert.Contains("after-flush", File.ReadAllText(path));
        await writer.DisposeAsync();
    }

    [Fact]
    public void SyntheticPasteTracker_ConsumesKeyUpOnce_AndExpiresStaleEntries()
    {
        var tracker = new SyntheticPasteTracker(TimeSpan.FromMilliseconds(250));
        long now = Environment.TickCount64;
        tracker.NoteSyntheticPaste(now);
        Assert.True(tracker.TryConsumePhysicalKeyUp(now + 50));
        Assert.False(tracker.TryConsumePhysicalKeyUp(now + 100));
        Assert.Equal(0, tracker.PendingCount);

        tracker.NoteSyntheticPaste(now + 1000);
        Assert.False(tracker.TryConsumePhysicalKeyUp(now + 1300)); // beyond 250ms TTL
    }

    [Fact]
    public void SingleInstanceGuard_SecondarySignalsPrimary()
    {
        string name = @"Local\IphoneFluent.Test." + Guid.NewGuid().ToString("N");
        using var primary = new SingleInstanceGuard(name);
        Assert.True(primary.IsPrimary);

        using var activated = new ManualResetEventSlim(false);
        primary.ListenForActivation(() => activated.Set(), name);

        using (var secondary = new SingleInstanceGuard(name))
        {
            Assert.False(secondary.IsPrimary);
            SingleInstanceGuard.SignalPrimary(name);
        }

        Assert.True(activated.Wait(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void TailscaleInstallerSignature_RejectsUnsignedAndMissingFiles()
    {
        string dir = NewTempSubdir();
        string file = Path.Combine(dir, "fake.msi");
        File.WriteAllBytes(file, [0x4D, 0x53, 0x49, 0x00]);
        Assert.False(TailscaleService.VerifyInstallerSignature(file));
        Assert.False(TailscaleService.VerifyInstallerSignature(Path.Combine(dir, "missing.msi")));
    }

    [Fact]
    public void DeviceSecretVault_ProtectsAltIrk_AndQuarantinesCorruptFile()
    {
        string dir = NewTempSubdir();
        var vault = new DeviceSecretVault(dir);
        const string udid = "00008140-ALTIRK-TEST";
        byte[] altIrk = [0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0x00];
        var (edPriv, edPub) = AppleCrypto.GenerateEd25519KeyPair();
        vault.SaveDevice(new StoredDeviceRecord
        {
            Udid = udid,
            DeviceName = "AltIrk iPhone",
            RemotePairingIdentity = new RemotePairingIdentity("host", edPub, edPriv, altIrk, "acct")
        });

        string diskFile = Path.Combine(dir, "devices", $"{udid}.vault.json");
        string raw = File.ReadAllText(diskFile);
        Assert.DoesNotContain(Convert.ToBase64String(altIrk), raw, StringComparison.Ordinal);
        Assert.Contains("ProtectedAltIrkBase64", raw);
        Assert.Equal(altIrk, vault.LoadDevice(udid)?.RemotePairingIdentity?.AltIrk);

        File.WriteAllText(diskFile, "{ not valid json", Encoding.UTF8);
        Assert.Null(vault.LoadDevice(udid));
        Assert.False(File.Exists(diskFile));
        Assert.True(File.Exists(diskFile + ".corrupt"));
    }

    [Fact]
    public async Task ImageTranscoder_RejectsRgbaSizeOverflow()
    {
        await Assert.ThrowsAsync<ArgumentException>(
            () => ImageTranscoder.EncodeRgbaToPngAsync(new byte[4], 50_000, 50_000));
    }

    [Fact]
    public void XpcObject_DecodeRejectsExcessiveNesting()
    {
        var ms = new MemoryStream();
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(header[..4], XpcObject.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], XpcObject.Version);
        ms.Write(header);
        Span<byte> node = stackalloc byte[12];
        for (int i = 0; i < 70; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(node[..4], (uint)XpcKind.Array);
            BinaryPrimitives.WriteUInt32LittleEndian(node[4..8], 0);
            BinaryPrimitives.WriteUInt32LittleEndian(node[8..12], 1);
            ms.Write(node);
        }
        Span<byte> nullObj = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(nullObj, (uint)XpcKind.Null);
        ms.Write(nullObj);

        Assert.Throws<FormatException>(() => XpcObject.Decode(ms.ToArray()));
    }

    [Fact]
    public void PlistCodec_ParseXmlRejectsExcessiveNesting()
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\"?><plist version=\"1.0\">");
        for (int i = 0; i < 70; i++) sb.Append("<array>");
        for (int i = 0; i < 70; i++) sb.Append("</array>");
        sb.Append("</plist>");
        Assert.Throws<FormatException>(() => PlistCodec.ParseXml(sb.ToString()));
    }

    [Fact]
    public async Task TlsPskStream_RejectsTamperedServerFinished()
    {
        byte[] psk = RandomNumberGenerator.GetBytes(32);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Task serverTask = Task.Run(async () =>
        {
            try
            {
                using var srvTcp = await listener.AcceptTcpClientAsync();
                using var ns = srvTcp.GetStream();

                byte[] chHdr = new byte[5];
                await ns.ReadExactlyAsync(chHdr);
                int chLen = BinaryPrimitives.ReadUInt16BigEndian(chHdr.AsSpan(3, 2));
                byte[] chHs = new byte[chLen];
                await ns.ReadExactlyAsync(chHs);
                byte[] clientRandom = chHs[6..38];

                byte[] serverRandom = RandomNumberGenerator.GetBytes(32);
                byte[] shBody = [0x03, 0x03, .. serverRandom, 0x00, 0x00, 0xA8, 0x00];
                byte[] shHs = [0x02, 0x00, 0x00, (byte)shBody.Length, .. shBody];
                byte[] shdHs = [0x0E, 0x00, 0x00, 0x00];
                byte[] hsAll = [.. shHs, .. shdHs];
                await ns.WriteAsync(new byte[] { 0x16, 0x03, 0x03, 0x00, (byte)hsAll.Length }.Concat(hsAll).ToArray());

                byte[] pms = new byte[4 + psk.Length * 2];
                BinaryPrimitives.WriteUInt16BigEndian(pms.AsSpan(0, 2), (ushort)psk.Length);
                BinaryPrimitives.WriteUInt16BigEndian(pms.AsSpan(2 + psk.Length, 2), (ushort)psk.Length);
                psk.CopyTo(pms.AsSpan(4 + psk.Length));

                static byte[] Prf256(byte[] secret, ReadOnlySpan<byte> label, byte[] seed, int len)
                {
                    byte[] ls = [.. label, .. seed];
                    byte[] a = HMACSHA256.HashData(secret, ls);
                    var outMs = new MemoryStream();
                    while (outMs.Length < len)
                    {
                        byte[] combined = [.. a, .. ls];
                        outMs.Write(HMACSHA256.HashData(secret, combined));
                        a = HMACSHA256.HashData(secret, a);
                    }
                    return outMs.ToArray()[..len];
                }

                byte[] master = Prf256(pms, "master secret"u8, [.. clientRandom, .. serverRandom], 48);
                byte[] kb = Prf256(master, "key expansion"u8, [.. serverRandom, .. clientRandom], 40);
                byte[] cliKey = kb[0..16], srvKey = kb[16..32], cliIv4 = kb[32..36], srvIv4 = kb[36..40];

                byte[] ckeRecHdr = new byte[5];
                await ns.ReadExactlyAsync(ckeRecHdr);
                byte[] ckeHs = new byte[BinaryPrimitives.ReadUInt16BigEndian(ckeRecHdr.AsSpan(3, 2))];
                await ns.ReadExactlyAsync(ckeHs);
                byte[] ccsRec = new byte[6];
                await ns.ReadExactlyAsync(ccsRec);
                byte[] finRecHdr = new byte[5];
                await ns.ReadExactlyAsync(finRecHdr);
                byte[] finBody = new byte[BinaryPrimitives.ReadUInt16BigEndian(finRecHdr.AsSpan(3, 2))];
                await ns.ReadExactlyAsync(finBody);

                byte[] transcript = [.. chHs, .. shHs, .. shdHs, .. ckeHs];
                byte[] finPlain = new byte[finBody.Length - 24];
                using (var gcm = new AesGcm(cliKey, 16))
                {
                    byte[] aad = new byte[13];
                    aad[8] = 0x16; aad[9] = 0x03; aad[10] = 0x03;
                    BinaryPrimitives.WriteUInt16BigEndian(aad.AsSpan(11, 2), (ushort)finPlain.Length);
                    byte[] nonce = [.. cliIv4, .. finBody[0..8]];
                    gcm.Decrypt(nonce, finBody.AsSpan(8, finPlain.Length), finBody.AsSpan(finBody.Length - 16, 16), finPlain, aad);
                }

                byte[] fullTranscript = [.. transcript, .. finPlain];
                byte[] srvVd = Prf256(master, "server finished"u8, SHA256.HashData(fullTranscript), 12);
                srvVd[0] ^= 0xFF; // tamper verify_data

                byte[] srvFinHs = [0x14, 0x00, 0x00, 0x0C, .. srvVd];
                byte[] srvFinEnc = new byte[8 + srvFinHs.Length + 16];
                using (var gcm = new AesGcm(srvKey, 16))
                {
                    byte[] aad = new byte[13];
                    aad[8] = 0x16; aad[9] = 0x03; aad[10] = 0x03;
                    BinaryPrimitives.WriteUInt16BigEndian(aad.AsSpan(11, 2), (ushort)srvFinHs.Length);
                    byte[] nonce0 = [.. srvIv4, .. new byte[8]];
                    gcm.Encrypt(nonce0, srvFinHs, srvFinEnc.AsSpan(8, srvFinHs.Length), srvFinEnc.AsSpan(8 + srvFinHs.Length, 16), aad);
                }

                await ns.WriteAsync(new byte[] { 0x14, 0x03, 0x03, 0x00, 0x01, 0x01 });
                await ns.WriteAsync(new byte[] { 0x16, 0x03, 0x03, 0x00, (byte)srvFinEnc.Length }.Concat(srvFinEnc).ToArray());
            }
            catch
            {
                // Client is expected to abort after the tampered Finished.
            }
        });

        try
        {
            using var cliTcp = new TcpClient();
            await cliTcp.ConnectAsync(IPAddress.Loopback, port);
            await Assert.ThrowsAnyAsync<IOException>(
                () => TlsPskStream.AuthenticateAsClientAsync(cliTcp.GetStream(), psk));
        }
        finally
        {
            listener.Stop();
            await Task.WhenAny(serverTask, Task.Delay(1000));
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }
}

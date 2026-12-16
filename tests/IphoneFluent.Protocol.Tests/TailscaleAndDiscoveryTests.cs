using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Discovery;
using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Tunnel;

namespace IphoneFluent.Protocol.Tests;

public class TailscaleAndDiscoveryTests
{
    [Fact]
    public void AppleCrypto_UuidV3DnsUpper_MatchesRustHostIdentifierTestVector()
    {
        Assert.Equal("25C323A2-B6C8-3641-8C3D-C99D5184F57E", AppleCrypto.CreateUuidV3DnsUpper("ZenvyChan"));
    }
    [Fact]
    public void Vault_StoresAndReloadsOptionalTailscaleEndpointIndependentlyOfWifi()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "IphoneFluentVaultTs_" + Guid.NewGuid().ToString("N"));
        try
        {
            var vault = new DeviceSecretVault(tempDir);
            vault.SaveDevice(new StoredDeviceRecord
            {
                Udid = "00008130-TEST-TS",
                DeviceName = "Test iPhone",
                LastWifiIp = "192.168.1.42",
                LastWifiPort = 49200,
                Pin = "1234"
            });

            vault.UpdateTailscaleEndpoint("00008130-TEST-TS", "100.64.0.10", preferTailscale: true);
            var loaded = vault.LoadDevice("00008130-TEST-TS");

            Assert.NotNull(loaded);
            Assert.Equal("192.168.1.42", loaded!.LastWifiIp);
            Assert.Equal(49200, loaded.LastWifiPort);
            Assert.Equal("100.64.0.10", loaded.TailscaleIp);
            Assert.True(loaded.PreferTailscale);
            Assert.Equal("1234", loaded.Pin);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void MdnsParseDnsResponse_ForceEndpointIpOverridesLanARecord()
    {
        // Build minimal DNS response with SRV (port 51888 -> iphone.local.) and A (192.168.1.55 -> iphone.local.)
        using var ms = new MemoryStream();
        Span<byte> hdr = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(hdr.Slice(6, 2), 2); // ANCOUNT = 2
        ms.Write(hdr);

        static void WriteName(Stream s, params string[] labels)
        {
            foreach (var l in labels)
            {
                byte[] b = Encoding.UTF8.GetBytes(l);
                s.WriteByte((byte)b.Length);
                s.Write(b);
            }
            s.WriteByte(0);
        }

        // RR1: SRV
        WriteName(ms, "dev1", "_remotepairing", "_tcp", "local");
        byte[] srvMeta = new byte[10 + 6];
        BinaryPrimitives.WriteUInt16BigEndian(srvMeta.AsSpan(0, 2), 33); // SRV
        BinaryPrimitives.WriteUInt16BigEndian(srvMeta.AsSpan(2, 2), 1);
        // compute rdata length dynamically after writing target name
        using var targetMs = new MemoryStream();
        WriteName(targetMs, "iphone", "local");
        byte[] targetName = targetMs.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(srvMeta.AsSpan(8, 2), (ushort)(6 + targetName.Length));
        BinaryPrimitives.WriteUInt16BigEndian(srvMeta.AsSpan(14, 2), 51888); // port
        ms.Write(srvMeta);
        ms.Write(targetName);

        // RR2: A record with private LAN IP 192.168.1.55
        WriteName(ms, "iphone", "local");
        byte[] aMeta = new byte[10 + 4];
        BinaryPrimitives.WriteUInt16BigEndian(aMeta.AsSpan(0, 2), 1); // A
        BinaryPrimitives.WriteUInt16BigEndian(aMeta.AsSpan(2, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(aMeta.AsSpan(8, 2), 4);
        aMeta[10] = 192; aMeta[11] = 168; aMeta[12] = 1; aMeta[13] = 55;
        ms.Write(aMeta);

        byte[] pkt = ms.ToArray();
        var tailscaleIp = IPAddress.Parse("100.64.0.10");

        var lanParsed = MdnsDiscovery.ParseDnsResponse(pkt, IPAddress.Parse("192.168.1.55"));
        Assert.Single(lanParsed);
        Assert.Equal(IPAddress.Parse("192.168.1.55"), lanParsed[0].IpAddress);

        var tsParsed = MdnsDiscovery.ParseDnsResponse(pkt, tailscaleIp, forceEndpointIp: tailscaleIp);
        Assert.Single(tsParsed);
        Assert.Equal(tailscaleIp, tsParsed[0].IpAddress);
        Assert.Equal((ushort)51888, tsParsed[0].Port);
    }

    [Fact]
    public async Task TlsPskStream_NegotiatesAes128Gcm0x00A8AndTransfersData()
    {
        byte[] psk = RandomNumberGenerator.GetBytes(32);
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Task serverTask = Task.Run(async () =>
        {
            using var srvTcp = await listener.AcceptTcpClientAsync();
            using var ns = srvTcp.GetStream();

            // Read ClientHello record (skip 5B header + 4B hs header)
            byte[] chHdr = new byte[5];
            await ns.ReadExactlyAsync(chHdr);
            int chLen = BinaryPrimitives.ReadUInt16BigEndian(chHdr.AsSpan(3, 2));
            byte[] chHs = new byte[chLen];
            await ns.ReadExactlyAsync(chHs);

            byte[] clientRandom = chHs[6..38];
            Assert.Contains((byte)0xA8, chHs[39..]); // Client offered 0x00A8

            byte[] serverRandom = RandomNumberGenerator.GetBytes(32);
            byte[] shBody = [0x03, 0x03, .. serverRandom, 0x00, 0x00, 0xA8, 0x00];
            byte[] shHs = [0x02, 0x00, 0x00, (byte)shBody.Length, .. shBody];
            byte[] shdHs = [0x0E, 0x00, 0x00, 0x00];
            byte[] hsAll = [.. shHs, .. shdHs];
            byte[] hsRec = [0x16, 0x03, 0x03, 0x00, (byte)hsAll.Length, .. hsAll];
            await ns.WriteAsync(hsRec);

            // Derive master_secret + key_block via RFC 5246 SHA-256 PRF
            byte[] pms = new byte[4 + psk.Length * 2];
            BinaryPrimitives.WriteUInt16BigEndian(pms.AsSpan(0, 2), (ushort)psk.Length);
            BinaryPrimitives.WriteUInt16BigEndian(pms.AsSpan(2 + psk.Length, 2), (ushort)psk.Length);
            psk.CopyTo(pms.AsSpan(4 + psk.Length));

            static byte[] Prf256(byte[] secret, ReadOnlySpan<byte> label, byte[] seed, int len)
            {
                byte[] ls = [.. label, .. seed];
                byte[] a = HMACSHA256.HashData(secret, ls);
                var ms = new MemoryStream();
                while (ms.Length < len)
                {
                    byte[] combined = [.. a, .. ls];
                    ms.Write(HMACSHA256.HashData(secret, combined));
                    a = HMACSHA256.HashData(secret, a);
                }
                return ms.ToArray()[..len];
            }

            byte[] master = Prf256(pms, "master secret"u8, [.. clientRandom, .. serverRandom], 48);
            byte[] kb = Prf256(master, "key expansion"u8, [.. serverRandom, .. clientRandom], 40);
            byte[] cliKey = kb[0..16], srvKey = kb[16..32], cliIv4 = kb[32..36], srvIv4 = kb[36..40];

            // Read ClientKeyExchange
            byte[] ckeRecHdr = new byte[5];
            await ns.ReadExactlyAsync(ckeRecHdr);
            byte[] ckeHs = new byte[BinaryPrimitives.ReadUInt16BigEndian(ckeRecHdr.AsSpan(3, 2))];
            await ns.ReadExactlyAsync(ckeHs);

            // Read ChangeCipherSpec
            byte[] ccsRec = new byte[6];
            await ns.ReadExactlyAsync(ccsRec);

            // Read Client Finished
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
                byte[] gcmNonce = [.. cliIv4, .. finBody[0..8]];
                gcm.Decrypt(gcmNonce, finBody.AsSpan(8, finPlain.Length), finBody.AsSpan(finBody.Length - 16, 16), finPlain, aad);
            }

            // Send Server ChangeCipherSpec + Server Finished (seq=0)
            byte[] fullTranscript = [.. transcript, .. finPlain];
            byte[] srvVd = Prf256(master, "server finished"u8, SHA256.HashData(fullTranscript), 12);
            byte[] srvFinHs = [0x14, 0x00, 0x00, 0x0C, .. srvVd];
            byte[] srvFinEnc = new byte[8 + srvFinHs.Length + 16];
            using (var gcm = new AesGcm(srvKey, 16))
            {
                byte[] aad = new byte[13];
                aad[8] = 0x16; aad[9] = 0x03; aad[10] = 0x03;
                BinaryPrimitives.WriteUInt16BigEndian(aad.AsSpan(11, 2), (ushort)srvFinHs.Length);
                byte[] srvNonce0 = [.. srvIv4, .. new byte[8]];
                gcm.Encrypt(srvNonce0, srvFinHs, srvFinEnc.AsSpan(8, srvFinHs.Length), srvFinEnc.AsSpan(8 + srvFinHs.Length, 16), aad);
            }

            await ns.WriteAsync(new byte[] { 0x14, 0x03, 0x03, 0x00, 0x01, 0x01 });
            byte[] srvFinRec = [0x16, 0x03, 0x03, 0x00, (byte)srvFinEnc.Length, .. srvFinEnc];
            await ns.WriteAsync(srvFinRec);

            // Echo 1 ApplicationData record back using seq=1
            byte[] appHdr = new byte[5];
            await ns.ReadExactlyAsync(appHdr);
            byte[] appBody = new byte[BinaryPrimitives.ReadUInt16BigEndian(appHdr.AsSpan(3, 2))];
            await ns.ReadExactlyAsync(appBody);
            byte[] appPlain = new byte[appBody.Length - 24];
            using (var gcm = new AesGcm(cliKey, 16))
            {
                byte[] aad = new byte[13];
                BinaryPrimitives.WriteUInt64BigEndian(aad.AsSpan(0, 8), 1);
                aad[8] = 0x17; aad[9] = 0x03; aad[10] = 0x03;
                BinaryPrimitives.WriteUInt16BigEndian(aad.AsSpan(11, 2), (ushort)appPlain.Length);
                byte[] appNonce = [.. cliIv4, .. appBody[0..8]];
                gcm.Decrypt(appNonce, appBody.AsSpan(8, appPlain.Length), appBody.AsSpan(appBody.Length - 16, 16), appPlain, aad);
            }

            byte[] srvSeq1 = new byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(srvSeq1, 1);
            byte[] replyEnc = new byte[8 + appPlain.Length + 16];
            srvSeq1.CopyTo(replyEnc.AsSpan(0, 8));
            using (var gcm = new AesGcm(srvKey, 16))
            {
                byte[] aad = new byte[13];
                BinaryPrimitives.WriteUInt64BigEndian(aad.AsSpan(0, 8), 1);
                aad[8] = 0x17; aad[9] = 0x03; aad[10] = 0x03;
                BinaryPrimitives.WriteUInt16BigEndian(aad.AsSpan(11, 2), (ushort)appPlain.Length);
                byte[] replyNonce = [.. srvIv4, .. srvSeq1];
                gcm.Encrypt(replyNonce, appPlain, replyEnc.AsSpan(8, appPlain.Length), replyEnc.AsSpan(8 + appPlain.Length, 16), aad);
            }
            byte[] replyRec = [0x17, 0x03, 0x03, 0x00, (byte)replyEnc.Length, .. replyEnc];
            await ns.WriteAsync(replyRec);
        });

        using var cliTcp = new System.Net.Sockets.TcpClient();
        await cliTcp.ConnectAsync(IPAddress.Loopback, port);
        await using var tls = await TlsPskStream.AuthenticateAsClientAsync(cliTcp.GetStream(), psk);

        byte[] msg = "CDTunnel-GCM-Hello"u8.ToArray();
        await tls.WriteAsync(msg);
        byte[] recv = new byte[msg.Length];
        await tls.ReadExactlyAsync(recv);
        Assert.Equal(msg, recv);

        await serverTask;
        listener.Stop();
    }

    [Fact]
    public async Task ScanOpenRemotePairingPortAsync_FindsOpenListenerFast()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        try
        {
            ushort? found = await ConnectionOrchestrator.ScanOpenRemotePairingPortAsync(
                IPAddress.Loopback,
                preferredPort: port,
                CancellationToken.None);
            Assert.Equal((ushort)port, found);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task ConnectWifiAsync_WhenLanIsUnreachable_FallsBackToTailscaleAndHonorsPhases()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "IphoneFluentTsFallback_" + Guid.NewGuid().ToString("N"));
        // Use 127.0.0.2 for mock Tailscale and 127.0.0.1 for unreachable LAN.
        var tsListener = new System.Net.Sockets.TcpListener(IPAddress.Parse("127.0.0.2"), 0);
        tsListener.Start();
        int tsPort = ((IPEndPoint)tsListener.LocalEndpoint).Port;

        // Bind-and-close same port? Instead, pick one unused port on 127.0.0.1, or use a known free 49152..49172 port on 127.0.0.2.
        // Better yet: bind tsListener on 127.0.0.2:tsPort AND ensure 127.0.0.1:tsPort is NOT listening (Wait - use ScanOpenRemotePairingPortAsync on 127.0.0.2!).
        tsListener.Stop();

        System.Net.Sockets.TcpListener? openTsListener = null;
        ushort chosenPort = 0;
        for (ushort candidate = 49155; candidate <= 49172; candidate++)
        {
            try
            {
                var probe = new System.Net.Sockets.TcpListener(IPAddress.Parse("127.0.0.2"), candidate);
                probe.Start();
                openTsListener = probe;
                chosenPort = candidate;
                break;
            }
            catch
            {
            }
        }

        try
        {
            var vault = new DeviceSecretVault(tempDir);
            var orch = new ConnectionOrchestrator(vault);
            var phases = new List<(ConnectionPhase Phase, string Msg)>();
            orch.PhaseChanged += (p, m) => phases.Add((p, m));

            var rec = new StoredDeviceRecord
            {
                Udid = "00000000-FALLBACK-TEST",
                DeviceName = "TestPhone",
                LastWifiIp = "127.0.0.3",
                LastWifiPort = 59997,
                RemotePairingIdentity = new RemotePairingIdentity(
                    "HOST-UUID",
                    new byte[32],
                    new byte[32],
                    new byte[16],
                    null)
            };

            if (openTsListener is not null)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        using var cli = await openTsListener.AcceptTcpClientAsync();
                    }
                    catch
                    {
                    }
                });
            }

            await Assert.ThrowsAnyAsync<Exception>(() =>
                orch.ConnectWifiAsync(
                    rec,
                    new ConnectWirelessOptions(
                        TailscaleEnabled: true,
                        PreferTailscale: false,
                        TailscaleOnly: false,
                        OverrideTailscaleIp: "127.0.0.2"),
                    onProgress: null,
                    CancellationToken.None));

            int searchIdx = phases.FindIndex(x => x.Phase == ConnectionPhase.SearchingWifi);
            Assert.True(searchIdx >= 0, "Expected SearchingWifi phase before discovery completes.");

            if (chosenPort > 0)
            {
                int connectIdx = phases.FindIndex(x => x.Phase == ConnectionPhase.ConnectingWifi);
                Assert.True(connectIdx > searchIdx, "Expected ConnectingWifi phase ONLY after Tailscale fallback found open port.");
                Assert.Contains("Pairing via Tailscale", phases[connectIdx].Msg, StringComparison.Ordinal);
            }
        }
        finally
        {
            openTsListener?.Stop();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void MdnsDiscovery_ExcludesTailscaleAndVirtualSubnetsFromLan()
    {
        Assert.True(IphoneFluent.AppleProtocol.Discovery.MdnsDiscovery.IsVirtualOrTailscaleIpv4(IPAddress.Parse("100.64.0.10")));
        Assert.True(IphoneFluent.AppleProtocol.Discovery.MdnsDiscovery.IsVirtualOrTailscaleIpv4(IPAddress.Parse("100.127.255.1")));
        Assert.True(IphoneFluent.AppleProtocol.Discovery.MdnsDiscovery.IsVirtualOrTailscaleIpv4(IPAddress.Parse("169.254.24.228")));
        Assert.False(IphoneFluent.AppleProtocol.Discovery.MdnsDiscovery.IsVirtualOrTailscaleIpv4(IPAddress.Parse("192.168.1.55")));

        Assert.True(IphoneFluent.AppleProtocol.Discovery.MdnsDiscovery.IsVirtualOrTunnelAdapter("Tailscale", "Tailscale Tunnel"));
        Assert.True(IphoneFluent.AppleProtocol.Discovery.MdnsDiscovery.IsVirtualOrTunnelAdapter("vEthernet (WSL (Hyper-V firewall))", "Hyper-V Virtual Ethernet Adapter"));
        Assert.False(IphoneFluent.AppleProtocol.Discovery.MdnsDiscovery.IsVirtualOrTunnelAdapter("Wi-Fi", "Intel(R) Wi-Fi 6E AX211 160MHz"));

        Assert.False(ConnectionOrchestrator.IsOnActiveLocalSubnet(IPAddress.Parse("100.64.0.10")));
    }
}

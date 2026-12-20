using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.AppleProtocol.Services.DisplayStream;
using IphoneFluent.Media;

namespace IphoneFluent.Protocol.Tests;

public class DisplayHidAndMediaTests
{
    [Fact]
    public void MediaNegotiation_BuildScreenVideoOffer_BuildsCompressedProtobufAndParsesReply()
    {
        string callId = Guid.NewGuid().ToString("D");
        byte[] offerBytes = MediaNegotiation.BuildScreenVideoOffer(callId, 0x11223344);

        PlistValue parsed = PlistCodec.Parse(offerBytes);
        Assert.Equal(MediaNegotiation.NegotiatorModeCoreDeviceScreen, parsed.Get("avcMediaStreamNegotiatorMode")!.AsInt64());
        Assert.Equal(callId, parsed.Get("avcMediaStreamOptionCallID")!.AsString());

        byte[] endpointBlob = parsed.Get("avcMediaStreamOptionRemoteEndpointInfo")!.AsData()!;
        Assert.Contains("Mac15,9", Encoding.ASCII.GetString(endpointBlob));

        byte[] compressed = parsed.Get("avcMediaStreamNegotiatorMediaBlob")!.AsData()!;
        using var ms = new MemoryStream(compressed);
        using var z = new ZLibStream(ms, CompressionMode.Decompress);
        using var rawMs = new MemoryStream();
        z.CopyTo(rawMs);
        string rawAscii = Encoding.ASCII.GetString(rawMs.ToArray());
        Assert.Contains("Viceroy 1.7.0", rawAscii);
        Assert.Contains("FLS;MS:-1;LF:-1;LTR", rawAscii);

        var reply = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["connection"] = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
            {
                ["streamConfig"] = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
                {
                    ["SourcePort"] = PlistValue.Integer(51920),
                    ["RemoteSSRC"] = PlistValue.Integer(0x11223344),
                    ["LocalSSRC"] = PlistValue.Integer(0x55667788)
                })
            })
        });

        var (port, ours, theirs) = MediaNegotiation.ParseStartMediaStreamReply(reply, fallbackOurSsrc: 1);
        Assert.Equal((ushort)51920, port);
        Assert.Equal(0x11223344u, ours);
        Assert.Equal(0x55667788u, theirs);
    }

    [Fact]
    public void RtpAndRtcpCodec_ParseAndBuildPacketsCorrectly()
    {
        byte[] rtpBytes = new byte[12 + 4 + 3 + 2]; // 1 CSRC + 3B payload + 2B padding
        rtpBytes[0] = 0xA1; // V=2, P=1, X=0, CC=1
        rtpBytes[1] = 0xE4; // M=1, PT=100
        BinaryPrimitives.WriteUInt16BigEndian(rtpBytes.AsSpan(2, 2), 4242);
        BinaryPrimitives.WriteUInt32BigEndian(rtpBytes.AsSpan(4, 4), 90000);
        BinaryPrimitives.WriteUInt32BigEndian(rtpBytes.AsSpan(8, 4), 0xAABBCCDD);
        rtpBytes[16] = 0x40;
        rtpBytes[17] = 0x01;
        rtpBytes[18] = 0xFF;
        rtpBytes[^1] = 2; // 2 bytes padding

        Assert.True(RtpPacket.TryParse(rtpBytes, out RtpPacket pkt));
        Assert.True(pkt.Marker);
        Assert.Equal((byte)100, pkt.PayloadType);
        Assert.Equal((ushort)4242, pkt.SequenceNumber);
        Assert.Equal(90000u, pkt.Timestamp);
        Assert.Equal(0xAABBCCDDu, pkt.Ssrc);
        Assert.Equal(new byte[] { 0x40, 0x01, 0xFF }, pkt.Payload.ToArray());

        byte[] rctl = RtcpCodec.BuildRctl(0x12345678, clockMs: 250, frames: 12, highestSeqRelative: 33);
        Assert.Equal(32, rctl.Length);
        Assert.True(RtcpCodec.IsRtcp(rctl));
        Assert.Equal("RCTL"u8.ToArray(), rctl.AsSpan(8, 4).ToArray());
        Assert.Equal((ushort)12, BinaryPrimitives.ReadUInt16BigEndian(rctl.AsSpan(16, 2)));
        Assert.Equal((ushort)250, BinaryPrimitives.ReadUInt16BigEndian(rctl.AsSpan(24, 2)));
        Assert.Equal((ushort)33, BinaryPrimitives.ReadUInt16BigEndian(rctl.AsSpan(28, 2)));

        byte[] ack = RtcpCodec.BuildFrameAck(0x12345678, 90000);
        Assert.Equal(16, ack.Length);
        Assert.Equal(90000u, BinaryPrimitives.ReadUInt32BigEndian(ack.AsSpan(12, 4)));

        byte[] kf = RtcpCodec.BuildKeyframeRequest(1, 2, 100, 7, "iphone-fluent");
        Assert.True(kf.Length > 32 + 12 + 20);

        byte[] sr = new byte[28];
        sr[0] = 0x80;
        sr[1] = RtcpCodec.PtSenderReport;
        BinaryPrimitives.WriteUInt16BigEndian(sr.AsSpan(2, 2), 6);
        BinaryPrimitives.WriteUInt32BigEndian(sr.AsSpan(4, 4), 0xCAFEBABE);
        BinaryPrimitives.WriteUInt32BigEndian(sr.AsSpan(8, 4), 0x11223344);
        BinaryPrimitives.WriteUInt32BigEndian(sr.AsSpan(12, 4), 0x55667788);
        var parsedSr = RtcpCodec.ParseFirstSenderReport(sr);
        Assert.NotNull(parsedSr);
        Assert.Equal(0xCAFEBABEu, parsedSr!.Value.Ssrc);
        Assert.Equal(0x33445566u, parsedSr.Value.NtpMiddle);
    }

    [Fact]
    public void HevcRtpDepacketizer_ReordersAcrossWraparoundReassemblesFuAndInjectsParams()
    {
        var depkt = new HevcRtpDepacketizer();

        // Feed a VPS (NAL 32), SPS (NAL 33), PPS (NAL 34) before wraparound, out of order
        byte[] vpsNal = [(32 << 1), 0x01, 0xAA, 0xBB];
        byte[] spsNal = [(33 << 1), 0x01, 0xCC, 0xDD];
        byte[] ppsNal = [(34 << 1), 0x01, 0xEE, 0xFF];

        // Sequence wraparound: 65535 (P-slice triggers flush state), 0 (FU start of IDR), 1 (FU end of IDR)
        var rVps = new RtpPacket(false, 100, 65532, 1000, 1, vpsNal);
        var rSps = new RtpPacket(false, 100, 65533, 1000, 1, spsNal);
        var rPps = new RtpPacket(true, 100, 65534, 1000, 1, ppsNal);
        var rTrailing = new RtpPacket(true, 100, 65535, 2000, 1, new byte[] { 1 << 1, 0x01, 0x11 }); // TRAIL_R clears _paramsEmittedSinceIrap

        // Fragmented IDR_W_RADL (NAL type 19) split across seq 0 & seq 1 (arriving 1 before 0!)
        byte[] fuEnd = [((49 << 1) & 0x7E), 0x01, (byte)(0x40 | 19), 0x33, 0x44];
        byte[] fuStart = [((49 << 1) & 0x7E), 0x01, (byte)(0x80 | 19), 0x11, 0x22];
        var rIdrEnd = new RtpPacket(true, 100, 1, 3000, 1, fuEnd);
        var rIdrStart = new RtpPacket(false, 100, 0, 3000, 1, fuStart);

        var aus0 = depkt.PushPacket(rVps);
        Assert.Empty(aus0);
        // Push 65534 before 65533 to verify reordering
        Assert.Empty(depkt.PushPacket(rPps));
        var aus1 = depkt.PushPacket(rSps);
        Assert.Single(aus1); // marker on 65534 flushes AU ts=1000

        var aus2 = depkt.PushPacket(rTrailing);
        Assert.Single(aus2);
        Assert.False(aus2[0].IsKeyframe);

        // Now out-of-order FU across wraparound (seq 1 arrives before seq 0)
        Assert.Empty(depkt.PushPacket(rIdrEnd));
        var aus3 = depkt.PushPacket(rIdrStart);
        Assert.Single(aus3);
        Assert.True(aus3[0].IsKeyframe);
        // Verify VPS + SPS + PPS were prepended in order before the reassembled IDR payload.
        byte[] idrBytes = aus3[0].AnnexBData;
        byte[] expectedPrefix =
        [
            0, 0, 0, 1, .. vpsNal,
            0, 0, 0, 1, .. spsNal,
            0, 0, 0, 1, .. ppsNal,
            0, 0, 0, 1, (byte)(19 << 1), 0x01, 0x11, 0x22, 0x33, 0x44
        ];
        Assert.Equal(expectedPrefix, idrBytes);
    }

    [Fact]
    public void HevcRtpDepacketizer_DropsIncompleteAuOnLossAndResumesAtNextFrame()
    {
        var depkt = new HevcRtpDepacketizer();
        // Frame ts=1000 has seq 10 (start) and seq 12 (end); seq 11 is lost.
        var p10 = new RtpPacket(false, 100, 10, 1000, 1, new byte[] { (byte)(19 << 1), 0x01, 0xAA });
        var p12 = new RtpPacket(true, 100, 12, 1000, 1, new byte[] { (byte)(1 << 1), 0x01, 0xBB });
        // Next frame ts=2000 starts at seq 13.
        var p13 = new RtpPacket(true, 100, 13, 2000, 1, new byte[] { (byte)(1 << 1), 0x01, 0xCC });

        Assert.Empty(depkt.PushPacket(p10));
        Assert.False(depkt.TakeLossDetected());
        Assert.Empty(depkt.PushPacket(p12));
        // Packet 13 starts a new frame while seq 11 is still missing: loss is reported and
        // the incomplete frame is dropped, so the new frame is emitted immediately.
        var aus = depkt.PushPacket(p13);
        Assert.True(depkt.TakeLossDetected());
        Assert.Single(aus);
        Assert.Equal(2000u, aus[0].RtpTimestamp);
        Assert.False(aus[0].IsKeyframe);
        // A late packet from the dropped frame is ignored.
        var late = new RtpPacket(false, 100, 11, 1000, 1, new byte[] { (byte)(1 << 1), 0x01, 0xDD });
        Assert.Empty(depkt.PushPacket(late));
    }

    [Fact]
    public void HidController_Builds58ByteTouchReportMapsRotationsAndKeys()
    {
        byte[] report = HidController.BuildTouchscreenReport(
            HidController.StateContact,
            x: 0x1234,
            y: 0xABCD,
            timestamp48: 0x001122334455);

        Assert.Equal(58, report.Length);
        Assert.Equal(HidController.TouchscreenReportId, report[0]);
        Assert.Equal(HidController.StateContact, report[3]);
        Assert.Equal(0x1234, BinaryPrimitives.ReadUInt16LittleEndian(report.AsSpan(4, 2)));
        Assert.Equal(0xABCD, BinaryPrimitives.ReadUInt16LittleEndian(report.AsSpan(6, 2)));
        Assert.Equal(0x02, report[40]);
        Assert.Equal(new byte[] { 0x55, 0x44, 0x33, 0x22, 0x11, 0x00 }, report.AsSpan(44, 6).ToArray());

        var p0 = HidController.MapNormalizedToIos(0.25, 0.75, 0);
        var p90 = HidController.MapNormalizedToIos(0.25, 0.75, 90);
        var p180 = HidController.MapNormalizedToIos(0.25, 0.75, 180);
        var p270 = HidController.MapNormalizedToIos(0.25, 0.75, 270);
        Assert.Equal((ushort)Math.Round(0.25 * 65535), p0.X);
        Assert.Equal((ushort)Math.Round(0.75 * 65535), p0.Y);
        Assert.Equal(p0.Y, p90.X);
        Assert.Equal((ushort)Math.Round(0.75 * 65535), p180.X);
        Assert.Equal(p0.X, p270.Y);

        Assert.True(HidController.TryMapCharToHidUsage('a', out byte uLowerA, out bool sLowerA));
        Assert.Equal(0x04, uLowerA);
        Assert.False(sLowerA);

        Assert.True(HidController.TryMapCharToHidUsage('Z', out byte uUpperZ, out bool sUpperZ));
        Assert.Equal(0x04 + 25, uUpperZ);
        Assert.True(sUpperZ);

        Assert.True(HidController.TryMapCharToHidUsage('!', out byte uBang, out bool sBang));
        Assert.Equal(0x1E, uBang);
        Assert.True(sBang);

        Assert.True(HidController.TryMapVirtualKeyToHidUsage(0x0D, out byte uEnter));
        Assert.Equal(HidController.KeyEnter, uEnter);
        Assert.True(HidController.TryMapVirtualKeyToHidUsage(0x25, out byte uLeft));
        Assert.Equal(0x50, uLeft);
    }

    [Fact]
    public void MediaPresenter_CodecProbeAndD3D11DeviceLifecycleWork()
    {
        var (hevc, h264) = CodecProbe.ProbeVideoDecoders();
        Assert.True(h264 || hevc);

        using var presenter = new D3D11VideoPresenter();
        presenter.InitializeDeviceOnly();
        var stats = presenter.GetStats();
        Assert.Equal("Idle", stats.DecoderMode);
        Assert.Equal((0u, 0u), presenter.CurrentVideoSize);
        presenter.ResetStream();
    }
}

using System.Buffers.Binary;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.AppleProtocol.Services.DisplayStream;
using IphoneFluent.Clipboard;
using IphoneFluent.Media;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace IphoneFluent.Protocol.Tests;

public class AudioAndScreenDimTests
{
    [Fact]
    public void RtcpCodec_BuildReceiverReportAndSdes_OmitsRembAndEncodesLiveness()
    {
        byte[] pkt = RtcpCodec.BuildReceiverReportAndSdes(
            ourSsrc: 0xEB7B6219U,
            mediaSsrc: 0x53FB55EFU,
            highestSeq: 53245,
            lsr: 0x11223344U,
            dlsr: 0x00001000U,
            cname: "IphoneFluent");

        Assert.True(pkt.Length > 32);
        Assert.Equal(RtcpCodec.PtReceiverReport, pkt[1]);
        Assert.Equal(0xEB7B6219U, BinaryPrimitives.ReadUInt32BigEndian(pkt.AsSpan(4, 4)));
        Assert.Equal(0x53FB55EFU, BinaryPrimitives.ReadUInt32BigEndian(pkt.AsSpan(8, 4)));
        Assert.Equal(53245U, BinaryPrimitives.ReadUInt32BigEndian(pkt.AsSpan(16, 4)));
        Assert.Equal(RtcpCodec.PtSdes, pkt[33]);
    }

    [Fact]
    public void MediaNegotiation_BuildScreenAudioOffer_UsesMode6()
    {
        string callId = Guid.NewGuid().ToString("D").ToUpperInvariant();
        byte[] offer = MediaNegotiation.BuildScreenAudioOffer(callId, 0x12345678U);
        PlistValue parsed = PlistCodec.Parse(offer);

        Assert.Equal(MediaNegotiation.NegotiatorModeCoreDeviceAudio, parsed.Get("avcMediaStreamNegotiatorMode")!.AsInt64());
        Assert.Equal(callId, parsed.Get("avcMediaStreamOptionCallID")!.AsString());
    }

    [Fact]
    public void DisplayMediaStreamSession_ExtendSequence_Handles16BitWraparound()
    {
        uint ext = DisplayMediaStreamSession.ExtendSequence(0, 65534);
        Assert.Equal(65534U, ext);

        ext = DisplayMediaStreamSession.ExtendSequence(ext, 65535);
        Assert.Equal(65535U, ext);

        ext = DisplayMediaStreamSession.ExtendSequence(ext, 1);
        Assert.Equal(65537U, ext);
    }

    [Fact]
    public async Task HidController_DimUndimAndSpeakerMuteRestore_AreIdempotentAndEmitXpcEvents()
    {
        using var indigoOut = new MemoryStream();
        using var uniOut = new MemoryStream();
        await using var hid = HidController.CreateForTesting(indigoOut, uniOut);

        Assert.False(hid.IsScreenDimmed);

        // Undim before dimming is an idempotent no-op
        Assert.False(await hid.UndimScreenAsync(steps: 4, holdMs: 0, pauseMs: 0));
        Assert.Equal(0, indigoOut.Length);

        // Dim sends BrightnessDown steps and flips IsScreenDimmed
        Assert.True(await hid.DimScreenAsync(steps: 4, holdMs: 0, pauseMs: 0));
        Assert.True(hid.IsScreenDimmed);
        long bytesAfterFirstDim = indigoOut.Length;
        Assert.True(bytesAfterFirstDim > 0);

        // Second dim without force is a no-op
        Assert.False(await hid.DimScreenAsync(steps: 4, holdMs: 0, pauseMs: 0));
        Assert.Equal(bytesAfterFirstDim, indigoOut.Length);

        // Undim restores once and clears IsScreenDimmed
        Assert.True(await hid.UndimScreenAsync(steps: 2, holdMs: 0, pauseMs: 0));
        Assert.False(hid.IsScreenDimmed);
        long bytesAfterUndim = indigoOut.Length;
        Assert.True(bytesAfterUndim > bytesAfterFirstDim);

        // Duplicate undim is no-op
        Assert.False(await hid.UndimScreenAsync(steps: 2, holdMs: 0, pauseMs: 0));
        Assert.Equal(bytesAfterUndim, indigoOut.Length);
    }

    [Fact]
    public async Task HidController_LockScreenAsync_RestoresBrightnessFirstAndDebouncesDuplicates()
    {
        using var indigoOut = new MemoryStream();
        using var uniOut = new MemoryStream();
        await using var hid = HidController.CreateForTesting(indigoOut, uniOut);

        Assert.True(await hid.DimScreenAsync(steps: 4, holdMs: 0, pauseMs: 0));
        Assert.True(hid.IsScreenDimmed);
        Assert.False(hid.IsLockedByController);

        long beforeLock = indigoOut.Length;
        bool lockedFirst = await hid.LockScreenAsync(
            holdMs: 70,
            postUndimSettleMs: 0,
            postLockSettleMs: 0,
            respectDebounce: true);
        Assert.True(lockedFirst);
        Assert.False(hid.IsScreenDimmed);
        Assert.True(hid.IsLockedByController);
        long afterFirstLock = indigoOut.Length;
        Assert.True(afterFirstLock > beforeLock);

        // Immediate duplicate lock is suppressed (both already-locked guard and 600 ms debounce)
        bool lockedDuplicate = await hid.LockScreenAsync(
            holdMs: 70,
            postUndimSettleMs: 0,
            postLockSettleMs: 0,
            respectDebounce: true,
            force: true);
        Assert.False(lockedDuplicate);
        Assert.Equal(afterFirstLock, indigoOut.Length);

        // User touch clears locked flag
        await hid.SendTouchAsync(true, 1000, 1000);
        Assert.False(hid.IsLockedByController);

        // Bypassing debounce works after interaction
        Assert.True(await hid.LockScreenAsync(
            holdMs: 70,
            postUndimSettleMs: 0,
            postLockSettleMs: 0,
            respectDebounce: false));
        Assert.True(hid.IsLockedByController);
    }

    [Fact]
    public void ZlaacEldDecoder_DecodesLiveCoreDeviceEldComfortFrame_Into480StereoFrames()
    {
        using var decoder = ZlaacEldDecoder.OpenCoreDeviceEld();
        Assert.True(decoder.CodecVersion != 0);
        Assert.Equal(48_000, decoder.SampleRate);
        Assert.Equal(2, decoder.Channels);

        // Observed live RTP payload from CoreDevice displayservice audio stream (48 kHz AAC-ELD silence AU)
        byte[] liveEldComfortAu = [0x00, 0x68, 0x34, 0x00];
        short[] pcmOut = new short[4096 * 2];
        int samplesWritten = decoder.Decode(liveEldComfortAu, pcmOut);

        Assert.Equal(960, samplesWritten); // 480 stereo frames * 2 channels
    }

    [Fact]
    public void RtpAudioReorderBuffer_ReordersOutOfOrderAndWraparoundPackets()
    {
        var reorder = new RtpAudioReorderBuffer(maxDepth: 3, gapTimeoutMs: 5000);
        var ready = new List<byte[]>();

        reorder.Push(65534, [1], ready);
        Assert.Single(ready);
        Assert.Equal(1, ready[0][0]);

        // Out-of-order: 0 and 65535 reversed across 16-bit wrap
        reorder.Push(0, [3], ready);
        Assert.Empty(ready);

        reorder.Push(65535, [2], ready);
        Assert.Equal(2, ready.Count);
        Assert.Equal(2, ready[0][0]);
        Assert.Equal(3, ready[1][0]);

        // Force flush on depth=3 when packet 1 is dropped and 2,3,4 arrive
        reorder.Push(2, [5], ready);
        Assert.Empty(ready);
        reorder.Push(3, [6], ready);
        Assert.Empty(ready);
        reorder.Push(4, [7], ready);
        Assert.Equal(3, ready.Count);
        Assert.Equal([5, 6, 7], ready.Select(r => r[0]).ToArray());
        Assert.Equal(1, reorder.DroppedPackets);
    }

    [Fact]
    public void RtpAudioReorderBuffer_ResetsOnBackwardStreamJump()
    {
        var reorder = new RtpAudioReorderBuffer(maxDepth: 3, gapTimeoutMs: 5000);
        var ready = new List<byte[]>();

        reorder.Push(1000, [1], ready);
        Assert.Single(ready);

        // New stream starts with a lower sequence number; old buffer must not drop it forever.
        reorder.Push(20, [9], ready);
        Assert.Single(ready);
        Assert.Equal(9, ready[0][0]);

        reorder.Push(21, [10], ready);
        Assert.Single(ready);
        Assert.Equal(10, ready[0][0]);
    }

    [Fact]
    public void AudioOutputPresenter_ApplyLinearGain_ScalesAndMutesCleanly()
    {
        short[] half = [20000, -20000, 1000, -1000];
        AudioOutputPresenter.ApplyLinearGain(half, 50);
        Assert.InRange(half[0], (short)9990, (short)10010);
        Assert.InRange(half[1], (short)-10010, (short)-9990);

        short[] muted = [20000, -20000];
        AudioOutputPresenter.ApplyLinearGain(muted, 0);
        Assert.Equal([0, 0], muted);
    }

    [Fact]
    public async Task HidController_GoHomeAsync_UsesConsumerHomeWithZeroTouchscreenSwipe()
    {
        using var indigoOut = new MemoryStream();
        using var uniOut = new MemoryStream();
        await using var hid = HidController.CreateForTesting(indigoOut, uniOut);

        await hid.GoHomeAsync();

        Assert.True(indigoOut.Length > 0);
        Assert.Equal(0, uniOut.Length);
    }

    [Fact]
    public void HidController_Keyboard39B_Consumer3B_AndExtendedVirtualKeys_MatchSchema()
    {
        byte[] kbd = HidController.BuildKeyboardReport39B([HidController.KeyLeftShift, 0x04], timestamp48: 0x010203040506UL);
        Assert.Equal(39, kbd.Length);
        Assert.Equal(0x01, kbd[0]);
        Assert.True((kbd[1 + (0x04 / 8)] & (1 << (0x04 % 8))) != 0);
        Assert.True((kbd[1 + (0xE1 / 8)] & (1 << (0xE1 % 8))) != 0);

        byte[] empty = HidController.BuildKeyboardReport39B([], timestamp48: 0);
        Assert.Equal(39, empty.Length);
        Assert.All(empty.Skip(1).Take(30), b => Assert.Equal(0, b));

        byte[] consHome = HidController.BuildConsumerReport3B(0x0040);
        Assert.Equal([0x02, 0x40, 0x00], consHome);
        byte[] consLock = HidController.BuildConsumerReport3B(0x0030);
        Assert.Equal([0x02, 0x30, 0x00], consLock);

        Assert.True(HidController.TryMapVirtualKeyToHidUsage(0x10, out byte vkShift) && vkShift == HidController.KeyLeftShift);
        Assert.True(HidController.TryMapVirtualKeyToHidUsage(0x70, out byte vkF1) && vkF1 == 0x3A);
        Assert.True(HidController.TryMapVirtualKeyToHidUsage(0x21, out byte vkPgUp) && vkPgUp == 0x4B);
    }

    [Fact]
    public async Task HidController_TryAutoUnlockWithPinAsync_EnforcesSingleShotAndPrewarmsCleanly()
    {
        using var indigoOut = new MemoryStream();
        using var uniOut = new MemoryStream();
        await using var hid = HidController.CreateForTesting(indigoOut, uniOut);

        bool firstAttempt = await hid.TryAutoUnlockWithPinAsync("258064", noPin: false);
        Assert.True(firstAttempt);
        long bytesAfterFirst = indigoOut.Length;
        Assert.True(bytesAfterFirst > 0);
        Assert.True(uniOut.Length > 0); // Swipe up + prewarm attempt landed

        // Second attempt in same session must be blocked to avoid iOS lockout timers.
        bool secondAttempt = await hid.TryAutoUnlockWithPinAsync("258064", noPin: false);
        Assert.False(secondAttempt);
        Assert.Equal(bytesAfterFirst, indigoOut.Length);

        // Explicit Unlock button press (allowRepeatAfterManualLock: true) executes PIN unlock again cleanly.
        bool manualUnlock = await hid.TryAutoUnlockWithPinAsync("258064", noPin: false, allowRepeatAfterManualLock: true);
        Assert.True(manualUnlock);
        Assert.True(indigoOut.Length > bytesAfterFirst);

        await hid.LockScreenAsync(force: true, respectDebounce: false);
        Assert.True(hid.IsLockedByController);
        hid.ClearLockState();
        Assert.False(hid.IsLockedByController);
    }

    [Fact]
    public async Task D3D11VideoPresenter_ReadBgraTextureWithCopyResource_CapturesColorAndOpaquePng()
    {
        D3D11.D3D11CreateDevice(
            null,
            DriverType.Warp,
            DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_0],
            out ID3D11Device? device,
            out _,
            out ID3D11DeviceContext? context).CheckError();

        using (device!)
        using (context!)
        {
            const uint w = 16;
            const uint h = 16;
            // BGRA = (0x11, 0x88, 0xEE, 0x00) with zero alpha -> must decode to RGBA (0xEE, 0x88, 0x11, 0xFF).
            byte[] srcBgra = new byte[w * h * 4];
            for (int i = 0; i < srcBgra.Length; i += 4)
            {
                srcBgra[i] = 0x11;
                srcBgra[i + 1] = 0x88;
                srcBgra[i + 2] = 0xEE;
                srcBgra[i + 3] = 0x00;
            }

            byte[]? rgba;
            uint outW, outH;
            unsafe
            {
                fixed (byte* pData = srcBgra)
                {
                    var desc = new Texture2DDescription(
                        Format.B8G8R8A8_UNorm,
                        w,
                        h,
                        mipLevels: 1,
                        arraySize: 1,
                        bindFlags: BindFlags.ShaderResource,
                        usage: ResourceUsage.Default);
                    var sub = new SubresourceData((nint)pData, w * 4);
                    using ID3D11Texture2D tex = device.CreateTexture2D(desc, [sub]);

                    rgba = D3D11VideoPresenter.ReadBgraTextureWithCopyResource(
                        device, context, tex, out outW, out outH);
                }
            }

            Assert.NotNull(rgba);
            Assert.Equal(w, outW);
            Assert.Equal(h, outH);
            Assert.Equal(0xEE, rgba![0]);
            Assert.Equal(0x88, rgba[1]);
            Assert.Equal(0x11, rgba[2]);
            Assert.Equal(0xFF, rgba[3]);

            byte[] png = await ImageTranscoder.EncodeRgbaToPngAsync(rgba, (int)outW, (int)outH);
            Assert.True(png.Length > 40);
            Assert.Equal(0x89, png[0]);
            Assert.Equal((byte)'P', png[1]);
            Assert.Equal((byte)'N', png[2]);
            Assert.Equal((byte)'G', png[3]);
        }
    }

    [Fact]
    public async Task HidController_KeyboardDown_ClearsLockedFlagAndAllowsRelock()
    {
        using var indigoOut = new MemoryStream();
        using var uniOut = new MemoryStream();
        await using var hid = HidController.CreateForTesting(indigoOut, uniOut);

        Assert.True(await hid.LockScreenAsync(
            holdMs: 70, postUndimSettleMs: 0, postLockSettleMs: 0, respectDebounce: false));
        Assert.True(hid.IsLockedByController);

        await hid.SendKeyboardKeyAsync(0x04, HidButtonState.Down);
        Assert.False(hid.IsLockedByController);

        Assert.True(await hid.LockScreenAsync(
            holdMs: 70, postUndimSettleMs: 0, postLockSettleMs: 0, respectDebounce: false));
        Assert.True(hid.IsLockedByController);
    }

    [Fact]
    public async Task ShutdownAndTimeout_BoundsIdleStreamAndSkipsUiDispatchOnExit()
    {
        Assert.InRange(DisplayServiceClient.DefaultStreamIdleTimeoutSeconds, 8UL, 30UL);

        int uiCalls = 0;
        var bridge = new WindowsClipboardBridge(_ =>
        {
            Interlocked.Increment(ref uiCalls);
            return Task.CompletedTask;
        });
        await using var engine = new ClipboardSyncEngine(bridge);
        await engine.DetachAsync(allowUiDispatch: false);

        Assert.Equal(0, Volatile.Read(ref uiCalls));
    }

    [Fact]
    public void D3D11VideoPresenter_PrivacyBlur_DownsamplesSharpPatternIntoFrostedBlur()
    {
        D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            [FeatureLevel.Level_11_0],
            out ID3D11Device? device,
            out _,
            out ID3D11DeviceContext? context).CheckError();

        using (device!)
        using (context!)
        using (var videoDevice = device.QueryInterface<ID3D11VideoDevice>())
        using (var videoContext = context.QueryInterface<ID3D11VideoContext>())
        {
            const uint w = 128;
            const uint h = 128;
            // Half pure black (0), half pure white (255) -> sharp vertical edge before blur.
            byte[] srcBgra = new byte[w * h * 4];
            for (uint y = 0; y < h; y++)
            {
                for (uint x = 0; x < w; x++)
                {
                    byte v = x < w / 2 ? (byte)0x00 : (byte)0xFF;
                    uint i = (y * w + x) * 4;
                    srcBgra[i] = v;
                    srcBgra[i + 1] = v;
                    srcBgra[i + 2] = v;
                    srcBgra[i + 3] = 0xFF;
                }
            }

            unsafe
            {
                fixed (byte* pData = srcBgra)
                {
                    var srcDesc = new Texture2DDescription(
                        Format.B8G8R8A8_UNorm, w, h, 1, 1,
                        BindFlags.ShaderResource | BindFlags.RenderTarget, ResourceUsage.Default);
                    using var srcTex = device.CreateTexture2D(srcDesc, [new SubresourceData((nint)pData, w * 4)]);
                    using var tiny = D3D11VideoPresenter.CreateDownsampledBlurTexture(device, context, videoDevice, videoContext, srcTex, 32, 32);
                    Assert.NotNull(tiny);

                    var dstDesc = new Texture2DDescription(
                        Format.B8G8R8A8_UNorm, w, h, 1, 1,
                        BindFlags.RenderTarget | BindFlags.ShaderResource, ResourceUsage.Default);
                    using var dstTex = device.CreateTexture2D(dstDesc);
                    Assert.True(D3D11VideoPresenter.BlitBgraTextureScaled(device, videoDevice, videoContext, tiny!, dstTex));

                    byte[]? rgba = D3D11VideoPresenter.ReadBgraTextureWithCopyResource(device, context, dstTex, out uint outW, out uint outH);
                    Assert.NotNull(rgba);
                    Assert.Equal(w, outW);
                    Assert.Equal(h, outH);

                    // Seam pixels around x=64 must transition smoothly rather than sharp 0/255 step.
                    byte leftEdge = rgba![(64 * (int)w + 36) * 4];
                    byte centerSeam = rgba[(64 * (int)w + 64) * 4];
                    byte rightEdge = rgba[(64 * (int)w + 92) * 4];
                    Assert.InRange(centerSeam, (byte)40, (byte)215);
                    Assert.True(leftEdge < centerSeam);
                    Assert.True(centerSeam < rightEdge);
                }
            }
        }
    }

    [Fact]
    public async Task HidController_SwipeAsync_WithPauseBeforeRelease_EmitsStationaryBrakeContactsBeforeRelease()
    {
        using var indigoOut = new MemoryStream();
        using var uniOut = new MemoryStream();
        await using var hid = HidController.CreateForTesting(indigoOut, uniOut);

        ushort x1 = 30000, y1 = 20000, x2 = 30000, y2 = 45000;
        await hid.SwipeAsync(x1, y1, x2, y2, steps: 4, stepDelayMs: 0, ct: CancellationToken.None, pauseBeforeReleaseMs: 60);

        byte[] raw = uniOut.ToArray();
        byte[] finalContactHeader =
        [
            HidController.TouchscreenReportId, 0x01, 0x05, HidController.StateContact,
            (byte)(x2 & 0xFF), (byte)(x2 >> 8), (byte)(y2 & 0xFF), (byte)(y2 >> 8)
        ];
        byte[] finalReleaseHeader =
        [
            HidController.TouchscreenReportId, 0x01, 0x05, HidController.StateRelease,
            (byte)(x2 & 0xFF), (byte)(x2 >> 8), (byte)(y2 & 0xFF), (byte)(y2 >> 8)
        ];

        int contactAtEndCount = CountOccurrences(raw, finalContactHeader);
        int releaseAtEndCount = CountOccurrences(raw, finalReleaseHeader);
        Assert.True(contactAtEndCount >= 4, $"Expected final step + >=3 stationary brake contacts at (x2, y2), got {contactAtEndCount}.");
        Assert.Equal(1, releaseAtEndCount);

        static int CountOccurrences(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle)
        {
            int count = 0;
            int idx = 0;
            while (idx <= haystack.Length - needle.Length)
            {
                int found = haystack[idx..].IndexOf(needle);
                if (found < 0) break;
                count++;
                idx += found + needle.Length;
            }
            return count;
        }
    }

    [Fact]
    public void TrackpadScrollPlanner_InterpolatesSmoothlyResetsRunwayAndBrakesOnIdle()
    {
        var planner = new TrackpadScrollPlanner();

        // Tiny < deadzone jitter does not initiate touch.
        planner.AddWheelDelta(4, 0.50, 100);
        Assert.Equal(ScrollActionKind.None, planner.Step(100).Kind);

        // Discrete 120-notch splits smoothly across multiple rate-capped ticks without jumping.
        planner.AddWheelDelta(120, 0.50, 120);
        var s1 = planner.Step(120);
        Assert.Equal(ScrollActionKind.BeginAndMove, s1.Kind);
        Assert.Equal(TrackpadScrollPlanner.RunwayAnchorY, s1.FromY, 3);
        Assert.InRange(s1.ToY - s1.FromY, 0.015, TrackpadScrollPlanner.MaxNormalizedStepPerTick + 0.0001);

        var moves = new List<ScrollStepCommand> { s1 };
        for (int i = 1; i <= 5; i++)
        {
            var st = planner.Step(120 + i * 16);
            if (st.Kind != ScrollActionKind.None)
            {
                moves.Add(st);
            }
        }
        // One 120 notch = ScrollDistancePerNotch of travel, split into rate-capped 0.03 ticks.
        int expectedTicks = (int)Math.Ceiling(TrackpadScrollPlanner.ScrollDistancePerNotch / TrackpadScrollPlanner.MaxNormalizedStepPerTick);
        Assert.True(moves.Count >= expectedTicks);
        Assert.All(moves, m => Assert.NotEqual(ScrollActionKind.BrakeAndRelease, m.Kind));

        // Continuous Precision Trackpad push past upper runway must emit ResetRunwayAndMove seamlessly.
        bool sawReset = false;
        for (int t = 0; t < 20; t++)
        {
            planner.AddWheelDelta(60, 0.52, 300 + t * 16);
            var st = planner.Step(300 + t * 16);
            if (st.Kind == ScrollActionKind.ResetRunwayAndMove)
            {
                sawReset = true;
                break;
            }
        }
        Assert.True(sawReset);

        // Draining remaining delta then waiting past IdleReleaseMs must emit BrakeAndRelease.
        long tick = 800;
        ScrollStepCommand finalCmd = default;
        for (int i = 0; i < 40; i++)
        {
            var st = planner.Step(tick);
            if (st.Kind == ScrollActionKind.BrakeAndRelease)
            {
                finalCmd = st;
                break;
            }
            tick += 20;
        }
        Assert.Equal(ScrollActionKind.BrakeAndRelease, finalCmd.Kind);
        Assert.False(planner.IsActive);
    }

    [Fact]
    public void TrackpadScrollPlanner_ReverseWheelCancelsPendingDeltaAndCancelReleasesActiveDrag()
    {
        var planner = new TrackpadScrollPlanner();
        planner.AddWheelDelta(120, 0.50, 0);
        var first = planner.Step(0);
        Assert.Equal(ScrollActionKind.BeginAndMove, first.Kind);

        // A large reverse notch must discard leftover forward pending delta instead of netting out.
        planner.AddWheelDelta(-120, 0.50, 16);
        var reversed = planner.Step(16);
        Assert.Equal(ScrollActionKind.Move, reversed.Kind);
        Assert.True(reversed.ToY < reversed.FromY, "Reversed wheel must drag the opposite direction.");

        var cancel = planner.CancelActive();
        Assert.NotNull(cancel);
        Assert.Equal(ScrollActionKind.BrakeAndRelease, cancel!.Value.Kind);
        Assert.False(planner.IsActive);
        Assert.Null(planner.CancelActive());
    }

    [Fact]
    public void HidController_ReleaseTimestampShortensQuickTapAndNeverMovesBackwards()
    {
        // Quick tap: release is reported 40 ms after touch-down regardless of actual elapsed time.
        ulong shortened = HidController.ComputeReleaseTimestamp(
            touchDownMach: 1_000_000,
            lastTouchMach: 1_000_000,
            elapsedMs: 120,
            nowMach: 1_000_000 + 2_880_000);
        Assert.Equal(1_000_000UL + HidController.TapReportedDurationTicks, shortened);

        // A move sample stamped later than the shortened release must win, with a +1 ms delta.
        ulong clamped = HidController.ComputeReleaseTimestamp(
            touchDownMach: 1_000_000,
            lastTouchMach: 1_000_000 + 5_000_000,
            elapsedMs: 120,
            nowMach: 1_000_000 + 5_100_000);
        Assert.Equal(1_000_000UL + 5_000_000 + 24_000, clamped);

        // Long press past the threshold reports the real clock.
        ulong real = HidController.ComputeReleaseTimestamp(
            touchDownMach: 1_000_000,
            lastTouchMach: 1_000_000,
            elapsedMs: HidController.TapShortenThresholdMs,
            nowMach: 99_000_000);
        Assert.Equal(99_000_000UL, real);
    }

    [Fact]
    public void D3D11VideoPresenter_Nv12AndBgraProbes_DetectLockScreenAndTrailingPadding()
    {
        const int w = 264;
        const int h = 272;
        byte[] nv12Black = new byte[w * h];
        Array.Fill(nv12Black, (byte)16); // BT.709 studio black (locked iPhone screen off)

        var blackAnalysis = D3D11VideoPresenter.AnalyzeNv12LumaSpan(nv12Black, w, h, w, 0, 0, w, h);
        Assert.True(blackAnalysis.Valid);
        Assert.True(blackAnalysis.IsUniformBlack);

        // Dark mode wallpaper / UI with top status bar clock & home indicator must NOT trigger black lock.
        byte[] nv12DarkMode = (byte[])nv12Black.Clone();
        for (int x = 100; x < 160; x++)
        {
            nv12DarkMode[12 * w + x] = 210;
        }
        var darkAnalysis = D3D11VideoPresenter.AnalyzeNv12LumaSpan(nv12DarkMode, w, h, w, 0, 0, w, h);
        Assert.True(darkAnalysis.Valid);
        Assert.False(darkAnalysis.IsUniformBlack);

        // Simulated VideoToolbox container 264x272 around 256x256 active screen (8px right, 16px bottom padding).
        byte[] nv12Padded = new byte[w * h];
        Array.Fill(nv12Padded, (byte)16);
        for (int y = 0; y < 256; y++)
        {
            for (int x = 0; x < 256; x++)
            {
                nv12Padded[y * w + x] = 160;
            }
        }
        var padAnalysis = D3D11VideoPresenter.AnalyzeNv12LumaSpan(nv12Padded, w, h, w, 0, 0, w, h);
        Assert.True(padAnalysis.Valid);
        Assert.False(padAnalysis.IsUniformBlack);
        Assert.Equal(256, padAnalysis.ContentRight);
        Assert.Equal(256, padAnalysis.ContentBottom);

        // GPU BGRA probe check
        byte[] bgraBlack = new byte[16 * 32 * 4];
        for (int i = 3; i < bgraBlack.Length; i += 4) bgraBlack[i] = 255;
        Assert.True(D3D11VideoPresenter.AnalyzeBgraProbeSpan(bgraBlack, 16, 32, 16 * 4).IsUniformBlack);

        bgraBlack[(5 * 16 + 8) * 4 + 1] = 120; // visible pixel
        Assert.False(D3D11VideoPresenter.AnalyzeBgraProbeSpan(bgraBlack, 16, 32, 16 * 4).IsUniformBlack);
    }
}

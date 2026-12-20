using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;
using FeatureLevel = Vortice.Direct3D.FeatureLevel;
using MfResultCode = Vortice.MediaFoundation.ResultCode;

namespace IphoneFluent.Media;

/// <summary>
/// Active cropping rectangle in decoded pixel coordinates (pixels inset from each edge).
/// </summary>
public readonly record struct VideoCropRect(int Left, int Top, int Right, int Bottom)
{
    public bool IsEmpty => Left == 0 && Top == 0 && Right == 0 && Bottom == 0;
}

/// <summary>
/// Diagnostic summary of decoder and presenter capabilities.
/// </summary>
public sealed record VideoPresenterStats(
    string DecoderMode,
    bool IsHardwareDecoder,
    uint CodedWidth,
    uint CodedHeight,
    uint DisplayWidth,
    uint DisplayHeight,
    long FramesDecoded,
    long FramesPresented);

/// <summary>
/// Hardware-accelerated Media Foundation (HEVC / H.264) + D3D11 VideoProcessor presenter
/// driving a WinUI 3 <c>SwapChainPanel</c> at sub-frame latency.
/// Falls back cleanly to software Media Foundation decoding + dynamic NV12 upload on
/// virtual machines or older GPUs without hardware HEVC decode.
/// </summary>
public sealed class D3D11VideoPresenter : IDisposable
{
    private static readonly Guid FormatHevc = VideoFormatGuids.FromFourCC(new FourCC("HEVC"));
    private static readonly Guid FormatH264 = VideoFormatGuids.FromFourCC(new FourCC("H264"));
    private static readonly Guid FormatNv12 = VideoFormatGuids.FromFourCC(new FourCC("NV12"));

    private readonly object _sync = new();
    private bool _disposed;
    private bool _mfStarted;

    // D3D11 & DXGI core state
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private ID3D11Multithread? _multithread;
    private ID3D11VideoDevice? _videoDevice;
    private ID3D11VideoContext? _videoContext;
    private IMFDXGIDeviceManager? _dxgiManager;
    private IDXGISwapChain1? _swapChain;
    private nint _panelIUnknown;
    private SynchronizationContext? _uiContext;

    // Panel sizing (physical pixels) & DPI
    private uint _panelWidth = 1080;
    private uint _panelHeight = 1920;
    private float _dpiScale = 1.0f;

    // Video processor cache (rebuilt when input texture dims or swapchain dims change)
    private ID3D11VideoProcessorEnumerator? _vpEnumerator;
    private ID3D11VideoProcessor? _videoProcessor;
    private ID3D11VideoProcessorOutputView? _outputView;
    private ID3D11VideoProcessorInputView? _cachedInputView;
    private nint _cachedInputViewTexture;
    private uint _cachedInputViewSubresource;
    private bool _vpStreamStateValid;
    private int _vpSrcL, _vpSrcT, _vpSrcR, _vpSrcB;
    private int _vpDstL, _vpDstT, _vpDstR, _vpDstB;
    private int _vpRotationDegrees = -1;
    private ID3D11Texture2D? _cpuNv12Texture;
    private ID3D11Texture2D? _lastRenderedTexture;
    private ID3D11Texture2D? _lastNonBlackTexture;
    private ID3D11Texture2D? _captureStagingTexture;
    private ID3D11Texture2D? _blurredTinyTexture;
    private ID3D11Texture2D? _lumaProbeRt;
    private readonly ID3D11Texture2D?[] _lumaProbeStaging = new ID3D11Texture2D?[2];
    private ID3D11VideoProcessorEnumerator? _lumaProbeEnum;
    private ID3D11VideoProcessor? _lumaProbeVp;
    private uint _lumaProbeInW;
    private uint _lumaProbeInH;
    private int _lumaProbeWriteIdx;
    private int _lumaProbeLastWrittenIdx;
    private bool _lumaProbePendingRead;
    private long _lumaProbePendingTickMs;
    private ID3D11Texture2D? _edgeRightRt;
    private ID3D11Texture2D? _edgeRightStaging;
    private ID3D11Texture2D? _edgeBottomRt;
    private ID3D11Texture2D? _edgeBottomStaging;
    private const long LockProbeIntervalMs = 1000;
    private bool _privacyBlurred;
    private bool _externalBlackScreenLocked;
    private long _blackRunStartTickMs;
    private long _lastLockProbeTickMs;
    private int _consecutiveBlackFrames;
    private int _consecutiveNonBlackFrames;
    private long _suppressExternalLockDetectUntilTickMs;
    private long _suppressExternalLockClearUntilTickMs;
    private uint _lastRenderedWidth;
    private uint _lastRenderedHeight;
    private uint _lastNonBlackWidth;
    private uint _lastNonBlackHeight;
    private uint _stagingWidth;
    private uint _stagingHeight;
    private uint _vpInputWidth;
    private uint _vpInputHeight;
    private uint _vpOutputWidth;
    private uint _vpOutputHeight;

    // Auto trailing edge padding detection (removes iOS VideoToolbox right/bottom alignment bars)
    private uint _edgeBaseWidth;
    private uint _edgeBaseHeight;
    private uint _observedMaxRight;
    private uint _observedMaxBottom;
    private uint _autoTrimRight;
    private uint _autoTrimBottom;
    private int _edgeConfirmFrames;
    private int _edgeScanCounter;

    // Active MediaFoundation decoder state
    private IMFTransform? _decoder;
    private bool _decoderIsHevc;
    private bool _decoderIsHardware;
    private bool _decoderProvidesSamples;
    private uint _decoderOutputBufSize;
    private uint _decoderWidth;
    private uint _decoderHeight;
    private int _nv12Stride;

    // Live frame stats
    private uint _activeWidth;
    private uint _activeHeight;
    private int _manualRotationDegrees;
    private long _framesDecoded;
    private long _framesPresented;

    public (uint Width, uint Height) CurrentVideoSize
    {
        get
        {
            lock (_sync)
            {
                return GetEffectiveDisplaySizeLocked();
            }
        }
    }

    public int ManualRotationDegrees
    {
        get
        {
            lock (_sync)
            {
                return _manualRotationDegrees;
            }
        }
    }

    /// <summary>
    /// True when the displayed video is landscape (wider than tall), either natively or via manual rotation.
    /// </summary>
    public bool IsLandscape
    {
        get
        {
            lock (_sync)
            {
                var (w, h) = GetEffectiveDisplaySizeLocked();
                return w > 0 && h > 0 && w > h;
            }
        }
    }

    public void SetManualRotationDegrees(int degrees)
    {
        int normalized = ((degrees % 360) + 360) % 360;
        normalized = normalized switch
        {
            90 or 180 or 270 => normalized,
            _ => 0
        };

        (uint Width, uint Height)? notify = null;
        lock (_sync)
        {
            if (_manualRotationDegrees == normalized)
            {
                return;
            }
            _manualRotationDegrees = normalized;
            _lastRenderedTexture?.Dispose();
            _lastRenderedTexture = null;
            _lastRenderedWidth = 0;
            _lastRenderedHeight = 0;
            _lastNonBlackTexture?.Dispose();
            _lastNonBlackTexture = null;
            _lastNonBlackWidth = 0;
            _lastNonBlackHeight = 0;
            var eff = GetEffectiveDisplaySizeLocked();
            if (eff.Width > 0 && eff.Height > 0)
            {
                notify = eff;
            }
        }

        if (notify is { } size)
        {
            FrameSizeChanged?.Invoke(this, size);
        }
    }

    private (uint Width, uint Height) GetEffectiveDisplaySizeLocked() =>
        _manualRotationDegrees is 90 or 270
            ? (_activeHeight, _activeWidth)
            : (_activeWidth, _activeHeight);

    /// <summary>
    /// Copies the last presented frame (captured immediately prior to SwapChain.Present)
    /// into a cropped RGBA byte array (row-major, opaque alpha). Returns null when no frame
    /// has been presented yet.
    /// </summary>
    public byte[]? TryCaptureFrameRgba(out uint width, out uint height)
    {
        byte[]? rawSurface;
        uint w;
        uint h;
        uint activeW;
        uint activeH;

        lock (_sync)
        {
            width = 0;
            height = 0;
            if (_disposed || _device is null || _context is null || _framesPresented == 0 ||
                _lastRenderedTexture is null || _lastRenderedWidth == 0 || _lastRenderedHeight == 0 ||
                _activeWidth == 0 || _activeHeight == 0)
            {
                return null;
            }

            w = _lastRenderedWidth;
            h = _lastRenderedHeight;
            (activeW, activeH) = GetEffectiveDisplaySizeLocked();

            EnsureCaptureStagingTextureLocked(w, h);
            if (_captureStagingTexture is null)
            {
                return null;
            }

            try
            {
                // Vortice ID3D11DeviceContext.CopyResource takes (dstResource, srcResource).
                _context.CopyResource(_captureStagingTexture, _lastRenderedTexture);
                MappedSubresource mapped = _context.Map(_captureStagingTexture, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                try
                {
                    if (mapped.RowPitch < (int)w * 4) return null;
                    rawSurface = new byte[(int)w * (int)h * 4];
                    unsafe
                    {
                        byte* src = (byte*)mapped.DataPointer;
                        fixed (byte* dstFixed = rawSurface)
                        {
                            int copyBytes = (int)w * 4;
                            for (int row = 0; row < (int)h; row++)
                            {
                                Buffer.MemoryCopy(
                                    src + (long)row * mapped.RowPitch,
                                    dstFixed + (long)row * copyBytes,
                                    copyBytes,
                                    copyBytes);
                            }
                        }
                    }
                }
                finally
                {
                    _context.Unmap(_captureStagingTexture, 0);
                }
            }
            catch
            {
                return null;
            }
        }

        // Convert BGRA -> opaque RGBA and crop out pillarbox/letterbox bars off the GPU lock.
        return CropBgraSurfaceToRgba(rawSurface, w, h, activeW, activeH, out width, out height);
    }

    internal static byte[]? CropBgraSurfaceToRgba(
        ReadOnlySpan<byte> bgraSurface,
        uint surfaceWidth,
        uint surfaceHeight,
        uint activeWidth,
        uint activeHeight,
        out uint outWidth,
        out uint outHeight)
    {
        outWidth = 0;
        outHeight = 0;
        if (surfaceWidth == 0 || surfaceHeight == 0 || activeWidth == 0 || activeHeight == 0)
        {
            return null;
        }
        if (bgraSurface.Length < (int)surfaceWidth * (int)surfaceHeight * 4)
        {
            return null;
        }

        var fit = ComputeAspectFitRect(activeWidth, activeHeight, surfaceWidth, surfaceHeight);
        int cw = fit.Right - fit.Left;
        int ch = fit.Bottom - fit.Top;
        if (cw <= 2 || ch <= 2)
        {
            return null;
        }

        byte[] cropped = new byte[cw * ch * 4];
        for (int row = 0; row < ch; row++)
        {
            int srcRowOffset = ((fit.Top + row) * (int)surfaceWidth + fit.Left) * 4;
            int dstRowOffset = row * cw * 4;
            for (int col = 0; col < cw; col++)
            {
                int s = srcRowOffset + col * 4;
                int d = dstRowOffset + col * 4;
                cropped[d] = bgraSurface[s + 2];     // R
                cropped[d + 1] = bgraSurface[s + 1]; // G
                cropped[d + 2] = bgraSurface[s];     // B
                cropped[d + 3] = 255;                // Force opaque alpha
            }
        }

        outWidth = (uint)cw;
        outHeight = (uint)ch;
        return cropped;
    }

    internal static byte[]? ReadBgraTextureWithCopyResource(
        ID3D11Device device,
        ID3D11DeviceContext context,
        ID3D11Texture2D sourceTexture,
        out uint width,
        out uint height)
    {
        var desc = sourceTexture.Description;
        width = desc.Width;
        height = desc.Height;
        var stagingDesc = new Texture2DDescription(
            desc.Format,
            desc.Width,
            desc.Height,
            mipLevels: 1,
            arraySize: 1,
            bindFlags: BindFlags.None,
            usage: ResourceUsage.Staging,
            cpuAccessFlags: CpuAccessFlags.Read,
            sampleCount: 1,
            sampleQuality: 0,
            miscFlags: ResourceOptionFlags.None);
        using ID3D11Texture2D staging = device.CreateTexture2D(stagingDesc);
        context.CopyResource(staging, sourceTexture);
        MappedSubresource mapped = context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            byte[] raw = new byte[(int)width * (int)height * 4];
            unsafe
            {
                byte* src = (byte*)mapped.DataPointer;
                fixed (byte* dst = raw)
                {
                    int rowBytes = (int)width * 4;
                    for (int row = 0; row < (int)height; row++)
                    {
                        Buffer.MemoryCopy(src + (long)row * mapped.RowPitch, dst + (long)row * rowBytes, rowBytes, rowBytes);
                    }
                }
            }
            return CropBgraSurfaceToRgba(raw, width, height, width, height, out width, out height);
        }
        finally
        {
            context.Unmap(staging, 0);
        }
    }

    private bool _decoderNeedsKeyframe;
    private long _lastKeyframeRequestTickMs;

    private bool IsKeyframeRequestDueLocked()
    {
        long now = Environment.TickCount64;
        if (now - _lastKeyframeRequestTickMs < 500)
        {
            return false;
        }
        _lastKeyframeRequestTickMs = now;
        return true;
    }

    public event EventHandler<(uint Width, uint Height)>? FrameSizeChanged;
    public event Action<bool>? ExternalLockStateChanged;
    /// <summary>
    /// Raised when the decoder was reset (corrupt AU, stream change, device loss) so the caller
    /// can request a fresh keyframe; without one the mirror stays frozen on the last frame.
    /// </summary>
    public event Action? KeyframeNeeded;

    public bool IsExternalBlackScreenLocked
    {
        get { lock (_sync) return _externalBlackScreenLocked; }
    }

    public long FramesPresented
    {
        get { lock (_sync) return _framesPresented; }
    }

    /// <summary>
    /// Suppresses external lock/unlock transitions during explicit controller Lock/Unlock commands
    /// so fade-to-black transitions don't bounce the lock indicator.
    /// </summary>
    public void SuppressExternalLockTransitions(int suppressDetectMs = 0, int suppressClearMs = 0)
    {
        long now = Environment.TickCount64;
        lock (_sync)
        {
            if (suppressDetectMs > 0)
            {
                _suppressExternalLockDetectUntilTickMs = Math.Max(_suppressExternalLockDetectUntilTickMs, now + suppressDetectMs);
            }
            if (suppressClearMs > 0)
            {
                _suppressExternalLockClearUntilTickMs = Math.Max(_suppressExternalLockClearUntilTickMs, now + suppressClearMs);
            }
        }
    }

    public void ResetExternalLockState()
    {
        lock (_sync)
        {
            _externalBlackScreenLocked = false;
            _blackRunStartTickMs = 0;
            _lastLockProbeTickMs = 0;
            _consecutiveBlackFrames = 0;
            _consecutiveNonBlackFrames = 0;
            _lumaProbePendingRead = false;
        }
    }

    private bool IsLockProbeDueLocked(long now) =>
        _lastLockProbeTickMs == 0 || now - _lastLockProbeTickMs >= LockProbeIntervalMs;

    /// <summary>
    /// Evaluates any completed GPU black-screen probe or elapsed black-screen grace window even when
    /// iOS pauses further RTP frames immediately after sending a black lock frame (1 Hz cadence).
    /// </summary>
    public void PollBlackScreenCheck()
    {
        bool? lockChange = null;
        long now = Environment.TickCount64;
        lock (_sync)
        {
            if (_disposed || _swapChain is null || _framesPresented == 0)
            {
                return;
            }

            if (_lumaProbePendingRead && now - _lumaProbePendingTickMs >= 160)
            {
                var stg = _lumaProbeStaging[_lumaProbeLastWrittenIdx];
                _lumaProbePendingRead = false;
                if (stg is not null && TryReadBgraProbeIsBlackLocked(stg, ProbeW, ProbeH, out bool isBlack, out _))
                {
                    if (!isBlack && _lastRenderedTexture is not null)
                    {
                        PromoteLastRenderedToNonBlackLocked();
                    }
                    EvaluateBlackScreenStateLocked(isBlack, _lumaProbePendingTickMs, out lockChange);
                }
            }

            if (!lockChange.HasValue &&
                _blackRunStartTickMs > 0 &&
                !_externalBlackScreenLocked &&
                now >= _suppressExternalLockDetectUntilTickMs &&
                now - _blackRunStartTickMs >= 850)
            {
                _externalBlackScreenLocked = true;
                _privacyBlurred = true;
                CaptureBlurredSnapshotLocked();
                RenderBlurredSwapChainLocked();
                lockChange = true;
            }
        }

        if (lockChange.HasValue)
        {
            ExternalLockStateChanged?.Invoke(lockChange.Value);
        }
    }

    public VideoPresenterStats GetStats()
    {
        lock (_sync)
        {
            string mode = _decoder is null
                ? "Idle"
                : (_decoderIsHardware ? "Hardware DXVA2/D3D11" : "Software MFT");
            return new VideoPresenterStats(
                mode,
                _decoderIsHardware,
                _decoderWidth,
                _decoderHeight,
                _activeWidth,
                _activeHeight,
                _framesDecoded,
                _framesPresented);
        }
    }

    /// <summary>
    /// Initializes D3D11 device + MediaFoundation + DXGI swapchain for composition and attaches it
    /// to a WinUI 3 <c>SwapChainPanel</c> COM pointer.
    /// </summary>
    public void AttachPanel(nint swapChainPanelIUnknown, uint pixelWidth, uint pixelHeight, float dpiScale = 1.0f)
    {
        if (swapChainPanelIUnknown == nint.Zero)
        {
            throw new ArgumentException("SwapChainPanel IUnknown pointer cannot be zero.", nameof(swapChainPanelIUnknown));
        }

        lock (_sync)
        {
            ThrowIfDisposed();
            EnsureD3D11Initialized();

            _panelWidth = Math.Max(16u, pixelWidth);
            _panelHeight = Math.Max(16u, pixelHeight);
            _dpiScale = Math.Max(0.5f, dpiScale);
            _uiContext = SynchronizationContext.Current ?? _uiContext;

            if (_panelIUnknown != swapChainPanelIUnknown)
            {
                if (_panelIUnknown != nint.Zero)
                {
                    try { Marshal.Release(_panelIUnknown); } catch { }
                }
                // Hold our own reference: the panel can be destroyed while device-loss rebuilds
                // still use the stored pointer.
                Marshal.AddRef(swapChainPanelIUnknown);
                _panelIUnknown = swapChainPanelIUnknown;
            }
            if (_swapChain is null)
            {
                CreateSwapChainLocked();
            }

            BindSwapChainToPanel(swapChainPanelIUnknown, _swapChain!);
            if (_privacyBlurred)
            {
                RenderBlurredSwapChainLocked();
            }
        }
    }

    /// <summary>
    /// Initializes the D3D11 device and MediaFoundation pipeline off-screen (useful for unit tests
    /// or warm startup prior to XAML load).
    /// </summary>
    public void InitializeDeviceOnly()
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            EnsureD3D11Initialized();
        }
    }

    /// <summary>
    /// Resizes the composition swapchain cleanly to match the panel's physical dimensions.
    /// </summary>
    public void Resize(uint pixelWidth, uint pixelHeight, float dpiScale = 1.0f)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            uint w = Math.Max(16u, pixelWidth);
            uint h = Math.Max(16u, pixelHeight);
            float scale = Math.Max(0.5f, dpiScale);

            if (_panelWidth == w && _panelHeight == h && Math.Abs(_dpiScale - scale) < 0.001f)
            {
                return;
            }

            _panelWidth = w;
            _panelHeight = h;
            _dpiScale = scale;

            if (_swapChain is null)
            {
                if (_panelIUnknown != nint.Zero)
                {
                    // Self-heal after a failed device-loss rebuild: recreate device + swapchain.
                    try
                    {
                        EnsureD3D11Initialized();
                        CreateSwapChainLocked();
                        if (_swapChain is not null)
                        {
                            BindOrSchedulePanelBindLocked(_swapChain);
                        }
                    }
                    catch
                    {
                    }
                }
                if (_swapChain is null)
                {
                    return;
                }
            }

            _outputView?.Dispose();
            _outputView = null;
            _vpOutputWidth = 0;
            _vpOutputHeight = 0;

            Result resize = _swapChain.ResizeBuffers(2, _panelWidth, _panelHeight, Format.B8G8R8A8_UNorm, SwapChainFlags.None);
            if (resize.Failure)
            {
                // A failed resize leaves the swapchain unusable; drop the device so the next
                // frame rebuilds everything instead of presenting into a dead swapchain.
                HandleDeviceLossLocked();
                return;
            }
            ApplyDpiTransformLocked();
            if (_privacyBlurred)
            {
                RenderBlurredSwapChainLocked();
            }
            else if (_framesPresented > 0 &&
                     (_lastNonBlackTexture ?? _lastRenderedTexture) is { } snap &&
                     _device is not null &&
                     _videoDevice is not null &&
                     _videoContext is not null)
            {
                try
                {
                    using ID3D11Texture2D backBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
                    if (BlitBgraTextureScaled(_device, _videoDevice, _videoContext, snap, backBuffer))
                    {
                        _swapChain.Present(0, PresentFlags.None);
                    }
                }
                catch
                {
                }
            }
        }
    }

    public bool IsPrivacyBlurred
    {
        get { lock (_sync) return _privacyBlurred; }
    }

    /// <summary>
    /// Enables or disables GPU frosted privacy blur on the mirror swapchain so disconnected or
    /// locked states never leave a crisp freeze frame visible.
    /// </summary>
    public void SetPrivacyBlur(bool blurred)
    {
        lock (_sync)
        {
            if (_disposed || _privacyBlurred == blurred)
            {
                return;
            }

            _privacyBlurred = blurred;
            if (blurred)
            {
                CaptureBlurredSnapshotLocked();
                RenderBlurredSwapChainLocked();
            }
            else
            {
                _blurredTinyTexture?.Dispose();
                _blurredTinyTexture = null;
            }
        }
    }

    /// <summary>
    /// Resets the active decoder and clears presenter geometry when a mirroring stream stops.
    /// When <paramref name="preservePrivacyBlur"/> is true, keeps the downsampled privacy blur on screen
    /// rather than exposing a sharp freeze frame.
    /// </summary>
    public void ResetStream(bool preservePrivacyBlur = true)
    {
        lock (_sync)
        {
            if (preservePrivacyBlur)
            {
                _privacyBlurred = true;
                CaptureBlurredSnapshotLocked();
            }
            ReleaseDecoderLocked();
            ReleaseVideoProcessorLocked();
            if (preservePrivacyBlur)
            {
                RenderBlurredSwapChainLocked();
            }
            else
            {
                _privacyBlurred = false;
                _blurredTinyTexture?.Dispose();
                _blurredTinyTexture = null;
            }
            _activeWidth = 0;
            _activeHeight = 0;
            _manualRotationDegrees = 0;
            _framesDecoded = 0;
            _framesPresented = 0;
            _decoderNeedsKeyframe = false;
            _lastKeyframeRequestTickMs = 0;
            _edgeBaseWidth = 0;
            _edgeBaseHeight = 0;
            _observedMaxRight = 0;
            _observedMaxBottom = 0;
            _autoTrimRight = 0;
            _autoTrimBottom = 0;
            _edgeConfirmFrames = 0;
            _edgeScanCounter = 0;
            _externalBlackScreenLocked = false;
            _blackRunStartTickMs = 0;
            _lastLockProbeTickMs = 0;
            _consecutiveBlackFrames = 0;
            _consecutiveNonBlackFrames = 0;
            _lumaProbePendingRead = false;
        }
    }

    /// <summary>
    /// Submits one Annex-B HEVC or H.264 access unit to Media Foundation and presents any newly
    /// decoded frame(s) to the attached SwapChain.
    /// </summary>
    public bool SubmitFrame(
        byte[] annexBData,
        bool isHevc,
        uint codedWidth,
        uint codedHeight,
        VideoCropRect crop = default,
        long sampleTimeHns = 0,
        bool isKeyframe = true)
    {
        if (annexBData is null || annexBData.Length == 0)
        {
            return false;
        }

        (uint Width, uint Height)? notifySize = null;
        bool? notifyExternalLock = null;
        bool presentedAny = false;
        bool needsKeyframe = false;

        lock (_sync)
        {
            if (_disposed)
            {
                return false;
            }

            EnsureD3D11Initialized();

            uint targetW = codedWidth > 0 ? codedWidth : (_decoderWidth > 0 ? _decoderWidth : 1179u);
            uint targetH = codedHeight > 0 ? codedHeight : (_decoderHeight > 0 ? _decoderHeight : 2556u);

            if (_decoder is null ||
                _decoderIsHevc != isHevc ||
                (codedWidth > 0 && codedWidth != _decoderWidth) ||
                (codedHeight > 0 && codedHeight != _decoderHeight))
            {
                if (!ConfigureDecoderLocked(isHevc, targetW, targetH))
                {
                    return false;
                }
                _decoderNeedsKeyframe = true;
            }

            bool skipDecode = false;
            if (_decoderNeedsKeyframe && !isKeyframe)
            {
                // A freshly configured or reset decoder has no reference frame; feeding P-frames
                // produces garbage or nothing. Ask for a keyframe and drop until one arrives.
                needsKeyframe = IsKeyframeRequestDueLocked();
                skipDecode = true;
            }
            else
            {
                _decoderNeedsKeyframe = false;
                if (isKeyframe)
                {
                    _lastKeyframeRequestTickMs = 0;
                }
            }

            if (!skipDecode)
            {
                try
                {
                    using IMFSample inputSample = CreateInputSample(annexBData, sampleTimeHns);
                    try
                    {
                        _decoder?.ProcessInput(0, inputSample, 0);
                    }
                    catch (SharpGenException ex) when (ex.ResultCode == MfResultCode.Notaccepting)
                    {
                        // Drain pending output frames first, then retry input once.
                        presentedAny |= DrainOutputFramesLocked(targetW, targetH, crop, ref notifySize, ref notifyExternalLock);
                        _decoder?.ProcessInput(0, inputSample, 0);
                    }

                    presentedAny |= DrainOutputFramesLocked(targetW, targetH, crop, ref notifySize, ref notifyExternalLock);
                }
                catch (SharpGenException)
                {
                    // A corrupt or non-decodable access unit must not kill the receive loop.
                    // Reset the decoder so the next keyframe can resume playback.
                    ReleaseDecoderLocked();
                    ReleaseVideoProcessorLocked();
                    _decoderNeedsKeyframe = true;
                    needsKeyframe = IsKeyframeRequestDueLocked();
                }
            }
        }

        if (needsKeyframe)
        {
            // A reset decoder cannot decode P-frames; ask the iPhone for a keyframe immediately
            // instead of waiting for the stall watchdog, which froze the mirror for seconds.
            try { KeyframeNeeded?.Invoke(); } catch { }
        }

        if (notifySize.HasValue)
        {
            FrameSizeChanged?.Invoke(this, notifySize.Value);
        }
        if (notifyExternalLock.HasValue)
        {
            ExternalLockStateChanged?.Invoke(notifyExternalLock.Value);
        }

        return presentedAny;
    }

    private bool DrainOutputFramesLocked(
        uint codedWidth,
        uint codedHeight,
        VideoCropRect crop,
        ref (uint Width, uint Height)? notifySize,
        ref bool? notifyExternalLock)
    {
        bool presentedAny = false;

        for (int iteration = 0; iteration < 16; iteration++)
        {
            if (_decoder is null)
            {
                break;
            }

            OutputDataBuffer outputBuffer = new()
            {
                StreamID = 0,
            };

            IMFSample? rentedSample = null;
            if (!_decoderProvidesSamples)
            {
                rentedSample = AllocateOutputSample(_decoderOutputBufSize > 0
                    ? (int)_decoderOutputBufSize
                    : (int)(codedWidth * codedHeight * 3 / 2));
                outputBuffer.Sample = rentedSample;
            }

            try
            {
                Result result = _decoder.ProcessOutput(
                    ProcessOutputFlags.None,
                    1,
                    ref outputBuffer,
                    out _);

                if (result == MfResultCode.TransformNeedMoreInput)
                {
                    break;
                }

                if (result == MfResultCode.TransformStreamChange)
                {
                    SelectNv12OutputTypeLocked(_decoder);
                    ReleaseVideoProcessorLocked();
                    continue;
                }

                if (result.Failure)
                {
                    break;
                }

                using IMFSample? decodedSample = outputBuffer.Sample ?? rentedSample;
                if (!ReferenceEquals(rentedSample, decodedSample))
                {
                    rentedSample?.Dispose();
                }
                rentedSample = null;
                if (decodedSample is null)
                {
                    break;
                }

                _framesDecoded++;
                if (RenderSampleLocked(decodedSample, codedWidth, codedHeight, crop, ref notifySize, ref notifyExternalLock))
                {
                    presentedAny = true;
                }
            }
            catch (SharpGenException ex) when (ex.ResultCode == MfResultCode.TransformNeedMoreInput)
            {
                break;
            }
            catch (SharpGenException ex) when (ex.ResultCode == MfResultCode.TransformStreamChange)
            {
                if (_decoder is not null)
                {
                    SelectNv12OutputTypeLocked(_decoder);
                }
                ReleaseVideoProcessorLocked();
            }
            finally
            {
                rentedSample?.Dispose();
                if (outputBuffer.Events is not null)
                {
                    outputBuffer.Events.Dispose();
                }
            }
        }

        return presentedAny;
    }

    private bool RenderSampleLocked(
        IMFSample sample,
        uint codedWidth,
        uint codedHeight,
        VideoCropRect crop,
        ref (uint Width, uint Height)? notifySize,
        ref bool? notifyExternalLock)
    {
        if (sample.BufferCount == 0)
        {
            return false;
        }

        using IMFMediaBuffer buffer = sample.GetBufferByIndex(0);

        ID3D11Texture2D? texture = null;
        bool disposeTextureAfter = false;
        uint subresourceIndex = 0;
        bool hasSwAnalysis = false;
        bool swIsBlack = false;
        byte swPeakY = 0;
        int swContentRight = 0;
        int swContentBottom = 0;
        long now = Environment.TickCount64;

        try
        {
            try
            {
                using var dxgiBuffer = buffer.QueryInterface<IMFDXGIBuffer>();
                nint texPtr = dxgiBuffer.GetResource(typeof(ID3D11Texture2D).GUID);
                texture = new ID3D11Texture2D(texPtr);
                disposeTextureAfter = true;
                subresourceIndex = dxgiBuffer.SubresourceIndex;
            }
            catch
            {
                if (_privacyBlurred && _activeWidth > 0 && _activeHeight > 0 && !_externalBlackScreenLocked)
                {
                    return false;
                }
                // Software MFT fallback: inspect CPU NV12 at most once per 1000 ms (or initial 6 edge-calibration frames).
                bool runSwProbe = IsLockProbeDueLocked(now) || _edgeConfirmFrames < 6;
                texture = UploadSoftwareNv12ToTextureLocked(
                    buffer,
                    codedWidth,
                    codedHeight,
                    crop,
                    runSwProbe,
                    out hasSwAnalysis,
                    out swIsBlack,
                    out swPeakY,
                    out swContentRight,
                    out swContentBottom);
                if (runSwProbe && hasSwAnalysis)
                {
                    _lastLockProbeTickMs = now;
                }
                disposeTextureAfter = false;
                subresourceIndex = 0;
            }

            if (texture is null)
            {
                return false;
            }

            Texture2DDescription texDesc = texture.Description;
            uint srcW = codedWidth > 0 ? Math.Min(codedWidth, texDesc.Width) : texDesc.Width;
            uint srcH = codedHeight > 0 ? Math.Min(codedHeight, texDesc.Height) : texDesc.Height;

            int activeLeft = Math.Clamp(crop.Left, 0, (int)srcW - 2);
            int activeTop = Math.Clamp(crop.Top, 0, (int)srcH - 2);
            int baseRight = Math.Clamp((int)srcW - crop.Right, activeLeft + 2, (int)srcW);
            int baseBottom = Math.Clamp((int)srcH - crop.Bottom, activeTop + 2, (int)srcH);
            uint baseW = (uint)(baseRight - activeLeft);
            uint baseH = (uint)(baseBottom - activeTop);
            if (_edgeBaseWidth != baseW || _edgeBaseHeight != baseH)
            {
                _edgeBaseWidth = baseW;
                _edgeBaseHeight = baseH;
                _observedMaxRight = 0;
                _observedMaxBottom = 0;
                _autoTrimRight = 0;
                _autoTrimBottom = 0;
                _edgeConfirmFrames = 0;
                _edgeScanCounter = 0;
            }

            // On Software MFT, we already inspected CPU NV12 directly without GPU copies.
            if (hasSwAnalysis)
            {
                if (!swIsBlack && swPeakY >= 45)
                {
                    UpdateTrailingEdgePaddingLocked(baseW, baseH, swContentRight - activeLeft, swContentBottom - activeTop);
                }
                EvaluateBlackScreenStateLocked(swIsBlack, now, out bool? swLockChange);
                if (swLockChange.HasValue)
                {
                    notifyExternalLock = swLockChange;
                }
                if (swIsBlack)
                {
                    uint swEffW = (uint)Math.Max(2, (int)baseW - (int)_autoTrimRight);
                    uint swEffH = (uint)Math.Max(2, (int)baseH - (int)_autoTrimBottom);
                    if (_manualRotationDegrees is 90 or 270) (swEffW, swEffH) = (swEffH, swEffW);
                    if (_activeWidth == 0 || _activeHeight == 0)
                    {
                        _activeWidth = (uint)Math.Max(2, (int)baseW - (int)_autoTrimRight);
                        _activeHeight = (uint)Math.Max(2, (int)baseH - (int)_autoTrimBottom);
                        notifySize = (swEffW, swEffH);
                    }
                    return false;
                }
            }
            else if (_lumaProbePendingRead && now - _lumaProbePendingTickMs >= 32)
            {
                var prevStg = _lumaProbeStaging[_lumaProbeLastWrittenIdx];
                _lumaProbePendingRead = false;
                if (prevStg is not null && TryReadBgraProbeIsBlackLocked(prevStg, ProbeW, ProbeH, out bool prevIsBlack, out _))
                {
                    if (!prevIsBlack && _lastRenderedTexture is not null)
                    {
                        PromoteLastRenderedToNonBlackLocked();
                    }
                    EvaluateBlackScreenStateLocked(prevIsBlack, _lumaProbePendingTickMs, out bool? hwLockChange);
                    if (hwLockChange.HasValue)
                    {
                        notifyExternalLock = hwLockChange;
                    }
                }
            }

            if (!hasSwAnalysis &&
                !_privacyBlurred &&
                _videoDevice is not null &&
                _videoContext is not null &&
                _consecutiveBlackFrames == 0 &&
                ShouldRunTrailingEdgeScanLocked())
            {
                if (ProbeHwTrailingEdgePaddingLocked(
                        texture,
                        subresourceIndex,
                        activeLeft,
                        activeTop,
                        baseRight,
                        baseBottom,
                        out int hwContentRelRight,
                        out int hwContentRelBottom))
                {
                    UpdateTrailingEdgePaddingLocked(baseW, baseH, hwContentRelRight, hwContentRelBottom);
                }
            }

            int activeRight = Math.Clamp(baseRight - (int)_autoTrimRight, activeLeft + 2, baseRight);
            int activeBottom = Math.Clamp(baseBottom - (int)_autoTrimBottom, activeTop + 2, baseBottom);

            uint displayW = (uint)(activeRight - activeLeft);
            uint displayH = (uint)(activeBottom - activeTop);
            (uint effW, uint effH) = _manualRotationDegrees is 90 or 270
                ? (displayH, displayW)
                : (displayW, displayH);
            if (displayW != _activeWidth || displayH != _activeHeight)
            {
                _activeWidth = displayW;
                _activeHeight = displayH;
                notifySize = (effW, effH);
            }

            if (_privacyBlurred || _swapChain is null || _videoDevice is null || _videoContext is null)
            {
                // Queue at most 1 HW probe per second when privacy-blurred to detect manual unlock on iPhone.
                if (!hasSwAnalysis && _privacyBlurred && _framesDecoded > 0 && !_lumaProbePendingRead && IsLockProbeDueLocked(now) &&
                    _swapChain is not null && _videoDevice is not null && _videoContext is not null)
                {
                    _lastLockProbeTickMs = now;
                    QueueHwBlackProbeFromNv12Locked(texture, subresourceIndex, activeLeft, activeTop, activeRight, activeBottom, now);
                }
                return false;
            }

            EnsureVideoProcessorLocked(texDesc.Width, texDesc.Height, _panelWidth, _panelHeight);
            if (_videoProcessor is null || _vpEnumerator is null || _outputView is null)
            {
                return false;
            }

            var inViewDesc = new VideoProcessorInputViewDescription
            {
                FourCC = 0,
                ViewDimension = VideoProcessorInputViewDimension.Texture2D,
                Texture2D = new Texture2DVideoProcessorInputView
                {
                    MipSlice = 0,
                    ArraySlice = subresourceIndex,
                },
            };

            nint textureNative = texture.NativePointer;
            if (_cachedInputView is null ||
                _cachedInputViewTexture != textureNative ||
                _cachedInputViewSubresource != subresourceIndex)
            {
                _videoDevice.CreateVideoProcessorInputView(texture, _vpEnumerator, inViewDesc, out ID3D11VideoProcessorInputView newInputView);
                _cachedInputView?.Dispose();
                _cachedInputView = newInputView;
                _cachedInputViewTexture = textureNative;
                _cachedInputViewSubresource = subresourceIndex;
            }
            ID3D11VideoProcessorInputView inputView = _cachedInputView;
            RawRect dstRect = ComputeAspectFitRect(effW, effH, _panelWidth, _panelHeight);
            {
                var srcRect = new RawRect(activeLeft, activeTop, activeRight, activeBottom);
                var targetRect = new RawRect(0, 0, (int)_panelWidth, (int)_panelHeight);

                if (!_vpStreamStateValid ||
                    _vpSrcL != srcRect.Left || _vpSrcT != srcRect.Top || _vpSrcR != srcRect.Right || _vpSrcB != srcRect.Bottom ||
                    _vpDstL != dstRect.Left || _vpDstT != dstRect.Top || _vpDstR != dstRect.Right || _vpDstB != dstRect.Bottom ||
                    _vpRotationDegrees != _manualRotationDegrees)
                {
                    _vpSrcL = srcRect.Left; _vpSrcT = srcRect.Top; _vpSrcR = srcRect.Right; _vpSrcB = srcRect.Bottom;
                    _vpDstL = dstRect.Left; _vpDstT = dstRect.Top; _vpDstR = dstRect.Right; _vpDstB = dstRect.Bottom;

                    var vpRot = _manualRotationDegrees switch
                    {
                        90 => Vortice.Direct3D11.VideoProcessorRotation.Rotation90,
                        180 => Vortice.Direct3D11.VideoProcessorRotation.Rotation180,
                        270 => Vortice.Direct3D11.VideoProcessorRotation.Rotation270,
                        _ => Vortice.Direct3D11.VideoProcessorRotation.Identity
                    };
                    try
                    {
                        _videoContext.VideoProcessorSetStreamRotation(_videoProcessor, 0, vpRot != Vortice.Direct3D11.VideoProcessorRotation.Identity, vpRot);
                    }
                    catch
                    {
                    }

                    _videoContext.VideoProcessorSetStreamFrameFormat(_videoProcessor, 0, VideoFrameFormat.Progressive);
                    _videoContext.VideoProcessorSetStreamColorSpace(_videoProcessor, 0, new VideoProcessorColorSpace
                    {
                        Usage = 0u,
                        RGB_Range = 0u,
                        YCbCr_Matrix = 1u,     // BT.709 (VideoToolbox iOS default for >= 720p)
                        YCbCr_xvYCC = 0u,
                        Nominal_Range = 1u,    // Studio 16..235
                    });
                    _videoContext.VideoProcessorSetOutputColorSpace(_videoProcessor, new VideoProcessorColorSpace
                    {
                        Usage = 0u,
                        RGB_Range = 0u,        // Full 0..255 sRGB backbuffer
                        YCbCr_Matrix = 1u,
                        YCbCr_xvYCC = 0u,
                        Nominal_Range = 2u,
                    });
                    _videoContext.VideoProcessorSetStreamSourceRect(_videoProcessor, 0, true, srcRect);
                    _videoContext.VideoProcessorSetStreamDestRect(_videoProcessor, 0, true, dstRect);
                    _videoContext.VideoProcessorSetOutputTargetRect(_videoProcessor, true, targetRect);
                    _vpRotationDegrees = _manualRotationDegrees;
                    _vpStreamStateValid = true;
                }

                var stream = new VideoProcessorStream
                {
                    Enable = true,
                    OutputIndex = 0,
                    InputFrameOrField = 0,
                    PastFrames = 0,
                    FutureFrames = 0,
                    InputSurface = inputView,
                };

                VideoProcessorStream[] streams = [stream];
                _videoContext.VideoProcessorBlt(_videoProcessor, _outputView, 0, 1, streams);
            }

            if (!hasSwAnalysis && !_lumaProbePendingRead && IsLockProbeDueLocked(now))
            {
                _lastLockProbeTickMs = now;
                using ID3D11Texture2D probeBack = _swapChain.GetBuffer<ID3D11Texture2D>(0);
                QueueHwBlackProbeFromBackbufferLocked(probeBack, dstRect, now);
            }

            // Avoid presenting a dark lock-transition repeat frame onto the visible swapchain once black frames started.
            if (!hasSwAnalysis && _consecutiveBlackFrames > 0)
            {
                return false;
            }

            // Snapshot the active backbuffer BEFORE Present() rotates the FlipSequential swapchain.
            EnsureLastRenderedTextureLocked(_panelWidth, _panelHeight);
            if (_lastRenderedTexture is not null && _context is not null)
            {
                using ID3D11Texture2D curBack = _swapChain.GetBuffer<ID3D11Texture2D>(0);
                _context.CopyResource(_lastRenderedTexture, curBack);
                if (hasSwAnalysis)
                {
                    PromoteLastRenderedToNonBlackLocked();
                }
            }

            Result present = _swapChain.Present(0, PresentFlags.None);
            if (present.Failure)
            {
                HandleDeviceLossLocked();
                return false;
            }
            _framesPresented++;
            return true;
        }
        finally
        {
            if (disposeTextureAfter)
            {
                texture?.Dispose();
            }
        }
    }

    private ID3D11Texture2D? UploadSoftwareNv12ToTextureLocked(
        IMFMediaBuffer buffer,
        uint width,
        uint height,
        VideoCropRect crop,
        bool runAnalysis,
        out bool analyzed,
        out bool isBlack,
        out byte peakY,
        out int contentRight,
        out int contentBottom)
    {
        analyzed = false;
        isBlack = false;
        peakY = 0;
        contentRight = (int)width;
        contentBottom = (int)height;

        if (_device is null || _context is null)
        {
            return null;
        }

        uint texW = Math.Max(width, 16u);
        uint texH = Math.Max(height, 16u);

        buffer.Lock(out nint srcPtr, out _, out int currentLen);
        int srcStride = _nv12Stride > 0 ? _nv12Stride : (int)texW;
        try
        {
            if (runAnalysis)
            {
                unsafe
                {
                    var lumaSpan = new ReadOnlySpan<byte>((void*)srcPtr, Math.Max(0, currentLen));
                    var analysis = AnalyzeNv12LumaSpan(
                        lumaSpan,
                        (int)texW,
                        (int)texH,
                        srcStride,
                        crop.Left,
                        crop.Top,
                        Math.Clamp((int)texW - crop.Right, 2, (int)texW),
                        Math.Clamp((int)texH - crop.Bottom, 2, (int)texH));
                    analyzed = analysis.Valid;
                    isBlack = analysis.IsUniformBlack;
                    peakY = analysis.PeakY;
                    contentRight = analysis.ContentRight;
                    contentBottom = analysis.ContentBottom;
                }

            }

            if (_cpuNv12Texture is null ||
                _cpuNv12Texture.Description.Width != texW ||
                _cpuNv12Texture.Description.Height != texH)
            {
                _cpuNv12Texture?.Dispose();
                var texDesc = new Texture2DDescription(
                    Format.NV12,
                    texW,
                    texH,
                    mipLevels: 1,
                    arraySize: 1,
                    bindFlags: BindFlags.Decoder,
                    usage: ResourceUsage.Dynamic,
                    cpuAccessFlags: CpuAccessFlags.Write,
                    sampleCount: 1,
                    sampleQuality: 0,
                    miscFlags: ResourceOptionFlags.None);
                try
                {
                    _cpuNv12Texture = _device.CreateTexture2D(texDesc);
                }
                catch
                {
                    texDesc.BindFlags = BindFlags.ShaderResource;
                    _cpuNv12Texture = _device.CreateTexture2D(texDesc);
                }
            }

            if (analyzed && isBlack)
            {
                return _cpuNv12Texture;
            }

            MappedSubresource mapped = _context.Map(_cpuNv12Texture, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
            try
            {
                int copyRowBytes = Math.Min((int)texW, Math.Min(srcStride, (int)mapped.RowPitch));
                int totalRows = (int)(texH + texH / 2);
                int maxSrcRows = currentLen / Math.Max(1, srcStride);
                int rowsToCopy = Math.Min(totalRows, maxSrcRows);

                unsafe
                {
                    byte* sBase = (byte*)srcPtr;
                    byte* dBase = (byte*)mapped.DataPointer;
                    for (int row = 0; row < rowsToCopy; row++)
                    {
                        Buffer.MemoryCopy(
                            sBase + (long)row * srcStride,
                            dBase + (long)row * mapped.RowPitch,
                            copyRowBytes,
                            copyRowBytes);
                    }
                }
            }
            finally
            {
                _context.Unmap(_cpuNv12Texture, 0);
            }
        }
        finally
        {
            buffer.Unlock();
        }

        return _cpuNv12Texture;
    }

    private void EnsureD3D11Initialized()
    {
        if (!_mfStarted)
        {
            MediaFactory.MFStartup(true);
            _mfStarted = true;
        }

        if (_device is not null)
        {
            return;
        }

        FeatureLevel[] levels =
        {
            FeatureLevel.Level_11_1,
            FeatureLevel.Level_11_0,
            FeatureLevel.Level_10_1,
        };
        // 11_1 is rejected outright on some drivers/older OS builds; retrying the identical list
        // fails again, so the fallback lists must drop 11_1.
        FeatureLevel[] legacyLevels =
        {
            FeatureLevel.Level_11_0,
            FeatureLevel.Level_10_1,
        };

        Result hr = D3D11.D3D11CreateDevice(
            nint.Zero,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            levels,
            out ID3D11Device? dev,
            out ID3D11DeviceContext? ctx);

        if (hr.Failure || dev is null || ctx is null)
        {
            // Fallback without VideoSupport (e.g., WARP virtualized environments)
            D3D11.D3D11CreateDevice(
                nint.Zero,
                DriverType.Hardware,
                DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
                legacyLevels,
                out dev,
                out ctx);
        }

        if (dev is null || ctx is null)
        {
            // Last resort: the software rasterizer, so a broken GPU driver degrades instead of
            // leaving the mirror window permanently black.
            D3D11.D3D11CreateDevice(
                nint.Zero,
                DriverType.Warp,
                DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
                legacyLevels,
                out dev,
                out ctx);
        }

        _device = dev ?? throw new InvalidOperationException("Failed to create Direct3D 11 device.");
        _context = ctx ?? throw new InvalidOperationException("Failed to obtain Direct3D 11 context.");

        try
        {
            _multithread = _device.QueryInterface<ID3D11Multithread>();
            _multithread.SetMultithreadProtected(true);
        }
        catch
        {
            // Optional on very old feature levels.
        }

        try
        {
            _videoDevice = _device.QueryInterface<ID3D11VideoDevice>();
            _videoContext = _context.QueryInterface<ID3D11VideoContext>();
        }
        catch
        {
            _videoDevice = null;
            _videoContext = null;
        }

        IMFDXGIDeviceManager manager = MediaFactory.MFCreateDXGIDeviceManager();
        manager.ResetDevice(_device);
        _dxgiManager = manager;
    }

    private void CreateSwapChainLocked()
    {
        using IDXGIDevice dxgiDevice = _device!.QueryInterface<IDXGIDevice>();
        using IDXGIAdapter adapter = dxgiDevice.GetAdapter();
        using IDXGIFactory2 factory = adapter.GetParent<IDXGIFactory2>();

        var desc = new SwapChainDescription1(
            width: _panelWidth,
            height: _panelHeight,
            format: Format.B8G8R8A8_UNorm,
            stereo: false,
            bufferUsage: Usage.RenderTargetOutput,
            bufferCount: 2,
            scaling: Scaling.Stretch,
            swapEffect: SwapEffect.FlipSequential,
            alphaMode: AlphaMode.Ignore,
            flags: SwapChainFlags.None)
        {
            SampleDescription = new SampleDescription(1, 0),
        };

        _swapChain = factory.CreateSwapChainForComposition(_device, desc, null);
        // Sub-frame presentation latency: keep at most one queued frame on the swapchain and
        // the DXGI device instead of the default 3-frame queue (~50 ms at 60 fps).
        try
        {
            using IDXGISwapChain2 sc2 = _swapChain.QueryInterface<IDXGISwapChain2>();
            sc2.MaximumFrameLatency = 1;
        }
        catch
        {
            // IDXGISwapChain2 unavailable on very old runtimes.
        }
        try
        {
            using IDXGIDevice1 dev1 = _device.QueryInterface<IDXGIDevice1>();
            dev1.MaximumFrameLatency = 1;
        }
        catch
        {
        }
        ApplyDpiTransformLocked();
    }

    /// <summary>
    /// Drops every device-dependent object after a driver reset (device removed, Present or
    /// ResizeBuffers failure) so the next frame rebuilds the pipeline instead of presenting into
    /// a dead swapchain and freezing the mirror forever.
    /// </summary>
    private void HandleDeviceLossLocked()
    {
        ReleaseDecoderLocked();
        ReleaseVideoProcessorLocked();

        _blurredTinyTexture?.Dispose();
        _blurredTinyTexture = null;
        _lumaProbeRt?.Dispose();
        _lumaProbeRt = null;
        for (int i = 0; i < _lumaProbeStaging.Length; i++)
        {
            _lumaProbeStaging[i]?.Dispose();
            _lumaProbeStaging[i] = null;
        }
        _lumaProbeEnum?.Dispose();
        _lumaProbeEnum = null;
        _lumaProbeVp?.Dispose();
        _lumaProbeVp = null;
        _lumaProbePendingRead = false;
        _edgeRightRt?.Dispose();
        _edgeRightRt = null;
        _edgeRightStaging?.Dispose();
        _edgeRightStaging = null;
        _edgeBottomRt?.Dispose();
        _edgeBottomRt = null;
        _edgeBottomStaging?.Dispose();
        _edgeBottomStaging = null;
        _cpuNv12Texture?.Dispose();
        _cpuNv12Texture = null;
        _lastRenderedTexture?.Dispose();
        _lastRenderedTexture = null;
        _lastNonBlackTexture?.Dispose();
        _lastNonBlackTexture = null;
        _captureStagingTexture?.Dispose();
        _captureStagingTexture = null;

        _swapChain?.Dispose();
        _swapChain = null;
        _dxgiManager?.Dispose();
        _dxgiManager = null;
        _videoContext?.Dispose();
        _videoContext = null;
        _videoDevice?.Dispose();
        _videoDevice = null;
        _multithread?.Dispose();
        _multithread = null;
        _context?.Dispose();
        _context = null;
        _device?.Dispose();
        _device = null;
        _framesPresented = 0;
        _consecutiveBlackFrames = 0;

        try
        {
            EnsureD3D11Initialized();
            if (_panelIUnknown != nint.Zero)
            {
                CreateSwapChainLocked();
                if (_swapChain is not null)
                {
                    BindOrSchedulePanelBindLocked(_swapChain);
                }
            }
        }
        catch
        {
            // Failed rebuild: drop device state so a later AttachPanel/SubmitFrame can retry
            // instead of leaving a non-null device with a null swapchain (permanent black).
            _swapChain?.Dispose();
            _swapChain = null;
            _dxgiManager?.Dispose();
            _dxgiManager = null;
            _videoContext?.Dispose();
            _videoContext = null;
            _videoDevice?.Dispose();
            _videoDevice = null;
            _multithread?.Dispose();
            _multithread = null;
            _context?.Dispose();
            _context = null;
            _device?.Dispose();
            _device = null;
        }
    }

    private void BindOrSchedulePanelBindLocked(IDXGISwapChain1 swapChain)
    {
        nint panel = _panelIUnknown;
        if (panel == nint.Zero)
        {
            return;
        }
        if (_uiContext is null || ReferenceEquals(SynchronizationContext.Current, _uiContext))
        {
            BindSwapChainToPanel(panel, swapChain);
            return;
        }
        // BindSwapChainToPanel touches the XAML visual tree and must run on the UI thread;
        // posting avoids deadlocking the UI thread if it is waiting on _sync.
        _uiContext.Post(_ =>
        {
            lock (_sync)
            {
                if (_disposed || !ReferenceEquals(_swapChain, swapChain) || _panelIUnknown == nint.Zero)
                {
                    return;
                }
                try { BindSwapChainToPanel(_panelIUnknown, swapChain); } catch { }
            }
        }, null);
    }

    private void EnsureVideoProcessorLocked(uint inputWidth, uint inputHeight, uint outputWidth, uint outputHeight)
    {
        if (_videoDevice is null || _swapChain is null)
        {
            return;
        }

        if (_videoProcessor is not null &&
            _vpEnumerator is not null &&
            _vpInputWidth == inputWidth &&
            _vpInputHeight == inputHeight &&
            _vpOutputWidth == outputWidth &&
            _vpOutputHeight == outputHeight &&
            _outputView is not null)
        {
            return;
        }

        ReleaseVideoProcessorLocked();

        var contentDesc = new VideoProcessorContentDescription
        {
            InputFrameFormat = VideoFrameFormat.Progressive,
            InputFrameRate = new Rational(60, 1),
            InputWidth = inputWidth,
            InputHeight = inputHeight,
            OutputFrameRate = new Rational(60, 1),
            OutputWidth = outputWidth,
            OutputHeight = outputHeight,
            Usage = VideoUsage.OptimalSpeed,
        };

        _videoDevice.CreateVideoProcessorEnumerator(ref contentDesc, out ID3D11VideoProcessorEnumerator enumerator);
        try
        {
            _videoDevice.CreateVideoProcessor(enumerator, 0, out ID3D11VideoProcessor processor);
            try
            {
                using ID3D11Texture2D backBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
                var outViewDesc = new VideoProcessorOutputViewDescription
                {
                    ViewDimension = VideoProcessorOutputViewDimension.Texture2D,
                    Texture2D = new Texture2DVideoProcessorOutputView { MipSlice = 0 },
                };
                _videoDevice.CreateVideoProcessorOutputView(backBuffer, enumerator, outViewDesc, out ID3D11VideoProcessorOutputView outView);
                _vpEnumerator = enumerator;
                _videoProcessor = processor;
                _outputView = outView;
                _vpInputWidth = inputWidth;
                _vpInputHeight = inputHeight;
                _vpOutputWidth = outputWidth;
                _vpOutputHeight = outputHeight;
            }
            catch
            {
                processor.Dispose();
                throw;
            }
        }
        catch
        {
            enumerator.Dispose();
            throw;
        }
    }

    private bool ConfigureDecoderLocked(bool isHevc, uint width, uint height)
    {
        ReleaseDecoderLocked();

        Guid inputSubtype = isHevc ? FormatHevc : FormatH264;
        var inputFilter = new RegisterTypeInfo
        {
            GuidMajorType = MediaTypeGuids.Video,
            GuidSubtype = inputSubtype,
        };

        // Try Hardware DXVA2/D3D11 decoder first, then synchronous/software fallback.
        IMFTransform? activated = TryActivateDecoder(
            inputFilter,
            EnumFlag.EnumFlagHardware | EnumFlag.EnumFlagSortandfilter,
            out bool isHw);

        activated ??= TryActivateDecoder(
            inputFilter,
            EnumFlag.EnumFlagSyncmft | EnumFlag.EnumFlagAsyncmft | EnumFlag.EnumFlagLocalmft | EnumFlag.EnumFlagSortandfilter,
            out isHw);

        if (activated is null)
        {
            return false;
        }

        try
        {
            try
            {
                using IMFAttributes attrs = activated.Attributes;
                if (TryGetUInt32(attrs, TransformAttributeKeys.TransformAsync, out uint isAsync) && isAsync != 0)
                {
                    attrs.Set(TransformAttributeKeys.TransformAsyncUnlock, 1u);
                }

                bool d3dAware =
                    (TryGetUInt32(attrs, TransformAttributeKeys.D3D11Aware, out uint d11) && d11 != 0) ||
                    (TryGetUInt32(attrs, TransformAttributeKeys.D3DAware, out uint d9) && d9 != 0);

                if (d3dAware && _dxgiManager is not null)
                {
                    activated.ProcessMessage(TMessageType.MessageSetD3DManager, (nuint)_dxgiManager.NativePointer);
                    isHw = true;
                }
                else
                {
                    isHw = false;
                }
            }
            catch
            {
                isHw = false;
            }

            using IMFMediaType inputType = MediaFactory.MFCreateMediaType();
            inputType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            inputType.Set(MediaTypeAttributeKeys.Subtype, inputSubtype);
            inputType.Set(MediaTypeAttributeKeys.InterlaceMode, 2u); // MFVideoInterlace_Progressive
            inputType.Set(MediaTypeAttributeKeys.FrameSize, ((ulong)width << 32) | height);
            inputType.Set(MediaTypeAttributeKeys.FrameRate, (60UL << 32) | 1UL);
            activated.SetInputType(0, inputType, 0);

            // Stride fallback in SelectNv12OutputTypeLocked derives from decoder width.
            _decoderWidth = width;
            if (!SelectNv12OutputTypeLocked(activated))
            {
                activated.Dispose();
                _decoderWidth = 0;
                return false;
            }

            activated.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, nuint.Zero);
            activated.ProcessMessage(TMessageType.MessageNotifyStartOfStream, nuint.Zero);

            OutputStreamInfo outInfo = activated.GetOutputStreamInfo(0);
            _decoderProvidesSamples =
                (outInfo.Flags & (int)OutputStreamInfoFlags.OutputStreamProvidesSamples) != 0 ||
                (outInfo.Flags & (int)OutputStreamInfoFlags.OutputStreamCanProvideSamples) != 0;
            _decoderOutputBufSize = (uint)Math.Max(0, outInfo.Size);

            _decoder = activated;
            _decoderIsHevc = isHevc;
            _decoderIsHardware = isHw;
            _decoderWidth = width;
            _decoderHeight = height;
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[D3D11VideoPresenter] Decoder setup failed ({(isHevc ? "HEVC" : "H264")}): {ex.Message}");
            activated.Dispose();
            return false;
        }
    }

    private bool SelectNv12OutputTypeLocked(IMFTransform decoder)
    {
        for (int index = 0; index < 32; index++)
        {
            IMFMediaType? candidate = null;
            try
            {
                candidate = decoder.GetOutputAvailableType(0, index);
            }
            catch (SharpGenException ex) when (ex.ResultCode == MfResultCode.NoMoreTypes)
            {
                break;
            }

            if (candidate is null)
            {
                break;
            }

            using (candidate)
            {
                if (candidate.GetGUID(MediaTypeAttributeKeys.Subtype) == FormatNv12)
                {
                    decoder.SetOutputType(0, candidate, 0);
                    _nv12Stride = TryGetUInt32(candidate, MediaTypeAttributeKeys.DefaultStride, out uint stride)
                        ? (int)stride
                        : (int)_decoderWidth;
                    return true;
                }
            }
        }

        return false;
    }

    private static IMFTransform? TryActivateDecoder(RegisterTypeInfo inputType, EnumFlag flags, out bool hardware)
    {
        hardware = (flags & EnumFlag.EnumFlagHardware) != 0;
        nint activateArray = nint.Zero;
        uint count = 0;
        try
        {
            MediaFactory.MFTEnumEx(
                TransformCategoryGuids.VideoDecoder,
                (uint)flags,
                inputType,
                null,
                out activateArray,
                out count);

            if (activateArray == nint.Zero || count == 0)
            {
                return null;
            }

            IMFTransform? chosen = null;
            for (int i = 0; i < count; i++)
            {
                nint ptr = Marshal.ReadIntPtr(activateArray, i * nint.Size);
                if (ptr == nint.Zero)
                {
                    continue;
                }

                using var activate = new IMFActivate(ptr);
                if (chosen is not null)
                {
                    continue;
                }

                try
                {
                    if (activate.ActivateObject(typeof(IMFTransform).GUID, out IMFTransform? mft).Success &&
                        mft is not null)
                    {
                        chosen = mft;
                    }
                }
                catch
                {
                    // Skip broken/disabled MFT and try next enumerated candidate.
                }
            }

            return chosen;
        }
        finally
        {
            if (activateArray != nint.Zero)
            {
                Marshal.FreeCoTaskMem(activateArray);
            }
        }
    }

    private static IMFSample CreateInputSample(byte[] annexBData, long sampleTimeHns)
    {
        IMFSample sample = MediaFactory.MFCreateSample();
        try
        {
            using IMFMediaBuffer buffer = MediaFactory.MFCreateMemoryBuffer(annexBData.Length);
            buffer.Lock(out nint dstPtr, out _, out _);
            try
            {
                Marshal.Copy(annexBData, 0, dstPtr, annexBData.Length);
            }
            finally
            {
                buffer.Unlock();
            }

            buffer.CurrentLength = annexBData.Length;
            sample.AddBuffer(buffer);
            if (sampleTimeHns > 0)
            {
                sample.SampleTime = sampleTimeHns;
            }
            return sample;
        }
        catch
        {
            sample.Dispose();
            throw;
        }
    }

    private static IMFSample AllocateOutputSample(int byteSize)
    {
        IMFSample sample = MediaFactory.MFCreateSample();
        try
        {
            using IMFMediaBuffer buffer = MediaFactory.MFCreateMemoryBuffer(Math.Max(4096, byteSize));
            sample.AddBuffer(buffer);
            return sample;
        }
        catch
        {
            sample.Dispose();
            throw;
        }
    }

    private void ApplyDpiTransformLocked()
    {
        if (_swapChain is null)
        {
            return;
        }

        try
        {
            using IDXGISwapChain2 sc2 = _swapChain.QueryInterface<IDXGISwapChain2>();
            sc2.MatrixTransform = Matrix3x2.CreateScale(1.0f / _dpiScale, 1.0f / _dpiScale);
        }
        catch
        {
            // MatrixTransform only available on IDXGISwapChain2+ (Windows 8.1+).
        }
    }

    private static void BindSwapChainToPanel(nint swapChainPanelIUnknown, IDXGISwapChain1 swapChain)
    {
        Guid nativeGuid = typeof(ISwapChainPanelNative).GUID;
        int hr = Marshal.QueryInterface(swapChainPanelIUnknown, ref nativeGuid, out nint panelNativePtr);
        if (hr != 0 || panelNativePtr == nint.Zero)
        {
            throw new InvalidOperationException($"QueryInterface(ISwapChainPanelNative) failed: 0x{hr:X8}");
        }

        try
        {
            var panelNative = (ISwapChainPanelNative)Marshal.GetObjectForIUnknown(panelNativePtr);
            try
            {
                int setHr = panelNative.SetSwapChain(swapChain.NativePointer);
                if (setHr != 0)
                {
                    throw new InvalidOperationException($"ISwapChainPanelNative.SetSwapChain failed: 0x{setHr:X8}");
                }
            }
            finally
            {
                Marshal.ReleaseComObject(panelNative);
            }
        }
        finally
        {
            Marshal.Release(panelNativePtr);
        }
    }

    private static RawRect ComputeAspectFitRect(uint srcW, uint srcH, uint dstW, uint dstH)
    {
        if (srcW == 0 || srcH == 0 || dstW == 0 || dstH == 0)
        {
            return new RawRect(0, 0, (int)dstW, (int)dstH);
        }

        double srcAspect = (double)srcW / srcH;
        double dstAspect = (double)dstW / dstH;

        int fitW, fitH;
        if (srcAspect > dstAspect)
        {
            fitW = (int)dstW;
            fitH = Math.Max(1, (int)Math.Round(dstW / srcAspect));
        }
        else
        {
            fitH = (int)dstH;
            fitW = Math.Max(1, (int)Math.Round(dstH * srcAspect));
        }

        if (Math.Abs(fitW - (int)dstW) <= 2 && Math.Abs(fitH - (int)dstH) <= 2)
        {
            return new RawRect(0, 0, (int)dstW, (int)dstH);
        }

        int left = ((int)dstW - fitW) / 2;
        int top = ((int)dstH - fitH) / 2;
        return new RawRect(left, top, left + fitW, top + fitH);
    }

    private static bool TryGetUInt32(IMFAttributes attrs, Guid key, out uint value)
    {
        try
        {
            attrs.GetUInt32(key, out value);
            return true;
        }
        catch
        {
            value = 0;
            return false;
        }
    }

    private void ReleaseDecoderLocked()
    {
        if (_decoder is not null)
        {
            try
            {
                _decoder.ProcessMessage(TMessageType.MessageNotifyEndOfStream, nuint.Zero);
                _decoder.ProcessMessage(TMessageType.MessageNotifyEndStreaming, nuint.Zero);
            }
            catch
            {
                // Ignore teardown errors on broken MFTs.
            }

            _decoder.Dispose();
            _decoder = null;
        }

        _decoderIsHardware = false;
        _decoderProvidesSamples = false;
        _decoderOutputBufSize = 0;
        _decoderWidth = 0;
        _decoderHeight = 0;
        _nv12Stride = 0;
    }

    private void EnsureLastRenderedTextureLocked(uint width, uint height)
    {
        if (_device is null || width == 0 || height == 0)
        {
            return;
        }
        if (_lastRenderedTexture is not null && _lastRenderedWidth == width && _lastRenderedHeight == height)
        {
            return;
        }

        _lastRenderedTexture?.Dispose();
        _lastRenderedTexture = null;
        var desc = new Texture2DDescription(
            Format.B8G8R8A8_UNorm,
            width,
            height,
            mipLevels: 1,
            arraySize: 1,
            bindFlags: BindFlags.None,
            usage: ResourceUsage.Default,
            cpuAccessFlags: CpuAccessFlags.None,
            sampleCount: 1,
            sampleQuality: 0,
            miscFlags: ResourceOptionFlags.None);
        _lastRenderedTexture = _device.CreateTexture2D(desc);
        _lastRenderedWidth = width;
        _lastRenderedHeight = height;
    }

    private void EnsureCaptureStagingTextureLocked(uint width, uint height)
    {
        if (_device is null || width == 0 || height == 0)
        {
            return;
        }
        if (_captureStagingTexture is not null && _stagingWidth == width && _stagingHeight == height)
        {
            return;
        }

        _captureStagingTexture?.Dispose();
        _captureStagingTexture = null;
        var stagingDesc = new Texture2DDescription(
            Format.B8G8R8A8_UNorm,
            width,
            height,
            mipLevels: 1,
            arraySize: 1,
            bindFlags: BindFlags.None,
            usage: ResourceUsage.Staging,
            cpuAccessFlags: CpuAccessFlags.Read,
            sampleCount: 1,
            sampleQuality: 0,
            miscFlags: ResourceOptionFlags.None);
        _captureStagingTexture = _device.CreateTexture2D(stagingDesc);
        _stagingWidth = width;
        _stagingHeight = height;
    }

    private void ReleaseVideoProcessorLocked()
    {
        _outputView?.Dispose();
        _outputView = null;
        _cachedInputView?.Dispose();
        _cachedInputView = null;
        _cachedInputViewTexture = nint.Zero;
        _cachedInputViewSubresource = 0;
        _vpStreamStateValid = false;
        _videoProcessor?.Dispose();
        _videoProcessor = null;
        _vpEnumerator?.Dispose();
        _vpEnumerator = null;
        _vpInputWidth = 0;
        _vpInputHeight = 0;
        _vpOutputWidth = 0;
        _vpOutputHeight = 0;
        _lastRenderedTexture?.Dispose();
        _lastRenderedTexture = null;
        _lastRenderedWidth = 0;
        _lastRenderedHeight = 0;
        _captureStagingTexture?.Dispose();
        _captureStagingTexture = null;
        _stagingWidth = 0;
        _stagingHeight = 0;
        _lastNonBlackTexture?.Dispose();
        _lastNonBlackTexture = null;
        _lastNonBlackWidth = 0;
        _lastNonBlackHeight = 0;
        _lumaProbeVp?.Dispose();
        _lumaProbeVp = null;
        _lumaProbeEnum?.Dispose();
        _lumaProbeEnum = null;
        _lumaProbeInW = 0;
        _lumaProbeInH = 0;
        _lumaProbePendingRead = false;
    }

    private void CaptureBlurredSnapshotLocked()
    {
        var source = _lastNonBlackTexture ?? _lastRenderedTexture;
        if (source is null || _device is null || _context is null || _videoDevice is null || _videoContext is null)
        {
            return;
        }

        _blurredTinyTexture?.Dispose();
        _blurredTinyTexture = CreateDownsampledBlurTexture(_device, _context, _videoDevice, _videoContext, source);
    }

    private void RenderBlurredSwapChainLocked()
    {
        if (_swapChain is null || _device is null || _context is null)
        {
            return;
        }

        try
        {
            using ID3D11Texture2D backBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
            if (_blurredTinyTexture is not null &&
                _videoDevice is not null &&
                _videoContext is not null &&
                BlitBgraTextureScaled(_device, _videoDevice, _videoContext, _blurredTinyTexture, backBuffer))
            {
                _swapChain.Present(0, PresentFlags.None);
                return;
            }

            using ID3D11RenderTargetView rtv = _device.CreateRenderTargetView(backBuffer);
            _context.ClearRenderTargetView(rtv, new Vortice.Mathematics.Color4(0.055f, 0.067f, 0.090f, 1.0f));
            _swapChain.Present(0, PresentFlags.None);
        }
        catch
        {
        }
    }

    internal static ID3D11Texture2D? CreateDownsampledBlurTexture(
        ID3D11Device device,
        ID3D11DeviceContext context,
        ID3D11VideoDevice videoDevice,
        ID3D11VideoContext videoContext,
        ID3D11Texture2D source,
        uint tinyWidth = 48,
        uint tinyHeight = 96)
    {
        var srcDesc = source.Description;
        uint tw = Math.Clamp(tinyWidth, 8u, Math.Max(8u, srcDesc.Width));
        uint th = Math.Clamp(tinyHeight, 8u, Math.Max(8u, srcDesc.Height));
        var tinyDesc = new Texture2DDescription(
            Format.B8G8R8A8_UNorm,
            tw,
            th,
            mipLevels: 1,
            arraySize: 1,
            bindFlags: BindFlags.RenderTarget | BindFlags.ShaderResource,
            usage: ResourceUsage.Default,
            cpuAccessFlags: CpuAccessFlags.None,
            sampleCount: 1,
            sampleQuality: 0,
            miscFlags: ResourceOptionFlags.None);

        using ID3D11Texture2D rawTiny = device.CreateTexture2D(tinyDesc);
        if (!BlitBgraTextureScaled(device, videoDevice, videoContext, source, rawTiny))
        {
            return null;
        }

        var stagingDesc = new Texture2DDescription(
            Format.B8G8R8A8_UNorm,
            tw,
            th,
            mipLevels: 1,
            arraySize: 1,
            bindFlags: BindFlags.None,
            usage: ResourceUsage.Staging,
            cpuAccessFlags: CpuAccessFlags.Read,
            sampleCount: 1,
            sampleQuality: 0,
            miscFlags: ResourceOptionFlags.None);

        byte[] bgra = new byte[(int)tw * (int)th * 4];
        using (ID3D11Texture2D staging = device.CreateTexture2D(stagingDesc))
        {
            context.CopyResource(staging, rawTiny);
            MappedSubresource mapped = context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                unsafe
                {
                    byte* src = (byte*)mapped.DataPointer;
                    fixed (byte* dst = bgra)
                    {
                        int rowBytes = (int)tw * 4;
                        for (int r = 0; r < (int)th; r++)
                        {
                            Buffer.MemoryCopy(src + (long)r * mapped.RowPitch, dst + (long)r * rowBytes, rowBytes, rowBytes);
                        }
                    }
                }
            }
            finally
            {
                context.Unmap(staging, 0);
            }
        }

        // 3-pass separable box blur approximates true Gaussian blur on any GPU scaler driver.
        int radius = Math.Max(2, (int)Math.Min(tw, th) / 7);
        ApplySeparableBoxBlurBgra(bgra, (int)tw, (int)th, radius, passes: 3);

        unsafe
        {
            fixed (byte* pBlurred = bgra)
            {
                return device.CreateTexture2D(tinyDesc, [new SubresourceData((nint)pBlurred, tw * 4)]);
            }
        }
    }

    internal static void ApplySeparableBoxBlurBgra(byte[] bgra, int width, int height, int radius, int passes = 3)
    {
        if (width <= 1 || height <= 1 || radius <= 0)
        {
            return;
        }

        byte[] temp = new byte[bgra.Length];
        int window = radius * 2 + 1;
        for (int pass = 0; pass < passes; pass++)
        {
            // Horizontal pass -> temp
            for (int y = 0; y < height; y++)
            {
                int rowBase = y * width * 4;
                for (int x = 0; x < width; x++)
                {
                    int sumB = 0, sumG = 0, sumR = 0;
                    for (int dx = -radius; dx <= radius; dx++)
                    {
                        int sx = Math.Clamp(x + dx, 0, width - 1);
                        int p = rowBase + sx * 4;
                        sumB += bgra[p];
                        sumG += bgra[p + 1];
                        sumR += bgra[p + 2];
                    }
                    int d = rowBase + x * 4;
                    temp[d] = (byte)(sumB / window);
                    temp[d + 1] = (byte)(sumG / window);
                    temp[d + 2] = (byte)(sumR / window);
                    temp[d + 3] = 255;
                }
            }

            // Vertical pass -> bgra
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int sumB = 0, sumG = 0, sumR = 0;
                    for (int dy = -radius; dy <= radius; dy++)
                    {
                        int sy = Math.Clamp(y + dy, 0, height - 1);
                        int p = (sy * width + x) * 4;
                        sumB += temp[p];
                        sumG += temp[p + 1];
                        sumR += temp[p + 2];
                    }
                    int d = (y * width + x) * 4;
                    bgra[d] = (byte)(sumB / window);
                    bgra[d + 1] = (byte)(sumG / window);
                    bgra[d + 2] = (byte)(sumR / window);
                    bgra[d + 3] = 255;
                }
            }
        }
    }

    internal static bool BlitBgraTextureScaled(
        ID3D11Device device,
        ID3D11VideoDevice videoDevice,
        ID3D11VideoContext videoContext,
        ID3D11Texture2D source,
        ID3D11Texture2D destination,
        RawRect? customSourceRect = null)
    {
        try
        {
            var sDesc = source.Description;
            var dDesc = destination.Description;
            var content = new VideoProcessorContentDescription
            {
                InputFrameFormat = VideoFrameFormat.Progressive,
                InputWidth = Math.Max(8u, sDesc.Width),
                InputHeight = Math.Max(8u, sDesc.Height),
                OutputWidth = Math.Max(8u, dDesc.Width),
                OutputHeight = Math.Max(8u, dDesc.Height),
                Usage = VideoUsage.PlaybackNormal,
            };

            videoDevice.CreateVideoProcessorEnumerator(content, out ID3D11VideoProcessorEnumerator vpEnum);
            using (vpEnum)
            {
                videoDevice.CreateVideoProcessor(vpEnum, 0, out ID3D11VideoProcessor vp);
                using (vp)
                {
                    var inDesc = new VideoProcessorInputViewDescription
                    {
                        FourCC = 0,
                        ViewDimension = VideoProcessorInputViewDimension.Texture2D,
                        Texture2D = new Texture2DVideoProcessorInputView { MipSlice = 0, ArraySlice = 0 },
                    };
                    var outDesc = new VideoProcessorOutputViewDescription
                    {
                        ViewDimension = VideoProcessorOutputViewDimension.Texture2D,
                    };
                    videoDevice.CreateVideoProcessorInputView(source, vpEnum, inDesc, out ID3D11VideoProcessorInputView inView);
                    using (inView)
                    {
                        videoDevice.CreateVideoProcessorOutputView(destination, vpEnum, outDesc, out ID3D11VideoProcessorOutputView outView);
                        using (outView)
                        {
                            var srcRect = customSourceRect ?? new RawRect(0, 0, (int)sDesc.Width, (int)sDesc.Height);
                            var dstRect = new RawRect(0, 0, (int)dDesc.Width, (int)dDesc.Height);
                            videoContext.VideoProcessorSetStreamFrameFormat(vp, 0, VideoFrameFormat.Progressive);
                            videoContext.VideoProcessorSetStreamColorSpace(vp, 0, new VideoProcessorColorSpace { Nominal_Range = 2u });
                            videoContext.VideoProcessorSetOutputColorSpace(vp, new VideoProcessorColorSpace { Nominal_Range = 2u });
                            videoContext.VideoProcessorSetStreamSourceRect(vp, 0, true, srcRect);
                            videoContext.VideoProcessorSetStreamDestRect(vp, 0, true, dstRect);
                            videoContext.VideoProcessorSetOutputTargetRect(vp, true, dstRect);

                            var stream = new VideoProcessorStream { Enable = true, InputSurface = inView };
                            videoContext.VideoProcessorBlt(vp, outView, 0, 1, new[] { stream });
                            return true;
                        }
                    }
                }
            }
        }
        catch
        {
            return false;
        }
    }

    private const uint ProbeW = 64;
    private const uint ProbeH = 128;
    private const int MaxAutoTrimRightPx = 48;
    private const int MaxAutoTrimBottomPx = 64;

    internal readonly record struct Nv12FrameAnalysis(
        bool Valid,
        bool IsUniformBlack,
        byte PeakY,
        int ContentRight,
        int ContentBottom);

    internal static Nv12FrameAnalysis AnalyzeNv12LumaSpan(
        ReadOnlySpan<byte> nv12,
        int texWidth,
        int texHeight,
        int stride,
        int activeLeft,
        int activeTop,
        int activeRight,
        int activeBottom)
    {
        if (stride <= 0 || activeRight - activeLeft < 16 || activeBottom - activeTop < 16)
        {
            return default;
        }
        long required = (long)(activeBottom - 1) * stride + activeRight;
        if (nv12.Length < required)
        {
            return default;
        }

        int w = activeRight - activeLeft;
        int h = activeBottom - activeTop;
        byte peakY = 0;
        long sumY = 0;
        int brightSamples = 0;
        int totalSparseSamples = 0;
        int vecLen = Vector<byte>.Count;
        var vecMax = Vector<byte>.Zero;
        int stepY = h > 600 ? 2 : 1;

        for (int y = activeTop; y < activeBottom; y += stepY)
        {
            var rowSpan = nv12.Slice(y * stride + activeLeft, w);
            int x = 0;
            if (Vector.IsHardwareAccelerated && w >= vecLen)
            {
                for (; x <= w - vecLen; x += vecLen)
                {
                    var v = new Vector<byte>(rowSpan.Slice(x, vecLen));
                    vecMax = Vector.Max(vecMax, v);
                }
            }
            for (; x < w; x++)
            {
                if (rowSpan[x] > peakY) peakY = rowSpan[x];
            }

            // Compute coarse mean/bright histogram on 16 horizontal taps
            int rowBase = y * stride;
            for (int c = 0; c < 16; c++)
            {
                byte luma = nv12[rowBase + activeLeft + (c * (w - 1)) / 15];
                if (luma > 28) brightSamples++;
                sumY += luma;
                totalSparseSamples++;
            }
        }

        if (Vector.IsHardwareAccelerated)
        {
            for (int k = 0; k < vecLen; k++)
            {
                if (vecMax[k] > peakY) peakY = vecMax[k];
            }
        }

        double meanY = totalSparseSamples > 0 ? (double)sumY / totalSparseSamples : 0.0;
        bool isBlack = peakY <= 24 && meanY <= 20.0 && brightSamples == 0;
        if (isBlack)
        {
            return new Nv12FrameAnalysis(true, true, peakY, activeRight, activeBottom);
        }

        // Scan trailing right and bottom strips inside middle 12%..88% span to ignore rounded OLED corners.
        int bandR = Math.Min(MaxAutoTrimRightPx, Math.Max(0, w - 16));
        int yStart = activeTop + h / 8;
        int yEnd = activeBottom - h / 8;
        int contentRight = activeRight - bandR;
        if (bandR > 0 && yEnd > yStart)
        {
            const int vSamples = 24;
            for (int x = activeRight - 1; x >= activeRight - bandR; x--)
            {
                bool hasInk = false;
                for (int s = 0; s < vSamples; s++)
                {
                    int y = yStart + (s * (yEnd - yStart)) / Math.Max(1, vSamples - 1);
                    if (nv12[y * stride + x] > 26)
                    {
                        hasInk = true;
                        break;
                    }
                }
                if (hasInk)
                {
                    contentRight = x + 1;
                    break;
                }
            }
        }
        else
        {
            contentRight = activeRight;
        }

        int bandB = Math.Min(MaxAutoTrimBottomPx, Math.Max(0, h - 16));
        int xStart = activeLeft + w / 8;
        int xEnd = activeRight - w / 8;
        int contentBottom = activeBottom - bandB;
        if (bandB > 0 && xEnd > xStart)
        {
            const int hSamples = 24;
            for (int y = activeBottom - 1; y >= activeBottom - bandB; y--)
            {
                int rowBase = y * stride;
                bool hasInk = false;
                for (int s = 0; s < hSamples; s++)
                {
                    int x = xStart + (s * (xEnd - xStart)) / Math.Max(1, hSamples - 1);
                    if (nv12[rowBase + x] > 26)
                    {
                        hasInk = true;
                        break;
                    }
                }
                if (hasInk)
                {
                    contentBottom = y + 1;
                    break;
                }
            }
        }
        else
        {
            contentBottom = activeBottom;
        }

        return new Nv12FrameAnalysis(true, false, peakY, contentRight, contentBottom);
    }

    internal static (bool IsUniformBlack, byte MaxChannel) AnalyzeBgraProbeSpan(
        ReadOnlySpan<byte> bgra,
        int width,
        int height,
        int rowPitch)
    {
        if (width <= 0 || height <= 0 || rowPitch < width * 4 || bgra.Length < (long)(height - 1) * rowPitch + width * 4)
        {
            return (false, 255);
        }

        byte maxChannel = 0;
        long sumLuma = 0;
        int nonBlack = 0;
        for (int r = 0; r < height; r++)
        {
            int rowBase = r * rowPitch;
            for (int c = 0; c < width; c++)
            {
                int p = rowBase + c * 4;
                byte b = bgra[p];
                byte g = bgra[p + 1];
                byte rv = bgra[p + 2];
                byte m = Math.Max(b, Math.Max(g, rv));
                if (m > maxChannel) maxChannel = m;
                if (m > 16) nonBlack++;
                sumLuma += m;
            }
        }

        double mean = (double)sumLuma / (width * height);
        return (maxChannel <= 12 && mean <= 6.0 && nonBlack == 0, maxChannel);
    }

    private void EvaluateBlackScreenStateLocked(bool isUniformBlack, long now, out bool? externalLockChanged)
    {
        externalLockChanged = null;
        if (isUniformBlack)
        {
            _consecutiveNonBlackFrames = 0;
            _consecutiveBlackFrames++;
            if (_blackRunStartTickMs == 0)
            {
                _blackRunStartTickMs = now;
            }
            if (!_externalBlackScreenLocked &&
                now >= _suppressExternalLockDetectUntilTickMs &&
                (_consecutiveBlackFrames >= 2 || now - _blackRunStartTickMs >= 850))
            {
                _externalBlackScreenLocked = true;
                _privacyBlurred = true;
                CaptureBlurredSnapshotLocked();
                RenderBlurredSwapChainLocked();
                externalLockChanged = true;
            }
        }
        else
        {
            _blackRunStartTickMs = 0;
            _consecutiveBlackFrames = 0;
            _consecutiveNonBlackFrames++;
            if (_externalBlackScreenLocked &&
                now >= _suppressExternalLockClearUntilTickMs &&
                _consecutiveNonBlackFrames >= 3)
            {
                _externalBlackScreenLocked = false;
                externalLockChanged = false;
            }
        }
    }

    private bool ShouldRunTrailingEdgeScanLocked()
    {
        _edgeScanCounter++;
        if (_edgeConfirmFrames < 6)
        {
            return true;
        }
        return (_autoTrimRight > 0 || _autoTrimBottom > 0) && (_edgeScanCounter % 150 == 0);
    }

    private void UpdateTrailingEdgePaddingLocked(uint baseW, uint baseH, int observedRelRight, int observedRelBottom)
    {
        uint relR = (uint)Math.Clamp(observedRelRight, 2, (int)baseW);
        uint relB = (uint)Math.Clamp(observedRelBottom, 2, (int)baseH);
        _observedMaxRight = Math.Max(_observedMaxRight, relR);
        _observedMaxBottom = Math.Max(_observedMaxBottom, relB);
        _edgeConfirmFrames++;

        uint trimR = baseW - _observedMaxRight;
        uint trimB = baseH - _observedMaxBottom;
        if (trimR < 2 || trimR > MaxAutoTrimRightPx) trimR = 0;
        if (trimB < 2 || trimB > MaxAutoTrimBottomPx) trimB = 0;
        // Round down even pixels for clean 4:2:0 chroma alignment.
        trimR &= ~1u;
        trimB &= ~1u;

        if (_edgeConfirmFrames >= 2 || trimR < _autoTrimRight || trimB < _autoTrimBottom)
        {
            _autoTrimRight = trimR;
            _autoTrimBottom = trimB;
        }
    }

    private void PromoteLastRenderedToNonBlackLocked()
    {
        if (_device is null || _context is null || _lastRenderedTexture is null || _lastRenderedWidth == 0 || _lastRenderedHeight == 0)
        {
            return;
        }
        if (_lastNonBlackTexture is null || _lastNonBlackWidth != _lastRenderedWidth || _lastNonBlackHeight != _lastRenderedHeight)
        {
            _lastNonBlackTexture?.Dispose();
            var desc = new Texture2DDescription(
                Format.B8G8R8A8_UNorm,
                _lastRenderedWidth,
                _lastRenderedHeight,
                mipLevels: 1,
                arraySize: 1,
                bindFlags: BindFlags.None,
                usage: ResourceUsage.Default,
                cpuAccessFlags: CpuAccessFlags.None,
                sampleCount: 1,
                sampleQuality: 0,
                miscFlags: ResourceOptionFlags.None);
            _lastNonBlackTexture = _device.CreateTexture2D(desc);
            _lastNonBlackWidth = _lastRenderedWidth;
            _lastNonBlackHeight = _lastRenderedHeight;
        }
        _context.CopyResource(_lastNonBlackTexture, _lastRenderedTexture);
    }

    private void EnsureLumaProbeResourcesLocked(uint inputW, uint inputH)
    {
        if (_device is null || _videoDevice is null) return;
        if (_lumaProbeRt is null)
        {
            var rtDesc = new Texture2DDescription(
                Format.B8G8R8A8_UNorm, ProbeW, ProbeH, 1, 1,
                BindFlags.RenderTarget | BindFlags.ShaderResource, ResourceUsage.Default);
            var stgDesc = new Texture2DDescription(
                Format.B8G8R8A8_UNorm, ProbeW, ProbeH, 1, 1,
                BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read);
            ID3D11Texture2D? rt = null;
            ID3D11Texture2D? stg0 = null;
            ID3D11Texture2D? stg1 = null;
            try
            {
                rt = _device.CreateTexture2D(rtDesc);
                stg0 = _device.CreateTexture2D(stgDesc);
                stg1 = _device.CreateTexture2D(stgDesc);
                _lumaProbeRt = rt;
                _lumaProbeStaging[0] = stg0;
                _lumaProbeStaging[1] = stg1;
            }
            catch
            {
                rt?.Dispose();
                stg0?.Dispose();
                stg1?.Dispose();
                throw;
            }
        }

        if (_lumaProbeVp is null || _lumaProbeEnum is null || _lumaProbeInW != inputW || _lumaProbeInH != inputH)
        {
            _lumaProbeVp?.Dispose();
            _lumaProbeVp = null;
            _lumaProbeEnum?.Dispose();
            _lumaProbeEnum = null;
            var content = new VideoProcessorContentDescription
            {
                InputFrameFormat = VideoFrameFormat.Progressive,
                InputWidth = Math.Max(8u, inputW),
                InputHeight = Math.Max(8u, inputH),
                OutputWidth = ProbeW,
                OutputHeight = ProbeH,
                Usage = VideoUsage.OptimalSpeed,
            };
            _videoDevice.CreateVideoProcessorEnumerator(content, out var vpEnum);
            try
            {
                _videoDevice.CreateVideoProcessor(vpEnum, 0, out var vp);
                _lumaProbeEnum = vpEnum;
                _lumaProbeVp = vp;
                _lumaProbeInW = inputW;
                _lumaProbeInH = inputH;
            }
            catch
            {
                vpEnum.Dispose();
                throw;
            }
        }
    }

    private void QueueHwBlackProbeFromBackbufferLocked(ID3D11Texture2D backBuffer, RawRect activeRect, long now)
    {
        if (_device is null || _context is null || _videoDevice is null || _videoContext is null) return;
        try
        {
            var desc = backBuffer.Description;
            EnsureLumaProbeResourcesLocked(desc.Width, desc.Height);
            if (_lumaProbeRt is null || _lumaProbeVp is null || _lumaProbeEnum is null) return;
            var inDesc = new VideoProcessorInputViewDescription
            {
                ViewDimension = VideoProcessorInputViewDimension.Texture2D,
                Texture2D = new Texture2DVideoProcessorInputView { MipSlice = 0, ArraySlice = 0 },
            };
            var outDesc = new VideoProcessorOutputViewDescription
            {
                ViewDimension = VideoProcessorOutputViewDimension.Texture2D,
            };
            _videoDevice.CreateVideoProcessorInputView(backBuffer, _lumaProbeEnum, inDesc, out var inView);
            using (inView)
            {
                _videoDevice.CreateVideoProcessorOutputView(_lumaProbeRt, _lumaProbeEnum, outDesc, out var outView);
                using (outView)
                {
                    var dst = new RawRect(0, 0, (int)ProbeW, (int)ProbeH);
                    _videoContext.VideoProcessorSetStreamFrameFormat(_lumaProbeVp, 0, VideoFrameFormat.Progressive);
                    _videoContext.VideoProcessorSetStreamColorSpace(_lumaProbeVp, 0, new VideoProcessorColorSpace { Nominal_Range = 2u });
                    _videoContext.VideoProcessorSetOutputColorSpace(_lumaProbeVp, new VideoProcessorColorSpace { Nominal_Range = 2u });
                    _videoContext.VideoProcessorSetStreamSourceRect(_lumaProbeVp, 0, true, activeRect);
                    _videoContext.VideoProcessorSetStreamDestRect(_lumaProbeVp, 0, true, dst);
                    _videoContext.VideoProcessorSetOutputTargetRect(_lumaProbeVp, true, dst);
                    _videoContext.VideoProcessorBlt(_lumaProbeVp, outView, 0, 1, [new VideoProcessorStream { Enable = true, InputSurface = inView }]);
                }
            }
            FinishQueueProbeStagingLocked(now);
        }
        catch
        {
        }
    }

    private void QueueHwBlackProbeFromNv12Locked(
        ID3D11Texture2D nv12Tex,
        uint subresourceIndex,
        int left,
        int top,
        int right,
        int bottom,
        long now)
    {
        if (_device is null || _context is null || _videoDevice is null || _videoContext is null) return;
        if (_lumaProbePendingRead && now - _lumaProbePendingTickMs < LockProbeIntervalMs) return;
        try
        {
            var desc = nv12Tex.Description;
            EnsureLumaProbeResourcesLocked(desc.Width, desc.Height);
            if (_lumaProbeRt is null || _lumaProbeVp is null || _lumaProbeEnum is null) return;
            var inDesc = new VideoProcessorInputViewDescription
            {
                ViewDimension = VideoProcessorInputViewDimension.Texture2D,
                Texture2D = new Texture2DVideoProcessorInputView { MipSlice = 0, ArraySlice = subresourceIndex },
            };
            var outDesc = new VideoProcessorOutputViewDescription
            {
                ViewDimension = VideoProcessorOutputViewDimension.Texture2D,
            };
            _videoDevice.CreateVideoProcessorInputView(nv12Tex, _lumaProbeEnum, inDesc, out var inView);
            using (inView)
            {
                _videoDevice.CreateVideoProcessorOutputView(_lumaProbeRt, _lumaProbeEnum, outDesc, out var outView);
                using (outView)
                {
                    var src = new RawRect(left, top, right, bottom);
                    var dst = new RawRect(0, 0, (int)ProbeW, (int)ProbeH);
                    _videoContext.VideoProcessorSetStreamFrameFormat(_lumaProbeVp, 0, VideoFrameFormat.Progressive);
                    _videoContext.VideoProcessorSetStreamColorSpace(_lumaProbeVp, 0, new VideoProcessorColorSpace { YCbCr_Matrix = 1u, Nominal_Range = 1u });
                    _videoContext.VideoProcessorSetOutputColorSpace(_lumaProbeVp, new VideoProcessorColorSpace { Nominal_Range = 2u });
                    _videoContext.VideoProcessorSetStreamSourceRect(_lumaProbeVp, 0, true, src);
                    _videoContext.VideoProcessorSetStreamDestRect(_lumaProbeVp, 0, true, dst);
                    _videoContext.VideoProcessorSetOutputTargetRect(_lumaProbeVp, true, dst);
                    _videoContext.VideoProcessorBlt(_lumaProbeVp, outView, 0, 1, [new VideoProcessorStream { Enable = true, InputSurface = inView }]);
                }
            }
            FinishQueueProbeStagingLocked(now);
        }
        catch
        {
        }
    }

    private void FinishQueueProbeStagingLocked(long now)
    {
        var stg = _lumaProbeStaging[_lumaProbeWriteIdx];
        if (stg is null || _lumaProbeRt is null || _context is null) return;
        _context.CopyResource(stg, _lumaProbeRt);
        _lumaProbeLastWrittenIdx = _lumaProbeWriteIdx;
        _lumaProbeWriteIdx = 1 - _lumaProbeWriteIdx;
        _lumaProbePendingRead = true;
        _lumaProbePendingTickMs = now;
    }

    private bool TryReadBgraProbeIsBlackLocked(ID3D11Texture2D staging, uint w, uint h, out bool isBlack, out byte maxChannel)
    {
        isBlack = false;
        maxChannel = 255;
        if (_context is null) return false;
        try
        {
            MappedSubresource mapped = _context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                unsafe
                {
                    var span = new ReadOnlySpan<byte>((void*)mapped.DataPointer, (int)(mapped.RowPitch * h));
                    (isBlack, maxChannel) = AnalyzeBgraProbeSpan(span, (int)w, (int)h, (int)mapped.RowPitch);
                    return true;
                }
            }
            finally
            {
                _context.Unmap(staging, 0);
            }
        }
        catch
        {
            return false;
        }
    }

    private bool ProbeHwTrailingEdgePaddingLocked(
        ID3D11Texture2D nv12Tex,
        uint subresourceIndex,
        int activeLeft,
        int activeTop,
        int baseRight,
        int baseBottom,
        out int contentRelRight,
        out int contentRelBottom)
    {
        int w = baseRight - activeLeft;
        int h = baseBottom - activeTop;
        contentRelRight = w;
        contentRelBottom = h;
        if (_device is null || _context is null || _videoDevice is null || _videoContext is null || w < 64 || h < 64)
        {
            return false;
        }

        const uint stripR_W = MaxAutoTrimRightPx;
        const uint stripR_H = 128;
        const uint stripB_W = 128;
        const uint stripB_H = MaxAutoTrimBottomPx;

        try
        {
            var sDesc = nv12Tex.Description;
            if (_edgeRightRt is null)
            {
                _edgeRightRt = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, stripR_W, stripR_H, 1, 1, BindFlags.RenderTarget, ResourceUsage.Default));
                _edgeRightStaging = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, stripR_W, stripR_H, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
                _edgeBottomRt = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, stripB_W, stripB_H, 1, 1, BindFlags.RenderTarget, ResourceUsage.Default));
                _edgeBottomStaging = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, stripB_W, stripB_H, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
            }

            // Blit interior right strip (exact 1:1 width, vertical middle span to avoid rounded corners)
            int midY0 = activeTop + h / 8;
            int midY1 = activeTop + (h * 7) / 8;
            if (BlitNv12RegionToBgraLocked(nv12Tex, subresourceIndex, sDesc.Width, sDesc.Height,
                new RawRect(baseRight - (int)stripR_W, midY0, baseRight, midY1),
                _edgeRightRt!, (int)stripR_W, (int)stripR_H))
            {
                _context.CopyResource(_edgeRightStaging!, _edgeRightRt!);
                contentRelRight = w - CountTrailingBlackColumnsLocked(_edgeRightStaging!, (int)stripR_W, (int)stripR_H, out byte peakR);
                if (peakR < 28) return false;
            }

            int midX0 = activeLeft + w / 8;
            int midX1 = activeLeft + (w * 7) / 8;
            if (BlitNv12RegionToBgraLocked(nv12Tex, subresourceIndex, sDesc.Width, sDesc.Height,
                new RawRect(midX0, baseBottom - (int)stripB_H, midX1, baseBottom),
                _edgeBottomRt!, (int)stripB_W, (int)stripB_H))
            {
                _context.CopyResource(_edgeBottomStaging!, _edgeBottomRt!);
                contentRelBottom = h - CountTrailingBlackRowsLocked(_edgeBottomStaging!, (int)stripB_W, (int)stripB_H);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private bool BlitNv12RegionToBgraLocked(
        ID3D11Texture2D nv12Tex,
        uint subresourceIndex,
        uint inW,
        uint inH,
        RawRect srcRect,
        ID3D11Texture2D dstTex,
        int outW,
        int outH)
    {
        if (_videoDevice is null || _videoContext is null) return false;
        var content = new VideoProcessorContentDescription
        {
            InputFrameFormat = VideoFrameFormat.Progressive,
            InputWidth = inW,
            InputHeight = inH,
            OutputWidth = (uint)outW,
            OutputHeight = (uint)outH,
            Usage = VideoUsage.OptimalSpeed,
        };
        _videoDevice.CreateVideoProcessorEnumerator(content, out var vpEnum);
        using (vpEnum)
        {
            _videoDevice.CreateVideoProcessor(vpEnum, 0, out var vp);
            using (vp)
            {
                var inDesc = new VideoProcessorInputViewDescription
                {
                    ViewDimension = VideoProcessorInputViewDimension.Texture2D,
                    Texture2D = new Texture2DVideoProcessorInputView { MipSlice = 0, ArraySlice = subresourceIndex },
                };
                var outDesc = new VideoProcessorOutputViewDescription { ViewDimension = VideoProcessorOutputViewDimension.Texture2D };
                _videoDevice.CreateVideoProcessorInputView(nv12Tex, vpEnum, inDesc, out var inView);
                using (inView)
                {
                    _videoDevice.CreateVideoProcessorOutputView(dstTex, vpEnum, outDesc, out var outView);
                    using (outView)
                    {
                        var dstRect = new RawRect(0, 0, outW, outH);
                        _videoContext.VideoProcessorSetStreamFrameFormat(vp, 0, VideoFrameFormat.Progressive);
                        _videoContext.VideoProcessorSetStreamColorSpace(vp, 0, new VideoProcessorColorSpace { YCbCr_Matrix = 1u, Nominal_Range = 1u });
                        _videoContext.VideoProcessorSetOutputColorSpace(vp, new VideoProcessorColorSpace { Nominal_Range = 2u });
                        _videoContext.VideoProcessorSetStreamSourceRect(vp, 0, true, srcRect);
                        _videoContext.VideoProcessorSetStreamDestRect(vp, 0, true, dstRect);
                        _videoContext.VideoProcessorSetOutputTargetRect(vp, true, dstRect);
                        _videoContext.VideoProcessorBlt(vp, outView, 0, 1, [new VideoProcessorStream { Enable = true, InputSurface = inView }]);
                        return true;
                    }
                }
            }
        }
    }

    private int CountTrailingBlackColumnsLocked(ID3D11Texture2D staging, int w, int h, out byte peakAny)
    {
        peakAny = 0;
        if (_context is null) return 0;
        MappedSubresource mapped = _context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            unsafe
            {
                byte* ptr = (byte*)mapped.DataPointer;
                int trailing = 0;
                for (int x = w - 1; x >= 0; x--)
                {
                    byte colMax = 0;
                    for (int y = 0; y < h; y += 2)
                    {
                        byte* px = ptr + (long)y * mapped.RowPitch + x * 4;
                        byte m = Math.Max(px[0], Math.Max(px[1], px[2]));
                        if (m > colMax) colMax = m;
                    }
                    if (colMax > peakAny) peakAny = colMax;
                    if (colMax <= 10)
                    {
                        trailing++;
                    }
                    else
                    {
                        break;
                    }
                }
                for (int x = 0; x < w; x++)
                {
                    for (int y = 0; y < h; y += 4)
                    {
                        byte* px = ptr + (long)y * mapped.RowPitch + x * 4;
                        byte m = Math.Max(px[0], Math.Max(px[1], px[2]));
                        if (m > peakAny) peakAny = m;
                    }
                }
                return trailing;
            }
        }
        finally
        {
            _context.Unmap(staging, 0);
        }
    }

    private int CountTrailingBlackRowsLocked(ID3D11Texture2D staging, int w, int h)
    {
        if (_context is null) return 0;
        MappedSubresource mapped = _context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            unsafe
            {
                byte* ptr = (byte*)mapped.DataPointer;
                int trailing = 0;
                for (int y = h - 1; y >= 0; y--)
                {
                    byte rowMax = 0;
                    byte* row = ptr + (long)y * mapped.RowPitch;
                    for (int x = 0; x < w; x += 2)
                    {
                        byte m = Math.Max(row[x * 4], Math.Max(row[x * 4 + 1], row[x * 4 + 2]));
                        if (m > rowMax) rowMax = m;
                    }
                    if (rowMax <= 10 && trailing == (h - 1 - y))
                    {
                        trailing++;
                    }
                    else
                    {
                        break;
                    }
                }
                return trailing;
            }
        }
        finally
        {
            _context.Unmap(staging, 0);
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(D3D11VideoPresenter));
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            if (_panelIUnknown != nint.Zero)
            {
                try { Marshal.Release(_panelIUnknown); } catch { }
                _panelIUnknown = nint.Zero;
            }
            _disposed = true;
            ReleaseDecoderLocked();
            ReleaseVideoProcessorLocked();
            _blurredTinyTexture?.Dispose();
            _blurredTinyTexture = null;
            _lumaProbeRt?.Dispose();
            _lumaProbeRt = null;
            _lumaProbeStaging[0]?.Dispose();
            _lumaProbeStaging[0] = null;
            _lumaProbeStaging[1]?.Dispose();
            _lumaProbeStaging[1] = null;
            _edgeRightRt?.Dispose();
            _edgeRightRt = null;
            _edgeRightStaging?.Dispose();
            _edgeRightStaging = null;
            _edgeBottomRt?.Dispose();
            _edgeBottomRt = null;
            _edgeBottomStaging?.Dispose();
            _edgeBottomStaging = null;

            _cpuNv12Texture?.Dispose();
            _cpuNv12Texture = null;

            _swapChain?.Dispose();
            _swapChain = null;

            _dxgiManager?.Dispose();
            _dxgiManager = null;

            _videoContext?.Dispose();
            _videoContext = null;
            _videoDevice?.Dispose();
            _videoDevice = null;

            _multithread?.Dispose();
            _multithread = null;
            _context?.Dispose();
            _context = null;
            _device?.Dispose();
            _device = null;

            if (_mfStarted)
            {
                try
                {
                    MediaFactory.MFShutdown();
                }
                catch
                {
                    // Safe ignore on teardown.
                }

                _mfStarted = false;
            }
        }
    }
}

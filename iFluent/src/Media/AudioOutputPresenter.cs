using System.Diagnostics;
using System.Runtime.InteropServices;

namespace IphoneFluent.Media;

/// <summary>
/// Thread-safe native AAC-ELD decoder backed by bundled <c>zlaac.dll</c> (48 kHz stereo, 480-sample frames).
/// </summary>
public sealed unsafe class ZlaacEldDecoder : IDisposable
{
    public const int DefaultSampleRate = 48_000;
    public const int DefaultChannels = 2;
    public const int MaxFramesPerAccessUnit = 4096;

    /// <summary>
    /// Apple CoreDevice screen-sharing audio ASC: AOT 39 (AAC-ELD), 48 kHz, 2ch, 480-sample frames (bit 0x10).
    /// </summary>
    public static ReadOnlySpan<byte> DefaultCoreDeviceEldAsc => [0xF8, 0xE6, 0x50, 0x00];

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint ZlAacOpenDelegate(byte* asc, int ascLen, int inRate, int channels, int outRate);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ZlAacDecodeDelegate(nint ctx, byte* au, int auLen, short* pcmOut, int maxFrames);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ZlAacCloseDelegate(nint ctx);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint ZlAacVersionDelegate();

    private readonly object _sync = new();
    private nint _module;
    private nint _context;
    private ZlAacDecodeDelegate? _decodeFn;
    private ZlAacCloseDelegate? _closeFn;
    private bool _disposed;

    public int SampleRate { get; }
    public int Channels { get; }
    public uint CodecVersion { get; }
    public string LoadedPath { get; }

    private ZlaacEldDecoder(
        nint module,
        nint context,
        ZlAacDecodeDelegate decodeFn,
        ZlAacCloseDelegate closeFn,
        uint codecVersion,
        string loadedPath,
        int sampleRate,
        int channels)
    {
        _module = module;
        _context = context;
        _decodeFn = decodeFn;
        _closeFn = closeFn;
        CodecVersion = codecVersion;
        LoadedPath = loadedPath;
        SampleRate = sampleRate;
        Channels = channels;
    }

    public static ZlaacEldDecoder OpenCoreDeviceEld(
        int sampleRate = DefaultSampleRate,
        int channels = DefaultChannels,
        byte[]? customAsc = null,
        string? explicitDllPath = null)
    {
        string? resolvedPath = ResolveLibraryPath(explicitDllPath);
        if (resolvedPath is null || !NativeLibrary.TryLoad(resolvedPath, out nint hMod))
        {
            throw new DllNotFoundException(
                $"Unable to locate/load zlaac.dll (searched {AppContext.BaseDirectory}).");
        }

        nint ctx = nint.Zero;
        ZlAacCloseDelegate? closeOnFailure = null;
        try
        {
            var openPtr = NativeLibrary.GetExport(hMod, "zl_aac_open");
            var decodePtr = NativeLibrary.GetExport(hMod, "zl_aac_decode");
            var closePtr = NativeLibrary.GetExport(hMod, "zl_aac_close");
            var verPtr = NativeLibrary.GetExport(hMod, "zl_aac_avcodec_version");

            var openFn = Marshal.GetDelegateForFunctionPointer<ZlAacOpenDelegate>(openPtr);
            var decodeFn = Marshal.GetDelegateForFunctionPointer<ZlAacDecodeDelegate>(decodePtr);
            var closeFn = Marshal.GetDelegateForFunctionPointer<ZlAacCloseDelegate>(closePtr);
            closeOnFailure = closeFn;
            var verFn = Marshal.GetDelegateForFunctionPointer<ZlAacVersionDelegate>(verPtr);

            byte[] asc = customAsc is { Length: > 0 }
                ? [.. customAsc]
                : DefaultCoreDeviceEldAsc.ToArray();
            if (asc.Length >= 3)
            {
                asc[2] |= 0x10; // ensure 480-sample frameLengthFlag bit
            }

            nint opened;
            fixed (byte* pAsc = asc)
            {
                opened = openFn(pAsc, asc.Length, sampleRate, channels, sampleRate);
            }

            if (opened == nint.Zero)
            {
                throw new InvalidOperationException("zl_aac_open returned null handle for AAC-ELD cookie.");
            }
            ctx = opened;

            uint codecVer = verFn();
            return new ZlaacEldDecoder(hMod, opened, decodeFn, closeFn, codecVer, resolvedPath, sampleRate, channels);
        }
        catch
        {
            if (ctx != nint.Zero && closeOnFailure is not null)
            {
                try { closeOnFailure(ctx); } catch { }
            }
            NativeLibrary.Free(hMod);
            throw;
        }
    }

    public static string? ResolveLibraryPath(string? explicitDllPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitDllPath) && File.Exists(explicitDllPath))
        {
            return explicitDllPath;
        }

        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDir, "zlaac.dll"),
            Path.Combine(baseDir, "Native", "zlaac.dll"),
            Path.Combine(baseDir, "RuntimeDeps", "zlaac.dll"),
        ];

        return candidates.FirstOrDefault(File.Exists);
    }

    public int Decode(ReadOnlySpan<byte> accessUnit, Span<short> interleavedPcmOut)
    {
        if (accessUnit.IsEmpty || interleavedPcmOut.IsEmpty)
        {
            return 0;
        }

        lock (_sync)
        {
            if (_disposed || _context == nint.Zero || _decodeFn is null)
            {
                return 0;
            }

            int maxFrames = Math.Min(MaxFramesPerAccessUnit, interleavedPcmOut.Length / Math.Max(1, Channels));
            if (maxFrames <= 0)
            {
                return 0;
            }

            int framesDecoded;
            fixed (byte* pAu = accessUnit)
            fixed (short* pOut = interleavedPcmOut)
            {
                framesDecoded = _decodeFn(_context, pAu, accessUnit.Length, pOut, maxFrames);
            }

            if (framesDecoded < 0)
            {
                throw new InvalidOperationException($"zl_aac_decode returned error {framesDecoded}.");
            }

            return Math.Min(interleavedPcmOut.Length, Math.Min(framesDecoded, maxFrames) * Channels);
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

            _disposed = true;
            if (_context != nint.Zero && _closeFn is not null)
            {
                try { _closeFn(_context); } catch { }
                _context = nint.Zero;
            }

            _decodeFn = null;
            _closeFn = null;

            if (_module != nint.Zero)
            {
                try { NativeLibrary.Free(_module); } catch { }
                _module = nint.Zero;
            }
        }
    }
}

/// <summary>
/// Bounded 16-bit RTP sequence reorder queue (depth = 3 packets, 20 ms gap timeout)
/// for jitter-resistant CoreDevice wireless/Tailscale audio.
/// </summary>
public sealed class RtpAudioReorderBuffer
{
    public const int DefaultMaxDepth = 3;
    public const int DefaultGapTimeoutMs = 20;

    private readonly Dictionary<ushort, byte[]> _pending = new();
    private readonly int _maxDepth;
    private readonly long _gapTimeoutTicks;
    private bool _initialized;
    private ushort _nextSeq;
    private long _lastGapTick;

    public RtpAudioReorderBuffer(int maxDepth = DefaultMaxDepth, int gapTimeoutMs = DefaultGapTimeoutMs)
    {
        _maxDepth = Math.Max(1, maxDepth);
        _gapTimeoutTicks = (long)(Math.Max(5, gapTimeoutMs) * (Stopwatch.Frequency / 1000.0));
    }

    public long DroppedPackets { get; private set; }

    public void Push(ushort seq, byte[] payload, List<byte[]> readyPayloads)
    {
        readyPayloads.Clear();
        if (payload.Length == 0)
        {
            return;
        }

        if (!_initialized)
        {
            _initialized = true;
            _nextSeq = unchecked((ushort)(seq + 1));
            _lastGapTick = Stopwatch.GetTimestamp();
            readyPayloads.Add(payload);
            return;
        }

        int delta = unchecked((short)(seq - _nextSeq));
        if (delta == 0)
        {
            readyPayloads.Add(payload);
            _nextSeq = unchecked((ushort)(_nextSeq + 1));
            DrainContiguous(readyPayloads);
            _lastGapTick = Stopwatch.GetTimestamp();
            return;
        }

        if (delta < 0)
        {
            if (delta < -64)
            {
                // Big backward jump: a new stream restarted with a lower sequence number.
                _pending.Clear();
                _nextSeq = unchecked((ushort)(seq + 1));
                _lastGapTick = Stopwatch.GetTimestamp();
                readyPayloads.Add(payload);
                return;
            }
            // Late or duplicate packet
            DroppedPackets++;
            return;
        }

        if (delta > 512)
        {
            // Stream reset / SSRC jump
            _pending.Clear();
            _nextSeq = unchecked((ushort)(seq + 1));
            _lastGapTick = Stopwatch.GetTimestamp();
            readyPayloads.Add(payload);
            return;
        }

        _pending.TryAdd(seq, payload);

        long now = Stopwatch.GetTimestamp();
        if (_pending.Count >= _maxDepth || now - _lastGapTick >= _gapTimeoutTicks)
        {
            FlushThroughOldestGap(readyPayloads);
            _lastGapTick = now;
        }
    }

    public void Reset()
    {
        _pending.Clear();
        _initialized = false;
        _nextSeq = 0;
        _lastGapTick = 0;
    }

    private void DrainContiguous(List<byte[]> readyPayloads)
    {
        while (_pending.Remove(_nextSeq, out var buffered))
        {
            readyPayloads.Add(buffered);
            _nextSeq = unchecked((ushort)(_nextSeq + 1));
        }
    }

    private void FlushThroughOldestGap(List<byte[]> readyPayloads)
    {
        if (_pending.Count == 0)
        {
            return;
        }

        int firstDelta = int.MaxValue;
        foreach (ushort pendingSeq in _pending.Keys)
        {
            int delta = unchecked((short)(pendingSeq - _nextSeq));
            if (delta > 0 && delta < firstDelta)
            {
                firstDelta = delta;
            }
        }
        if (firstDelta == int.MaxValue)
        {
            return;
        }

        DroppedPackets += firstDelta;
        _nextSeq = unchecked((ushort)(_nextSeq + firstDelta));
        DrainContiguous(readyPayloads);
    }
}

/// <summary>
/// Pure Win32 <c>winmm.dll</c> pinned 16-slot ring-buffer audio renderer for 48 kHz stereo S16LE PCM.
/// Zero external packages and safe from any thread without COM STA constraints.
/// </summary>
public sealed unsafe class WinMmAudioPlayer : IDisposable
{
    private const uint WaveMapper = 0xFFFFFFFFU;
    private const uint WhdrDone = 0x00000001U;
    private const int SlotCount = 16;
    private const int SlotCapacityBytes = 8192 * 2 * sizeof(short); // up to 8192 stereo frames

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormatEx
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
    {
        public nint lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public nuint dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public nint lpNext;
        public nuint reserved;
    }

    [DllImport("winmm.dll")]
    private static extern uint waveOutGetNumDevs();

    [DllImport("winmm.dll")]
    private static extern uint waveOutOpen(
        out nint phwo,
        uint uDeviceId,
        ref WaveFormatEx pwfx,
        nint dwCallback,
        nint dwInstance,
        uint fdwOpen);

    [DllImport("winmm.dll")]
    private static extern uint waveOutPrepareHeader(nint hwo, WaveHdr* pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern uint waveOutUnprepareHeader(nint hwo, WaveHdr* pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern uint waveOutWrite(nint hwo, WaveHdr* pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern uint waveOutReset(nint hwo);

    [DllImport("winmm.dll")]
    private static extern uint waveOutClose(nint hwo);

    private sealed class Slot
    {
        public readonly byte[] Buffer = new byte[SlotCapacityBytes];
        public GCHandle PinnedBuffer;
        public WaveHdr* Header;
        public bool InUse;
        public bool Prepared;
    }

    private readonly object _sync = new();
    private nint _hWaveOut;
    private readonly Slot[] _slots;
    private int _nextSlotIndex;
    private bool _disposed;

    public int SampleRate { get; }
    public int Channels { get; }
    public bool IsOpen => _hWaveOut != nint.Zero && !_disposed;

    private WinMmAudioPlayer(nint hWaveOut, Slot[] slots, int sampleRate, int channels)
    {
        _hWaveOut = hWaveOut;
        _slots = slots;
        SampleRate = sampleRate;
        Channels = channels;
    }

    public static WinMmAudioPlayer? TryOpen(int sampleRate = ZlaacEldDecoder.DefaultSampleRate, int channels = ZlaacEldDecoder.DefaultChannels)
    {
        if (waveOutGetNumDevs() == 0)
        {
            return null;
        }

        ushort blockAlign = (ushort)(channels * sizeof(short));
        var wfx = new WaveFormatEx
        {
            wFormatTag = 1, // WAVE_FORMAT_PCM
            nChannels = (ushort)channels,
            nSamplesPerSec = (uint)sampleRate,
            nAvgBytesPerSec = (uint)(sampleRate * blockAlign),
            nBlockAlign = blockAlign,
            wBitsPerSample = 16,
            cbSize = 0
        };

        uint rc = waveOutOpen(out nint hWaveOut, WaveMapper, ref wfx, nint.Zero, nint.Zero, 0);
        if (rc != 0 || hWaveOut == nint.Zero)
        {
            return null;
        }

        var slots = new Slot[SlotCount];
        try
        {
            for (int i = 0; i < SlotCount; i++)
            {
                var slot = new Slot();
                slot.PinnedBuffer = GCHandle.Alloc(slot.Buffer, GCHandleType.Pinned);
                slots[i] = slot;
                slot.Header = (WaveHdr*)NativeMemory.AllocZeroed((nuint)sizeof(WaveHdr));
                slot.Header->lpData = slot.PinnedBuffer.AddrOfPinnedObject();
            }
        }
        catch
        {
            foreach (var slot in slots)
            {
                if (slot is null) continue;
                if (slot.PinnedBuffer.IsAllocated) slot.PinnedBuffer.Free();
                if (slot.Header is not null) NativeMemory.Free(slot.Header);
            }
            try { waveOutClose(hWaveOut); } catch { }
            return null;
        }

        return new WinMmAudioPlayer(hWaveOut, slots, sampleRate, channels);
    }

    public bool WriteSamples(ReadOnlySpan<short> pcmSamples)
    {
        if (pcmSamples.IsEmpty)
        {
            return false;
        }

        int byteCount = Math.Min(SlotCapacityBytes, pcmSamples.Length * sizeof(short));
        if (byteCount <= 0)
        {
            return false;
        }

        lock (_sync)
        {
            if (_disposed || _hWaveOut == nint.Zero)
            {
                return false;
            }

            Slot? target = null;
            for (int attempt = 0; attempt < SlotCount; attempt++)
            {
                int idx = (_nextSlotIndex + attempt) % SlotCount;
                var candidate = _slots[idx];
                if (!candidate.InUse || (candidate.Header->dwFlags & WhdrDone) != 0)
                {
                    if (candidate.Prepared)
                    {
                        waveOutUnprepareHeader(_hWaveOut, candidate.Header, (uint)sizeof(WaveHdr));
                        candidate.Prepared = false;
                    }
                    candidate.InUse = false;
                    target = candidate;
                    _nextSlotIndex = (idx + 1) % SlotCount;
                    break;
                }
            }

            if (target is null)
            {
                // All 16 slots are queued on hardware; drop oldest audio chunk cleanly rather than growing latency.
                return false;
            }

            MemoryMarshal.AsBytes(pcmSamples)[..byteCount].CopyTo(target.Buffer);
            target.Header->lpData = target.PinnedBuffer.AddrOfPinnedObject();
            target.Header->dwBufferLength = (uint)byteCount;
            target.Header->dwFlags = 0;
            target.Header->dwLoops = 0;

            if (waveOutPrepareHeader(_hWaveOut, target.Header, (uint)sizeof(WaveHdr)) != 0)
            {
                return false;
            }

            target.Prepared = true;
            uint writeRc = waveOutWrite(_hWaveOut, target.Header, (uint)sizeof(WaveHdr));
            if (writeRc != 0)
            {
                waveOutUnprepareHeader(_hWaveOut, target.Header, (uint)sizeof(WaveHdr));
                target.Prepared = false;
                return false;
            }

            target.InUse = true;
            return true;
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            if (_disposed || _hWaveOut == nint.Zero)
            {
                return;
            }

            waveOutReset(_hWaveOut);
            foreach (var slot in _slots)
            {
                if (slot.Prepared)
                {
                    waveOutUnprepareHeader(_hWaveOut, slot.Header, (uint)sizeof(WaveHdr));
                    slot.Prepared = false;
                }
                slot.InUse = false;
            }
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

            _disposed = true;
            bool closeOk = true;
            if (_hWaveOut != nint.Zero)
            {
                try { waveOutReset(_hWaveOut); } catch { }
                foreach (var slot in _slots)
                {
                    if (slot.Prepared)
                    {
                        try { waveOutUnprepareHeader(_hWaveOut, slot.Header, (uint)sizeof(WaveHdr)); } catch { }
                        slot.Prepared = false;
                    }
                    slot.InUse = false;
                }
                uint closeRc = 1;
                try { closeRc = waveOutClose(_hWaveOut); } catch { }
                // If waveOut refuses to close while buffers are still queued, freeing the pinned
                // headers would let the driver write into freed memory. Leak instead of corrupting.
                closeOk = closeRc == 0;
                if (closeOk)
                {
                    _hWaveOut = nint.Zero;
                }
            }

            if (closeOk)
            {
                foreach (var slot in _slots)
                {
                    if (slot.PinnedBuffer.IsAllocated)
                    {
                        slot.PinnedBuffer.Free();
                    }
                    if (slot.Header is not null)
                    {
                        NativeMemory.Free(slot.Header);
                        slot.Header = null;
                    }
                }
            }
        }
    }
}

/// <summary>
/// High-level AAC-ELD decoder + RTP reorder + WinMM 48kHz stereo output presenter for PC audio forwarding.
/// </summary>
public sealed class AudioOutputPresenter : IDisposable
{
    private const int BatchFramesTarget = 960; // 20 ms per WAVEHDR write (2 x 480-sample AAC-ELD frames)
    private const int BatchSamplesTarget = BatchFramesTarget * ZlaacEldDecoder.DefaultChannels;

    private readonly object _sync = new();
    private readonly RtpAudioReorderBuffer _reorder = new();
    private readonly List<byte[]> _orderedScratch = new(8);
    private readonly short[] _decodeScratch = new short[ZlaacEldDecoder.MaxFramesPerAccessUnit * ZlaacEldDecoder.DefaultChannels];
    private readonly short[] _batchScratch = new short[BatchSamplesTarget * 2];
    private int _batchCount;

    private ZlaacEldDecoder? _decoder;
    private WinMmAudioPlayer? _player;
    private volatile bool _muted;
    private volatile int _volumePercent = 100;
    private long _packetsReceived;
    private long _packetsDecoded;
    private long _framesPlayed;
    private bool _disposed;

    public bool IsActive { get { lock (_sync) { return _decoder is not null && _player is { IsOpen: true } && !_disposed; } } }
    public bool IsDecoderLoaded { get { lock (_sync) { return _decoder is not null; } } }
    public long PacketsReceived => Interlocked.Read(ref _packetsReceived);
    public long PacketsDecoded => Interlocked.Read(ref _packetsDecoded);
    public long FramesPlayed => Interlocked.Read(ref _framesPlayed);
    public string? LastError { get; private set; }

    public bool Muted
    {
        get => _muted;
        set
        {
            _muted = value;
            if (value)
            {
                lock (_sync)
                {
                    _batchCount = 0;
                    _player?.Reset();
                }
            }
        }
    }

    public int VolumePercent
    {
        get => _volumePercent;
        set => _volumePercent = Math.Clamp(value, 0, 100);
    }

    public bool Start(string? explicitZlaacPath = null)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return false;
            }

            StopLocked();
            LastError = null;
            _reorder.Reset();
            _batchCount = 0;

            try
            {
                _decoder = ZlaacEldDecoder.OpenCoreDeviceEld(explicitDllPath: explicitZlaacPath);
                _player = WinMmAudioPlayer.TryOpen(_decoder.SampleRate, _decoder.Channels);
                if (_player is null)
                {
                    LastError = "No Windows audio output device available (waveOutOpen failed).";
                    _decoder.Dispose();
                    _decoder = null;
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                StopLocked();
                return false;
            }
        }
    }

    public void SubmitEncodedPacket(ushort sequenceNumber, byte[] aacEldAccessUnit)
    {
        if (aacEldAccessUnit.Length == 0 || _disposed)
        {
            return;
        }

        Interlocked.Increment(ref _packetsReceived);
        lock (_sync)
        {
            if (_disposed || _decoder is null || _player is null)
            {
                return;
            }

            _reorder.Push(sequenceNumber, aacEldAccessUnit, _orderedScratch);
            foreach (var au in _orderedScratch)
            {
                int samples;
                try
                {
                    samples = _decoder.Decode(au, _decodeScratch);
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    continue;
                }

                if (samples <= 0)
                {
                    continue;
                }

                Interlocked.Increment(ref _packetsDecoded);

                Span<short> decoded = _decodeScratch.AsSpan(0, samples);

                if (_muted || _volumePercent <= 0)
                {
                    _batchCount = 0;
                    continue;
                }

                int vol = _volumePercent;
                if (vol < 100)
                {
                    ApplyLinearGain(decoded, vol);
                }

                int offset = 0;
                while (offset < decoded.Length)
                {
                    int space = _batchScratch.Length - _batchCount;
                    int copy = Math.Min(space, decoded.Length - offset);
                    decoded.Slice(offset, copy).CopyTo(_batchScratch.AsSpan(_batchCount, copy));
                    _batchCount += copy;
                    offset += copy;

                    if (_batchCount >= BatchSamplesTarget)
                    {
                        if (_player.WriteSamples(_batchScratch.AsSpan(0, _batchCount)))
                        {
                            Interlocked.Add(ref _framesPlayed, _batchCount / ZlaacEldDecoder.DefaultChannels);
                        }
                        _batchCount = 0;
                    }
                }
            }
        }
    }

    public void ResetStreamBuffer()
    {
        lock (_sync)
        {
            _batchCount = 0;
            _reorder.Reset();
        }
    }

    public static void ApplyLinearGain(Span<short> samples, int volumePercent)
    {
        if (volumePercent >= 100)
        {
            return;
        }
        if (volumePercent <= 0)
        {
            samples.Clear();
            return;
        }

        int scaleQ15 = (volumePercent * 32768 + 50) / 100;
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = (short)((samples[i] * scaleQ15) >> 15);
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            StopLocked();
        }
    }

    private void StopLocked()
    {
        _batchCount = 0;
        _reorder.Reset();

        if (_player is not null)
        {
            try { _player.Dispose(); } catch { }
            _player = null;
        }

        if (_decoder is not null)
        {
            try { _decoder.Dispose(); } catch { }
            _decoder = null;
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
            _disposed = true;
            StopLocked();
        }
    }
}

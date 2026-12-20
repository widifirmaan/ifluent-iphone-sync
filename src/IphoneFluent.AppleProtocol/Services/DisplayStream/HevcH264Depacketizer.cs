using System.Buffers.Binary;

namespace IphoneFluent.AppleProtocol.Services.DisplayStream;

public enum VideoCodecKind
{
    Hevc,
    H264
}

public readonly record struct VideoFrameTrim(uint Top, uint Left, uint Bottom, uint Right)
{
    public static VideoFrameTrim Zero => default;
}

public sealed record VideoAccessUnit(
    VideoCodecKind Codec,
    byte[] AnnexBData,
    uint RtpTimestamp,
    bool IsKeyframe,
    uint CodedWidth,
    uint CodedHeight,
    VideoFrameTrim Trim);

/// <summary>
/// RFC 7798 HEVC &amp; RFC 6184 H.264 RTP depacketizer with 16-bit sequence reordering
/// and keyframe-boundary parameter-set injection.
/// </summary>
public sealed class HevcRtpDepacketizer
{
    private const byte NalAp = 48;
    private const byte NalFu = 49;
    private const byte NalVps = 32;
    private const byte NalSps = 33;
    private const byte NalPps = 34;
    private const byte NalIrapLow = 16;
    private const byte NalIrapHigh = 23;
    private const byte NalVclHigh = 31;
    private const int MaxReorderBuffer = 128;
    // A missing packet blocks the reorder head; on a weak link a lost frame-boundary packet
    // would otherwise stall the stream until MaxReorderBuffer packets (~seconds) pile up.
    private const long ReorderStallMs = 120;
    // A 4K HEVC keyframe AU can legitimately reach several MB; this caps a hostile or broken
    // sender at 16 MB instead of growing the buffer until the process dies.
    private const int MaxAuBytes = 16 * 1024 * 1024;
    private const int MaxFuBytes = 4 * 1024 * 1024;
    private static readonly byte[] AnnexBStartCode = [0x00, 0x00, 0x00, 0x01];

    // Plain dictionary + explicit lowest-in-window lookup. A SortedDictionary keyed by the raw
    // 16-bit sequence cannot be compared transitively across the wrap point, which silently
    // corrupts the tree and drops packets around every 65536-packet boundary.
    private readonly Dictionary<ushort, (uint Ts, byte[] Payload, bool Marker)> _reorder = new();
    private ushort? _nextSeq;
    private uint? _currentAuTs;
    private readonly List<byte> _fuBuf = new(8192);
    private bool _fuActive;
    private readonly List<byte> _auBuf = new(65536);
    private bool _auIsKeyframe;
    private bool _paramsEmittedSinceIrap;
    private bool _pktLossDetected;
    private bool _lossDetected;
    private long _reorderSinceMs;

    public byte[]? Vps { get; private set; }
    public byte[]? Sps { get; private set; }
    public byte[]? Pps { get; private set; }
    public uint CodedWidth { get; private set; }
    public uint CodedHeight { get; private set; }
    public VideoFrameTrim Trim { get; private set; }

    /// <summary>
    /// Returns true once when a sequence gap forced the depacketizer to drop an incomplete
    /// access unit. Callers should request a fresh keyframe and discard non-keyframe AUs
    /// until that keyframe arrives.
    /// </summary>
    public bool TakeLossDetected()
    {
        bool lost = _lossDetected || _pktLossDetected;
        _lossDetected = false;
        _pktLossDetected = false;
        return lost;
    }

    public IReadOnlyList<VideoAccessUnit> PushPacket(in RtpPacket packet)
    {
        var emitted = new List<VideoAccessUnit>();

        if (!_nextSeq.HasValue)
        {
            _nextSeq = packet.SequenceNumber;
        }
        else if (IsSeqBefore(packet.SequenceNumber, _nextSeq.Value))
        {
            return emitted;
        }
        else if (packet.SequenceNumber != _nextSeq.Value &&
                 _currentAuTs.HasValue && _auBuf.Count > 0 && packet.Timestamp != _currentAuTs.Value)
        {
            // A new frame starts while an older sequence is still missing. Do not stall in the
            // reorder buffer: drop the incomplete frame and continue from the new frame.
            _lossDetected = true;
            DropCurrentAu();
            var staleKeys = new List<ushort>();
            foreach (var kv in _reorder)
            {
                if (kv.Value.Ts != packet.Timestamp)
                {
                    staleKeys.Add(kv.Key);
                }
            }
            foreach (ushort key in staleKeys)
            {
                _reorder.Remove(key);
            }
            _nextSeq = null;
        }

        _reorder[packet.SequenceNumber] = (packet.Timestamp, packet.Payload.ToArray(), packet.Marker);
        if (_reorder.Count == 1) _reorderSinceMs = Environment.TickCount64;
        if (!_nextSeq.HasValue)
        {
            _nextSeq = packet.SequenceNumber;
        }
        DrainInOrder(emitted);

        if (_reorder.Count > MaxReorderBuffer ||
            (_reorder.Count > 0 && Environment.TickCount64 - _reorderSinceMs >= ReorderStallMs))
        {
            _lossDetected = true;
            _pktLossDetected = true;
            DropCurrentAu();
            if (LowestSeq() is { } lowest)
            {
                _nextSeq = lowest;
                DrainInOrder(emitted);
            }
            _reorderSinceMs = _reorder.Count > 0 ? Environment.TickCount64 : 0;
        }
        else if (_reorder.Count == 0)
        {
            _reorderSinceMs = 0;
        }

        return emitted;
    }

    /// <summary>Lowest buffered sequence number, measured relative to the current window start.</summary>
    private ushort? LowestSeq()
    {
        if (_reorder.Count == 0)
        {
            return null;
        }
        ushort reference = _nextSeq ?? _reorder.Keys.First();
        ushort best = reference;
        uint bestDelta = uint.MaxValue;
        foreach (ushort key in _reorder.Keys)
        {
            uint delta = unchecked((ushort)(key - reference));
            if (delta < bestDelta)
            {
                bestDelta = delta;
                best = key;
            }
        }
        return best;
    }

    private void DropCurrentAu()
    {
        _auBuf.Clear();
        _auIsKeyframe = false;
        _currentAuTs = null;
        ResetFu();
    }

    private void DrainInOrder(List<VideoAccessUnit> emitted)
    {
        while (_nextSeq.HasValue && _reorder.TryGetValue(_nextSeq.Value, out var entry))
        {
            _reorder.Remove(_nextSeq.Value);

            if (_currentAuTs.HasValue && _currentAuTs.Value != entry.Ts && _auBuf.Count > 0)
            {
                FlushAu(_currentAuTs.Value, emitted);
            }
            _currentAuTs = entry.Ts;

            ProcessPayload(entry.Payload);

            if (entry.Marker && _auBuf.Count > 0)
            {
                FlushAu(entry.Ts, emitted);
            }

            _nextSeq = unchecked((ushort)(_nextSeq.Value + 1));
        }
    }

    private void FlushAu(uint ts, List<VideoAccessUnit> emitted)
    {
        emitted.Add(new VideoAccessUnit(
            VideoCodecKind.Hevc,
            [.. _auBuf],
            ts,
            _auIsKeyframe,
            CodedWidth,
            CodedHeight,
            Trim));
        _auBuf.Clear();
        _auIsKeyframe = false;
        // A fragmented NAL left unfinished belongs to the flushed AU; keeping it would prepend
        // stale bytes to the next fragment and corrupt that NAL.
        ResetFu();
    }

    private void ProcessPayload(byte[] payload)
    {
        if (payload.Length < 2) return;
        byte nType = NalType(payload[0]);
        switch (nType)
        {
            case NalAp:
                ResetFu();
                int off = 2;
                while (off + 2 <= payload.Length)
                {
                    int size = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(off, 2));
                    off += 2;
                    if (off + size > payload.Length)
                    {
                        // Truncated aggregation packet: the remaining NALs are gone, so the AU is
                        // incomplete and must be discarded rather than decoded as garbage.
                        _lossDetected = true;
                        DropCurrentAu();
                        return;
                    }
                    EmitNal(payload.AsSpan(off, size));
                    off += size;
                }
                break;

            case NalFu:
                if (payload.Length < 3) return;
                byte fuHdr = payload[2];
                bool start = (fuHdr & 0x80) != 0;
                bool end = (fuHdr & 0x40) != 0;
                byte fuType = (byte)(fuHdr & 0x3F);

                if (start)
                {
                    byte b0 = (byte)((payload[0] & 0x81) | (fuType << 1));
                    byte b1 = payload[1];
                    _fuBuf.Clear();
                    _fuBuf.Add(b0);
                    _fuBuf.Add(b1);
                    _fuBuf.AddRange(payload.AsSpan(3));
                    _fuActive = true;
                }
                else if (_fuActive)
                {
                    if (_fuBuf.Count + payload.Length - 3 > MaxFuBytes)
                    {
                        _lossDetected = true;
                        ResetFu();
                        return;
                    }
                    _fuBuf.AddRange(payload.AsSpan(3));
                }
                else
                {
                    return;
                }

                if (end && _fuActive)
                {
                    EmitNal([.. _fuBuf]);
                    ResetFu();
                }
                break;

            default:
                ResetFu();
                EmitNal(payload);
                break;
        }
    }

    private void EmitNal(ReadOnlySpan<byte> nal)
    {
        if (nal.Length < 2) return;
        byte t = NalType(nal[0]);

        switch (t)
        {
            case NalVps:
                Vps = nal.ToArray();
                _paramsEmittedSinceIrap = true;
                break;
            case NalSps:
                Sps = nal.ToArray();
                _paramsEmittedSinceIrap = true;
                if (TryParseHevcSpsDimensions(Sps, out uint w, out uint h, out var trim))
                {
                    CodedWidth = w;
                    CodedHeight = h;
                    Trim = trim;
                }
                break;
            case NalPps:
                Pps = nal.ToArray();
                _paramsEmittedSinceIrap = true;
                break;
        }

        if (IsIrap(t) && !_paramsEmittedSinceIrap)
        {
            if (Vps is not null) WriteAnnexB(Vps);
            if (Sps is not null) WriteAnnexB(Sps);
            if (Pps is not null) WriteAnnexB(Pps);
            _paramsEmittedSinceIrap = true;
        }

        if (t <= NalVclHigh && !IsIrap(t))
        {
            _paramsEmittedSinceIrap = false;
        }
        if (IsIrap(t))
        {
            _auIsKeyframe = true;
        }

        WriteAnnexB(nal);
    }

    private void WriteAnnexB(ReadOnlySpan<byte> nal)
    {
        if (_auBuf.Count + nal.Length + AnnexBStartCode.Length > MaxAuBytes)
        {
            // Runaway AU: drop it and ask for a keyframe instead of buffering without bound.
            _lossDetected = true;
            DropCurrentAu();
            return;
        }
        _auBuf.AddRange(AnnexBStartCode);
        _auBuf.AddRange(nal);
    }

    private void ResetFu()
    {
        _fuBuf.Clear();
        _fuActive = false;
    }

    private static byte NalType(byte headerByte0) => (byte)((headerByte0 >> 1) & 0x3F);
    private static bool IsIrap(byte t) => t is >= NalIrapLow and <= NalIrapHigh;

    private static bool IsSeqBefore(ushort a, ushort b)
    {
        ushort diff = unchecked((ushort)(b - a));
        return diff != 0 && diff < 0x8000;
    }

    public static bool TryParseHevcSpsDimensions(byte[] sps, out uint width, out uint height, out VideoFrameTrim trim)
    {
        width = 0;
        height = 0;
        trim = VideoFrameTrim.Zero;
        if (sps.Length <= 15) return false;

        byte[] rbsp = EbspToRbsp(sps.AsSpan(2));
        var br = new BitReader(rbsp);
        if (!br.TryReadBits(4, out _)) return false;
        if (!br.TryReadBits(3, out uint maxSubLayersMinus1)) return false;
        if (!br.TryReadBit(out _)) return false;

        if (!br.TryReadBits(32, out _) || !br.TryReadBits(32, out _) || !br.TryReadBits(24, out _) || !br.TryReadBits(8, out _))
        {
            return false;
        }

        var subProf = new bool[maxSubLayersMinus1];
        var subLvl = new bool[maxSubLayersMinus1];
        for (int i = 0; i < maxSubLayersMinus1; i++)
        {
            if (!br.TryReadBit(out uint p) || !br.TryReadBit(out uint l)) return false;
            subProf[i] = p != 0;
            subLvl[i] = l != 0;
        }
        if (maxSubLayersMinus1 > 0)
        {
            for (uint i = maxSubLayersMinus1; i < 8; i++)
            {
                if (!br.TryReadBits(2, out _)) return false;
            }
        }
        for (int i = 0; i < maxSubLayersMinus1; i++)
        {
            if (subProf[i] && (!br.TryReadBits(32, out _) || !br.TryReadBits(32, out _) || !br.TryReadBits(24, out _)))
            {
                return false;
            }
            if (subLvl[i] && !br.TryReadBits(8, out _))
            {
                return false;
            }
        }

        if (!br.TryReadUe(out _)) return false;
        if (!br.TryReadUe(out uint chromaFormat)) return false;
        uint separatePlane = 0;
        if (chromaFormat == 3 && !br.TryReadBit(out separatePlane)) return false;
        if (!br.TryReadUe(out width) || !br.TryReadUe(out height) || width == 0 || height == 0) return false;

        if (!br.TryReadBit(out uint confFlag)) return false;
        if (confFlag != 0)
        {
            if (!br.TryReadUe(out uint left) || !br.TryReadUe(out uint right) ||
                !br.TryReadUe(out uint top) || !br.TryReadUe(out uint bottom))
            {
                return false;
            }
            uint subW = separatePlane == 1 ? 1u : (chromaFormat is 1 or 2 ? 2u : 1u);
            uint subH = separatePlane == 1 ? 1u : (chromaFormat == 1 ? 2u : 1u);
            trim = new VideoFrameTrim(top * subH, left * subW, bottom * subH, right * subW);
        }
        return true;
    }

    private static byte[] EbspToRbsp(ReadOnlySpan<byte> ebsp)
    {
        var rbsp = new List<byte>(ebsp.Length);
        int zeros = 0;
        foreach (byte b in ebsp)
        {
            if (zeros == 2 && b == 0x03)
            {
                zeros = 0;
                continue;
            }
            rbsp.Add(b);
            zeros = b == 0 ? zeros + 1 : 0;
        }
        return [.. rbsp];
    }

    private ref struct BitReader
    {
        private readonly ReadOnlySpan<byte> _data;
        private int _bitPos;

        public BitReader(ReadOnlySpan<byte> data) => _data = data;

        public bool TryReadBit(out uint bit)
        {
            bit = 0;
            int byteIdx = _bitPos / 8;
            if (byteIdx >= _data.Length) return false;
            int bitIdx = 7 - (_bitPos % 8);
            bit = (uint)((_data[byteIdx] >> bitIdx) & 1);
            _bitPos++;
            return true;
        }

        public bool TryReadBits(int count, out uint val)
        {
            val = 0;
            for (int i = 0; i < count; i++)
            {
                if (!TryReadBit(out uint b)) return false;
                val = (val << 1) | b;
            }
            return true;
        }

        public bool TryReadUe(out uint val)
        {
            val = 0;
            int zeros = 0;
            while (true)
            {
                if (!TryReadBit(out uint b)) return false;
                if (b != 0) break;
                zeros++;
                if (zeros > 31) return false;
            }
            if (zeros == 0) return true;
            if (!TryReadBits(zeros, out uint suffix)) return false;
            val = (1u << zeros) - 1 + suffix;
            return true;
        }
    }
}

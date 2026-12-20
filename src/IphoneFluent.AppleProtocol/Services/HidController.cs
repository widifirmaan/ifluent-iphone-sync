using System.Buffers.Binary;
using System.Diagnostics;
using IphoneFluent.AppleProtocol.RemoteXpc;

namespace IphoneFluent.AppleProtocol.Services;

public enum HidButtonState : ulong
{
    Down = 1,
    Up = 2
}

public enum IndigoButtonKind
{
    Wake,
    PowerLock,
    Home,
    VolumeUp,
    VolumeDown,
    Mute,
    BrightnessUp,
    BrightnessDown,
    Eject
}

public readonly record struct TouchscreenContact(byte Identity, bool Touching, ushort X, ushort Y);

/// <summary>
/// Combines Indigo HID (buttons, keyboard) and UniversalHID (58-byte multitouch mainTouchscreen)
/// with coordinate transform and 1-attempt Auto-Unlock PIN execution.
/// </summary>
public sealed class HidController : IAsyncDisposable
{
    public const string IndigoRsdServiceName = "com.apple.coredevice.hid.indigo";
    public const string UniversalHidRsdServiceName = "com.apple.coredevice.hid.universalhidservice";

    public const ushort MainTouchscreenServiceId = 257;
    public const byte TouchscreenReportId = 0x09;
    public const byte StateContact = 0xC2;
    public const byte StateRelease = 0x02;

    public const int DefaultDimSteps = 6;
    public const int DefaultUndimSteps = 8;
    public const int LockHoldDurationMs = 70;
    public const int PostUndimSettleMs = 80;
    public const int LockDebounceMs = 600;

    public const ulong DefaultKeyboardServiceId = 0x1_0000_2001UL;
    public const ulong DefaultConsumerServiceId = 0x1_0000_2002UL;
    public const int IndigoFreshOpenSettleMs = 180;
    public const int KeyboardAttachSettleMs = 340;
    public const int ConsumerAttachSettleMs = 120;
    public const int TouchAuthSettleMs = 250;

    public const byte KeyLeftCtrl = 0xE0;
    public const byte KeyLeftShift = 0xE1;
    public const byte KeyLeftAlt = 0xE2;
    public const byte KeyLeftGui = 0xE3;
    public const byte KeyRightCtrl = 0xE4;
    public const byte KeyRightShift = 0xE5;
    public const byte KeyRightAlt = 0xE6;
    public const byte KeyRightGui = 0xE7;
    public const byte KeyCapsLock = 0x39;
    public const byte KeyEnter = 0x28;
    public const byte KeyEscape = 0x29;
    public const byte KeyBackspace = 0x2A;
    public const byte KeyTab = 0x2B;
    public const byte KeySpace = 0x2C;

    internal static readonly byte[] KeyboardReportDescriptor68B =
    [
        0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x05, 0x07, 0x19, 0xE0, 0x29, 0xE7, 0x15, 0x00, 0x25, 0x01,
        0x95, 0x08, 0x75, 0x01, 0x81, 0x02, 0x95, 0x01, 0x75, 0x08, 0x81, 0x01, 0x05, 0x07, 0x19, 0x00,
        0x29, 0xFF, 0x15, 0x00, 0x26, 0xFF, 0x00, 0x95, 0x06, 0x75, 0x08, 0x81, 0x00, 0x05, 0x08, 0x19,
        0x01, 0x29, 0x05, 0x15, 0x00, 0x25, 0x01, 0x95, 0x05, 0x75, 0x01, 0x91, 0x02, 0x95, 0x01, 0x75,
        0x03, 0x91, 0x01, 0xC0
    ];

    internal static readonly byte[] ConsumerControlReportDescriptor25B =
    [
        0x05, 0x0C, 0x09, 0x01, 0xA1, 0x01, 0x85, 0x02,
        0x19, 0x00, 0x2A, 0xFF, 0x02, 0x15, 0x00, 0x26, 0xFF, 0x02,
        0x75, 0x10, 0x95, 0x01, 0x81, 0x00, 0xC0
    ];

    private sealed class AtomicStateFlag
    {
        public int State;
    }

    private readonly IphoneSession? _session;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly SemaphoreSlim _touchLock = new(1, 1);
    private readonly HashSet<byte> _pressedKeyboardUsages = new();
    private readonly long _authReadyTickMs;
    private RemoteXpcClient _indigoXpc;
    private RemoteXpcClient _universalXpc;
    private ulong? _keyboardServiceId;
    private ulong? _consumerServiceId;
    private bool _universalKeyboardUnavailable;
    private bool _universalConsumerUnavailable;
    private bool _unlockAttemptedThisSession;
    private readonly AtomicStateFlag _screenDimFlag = new();
    private volatile bool _isLockedByController;
    private volatile bool _disposed;
    private long _lastLockSentTickMs;

    private HidController(
        RemoteXpcClient indigoXpc,
        RemoteXpcClient universalXpc,
        IphoneSession? session = null,
        bool startPumps = false,
        bool universalKeyboardUnavailable = false)
    {
        _indigoXpc = indigoXpc;
        _universalXpc = universalXpc;
        _session = session;
        _universalKeyboardUnavailable = universalKeyboardUnavailable;
        _authReadyTickMs = Environment.TickCount64 + TouchAuthSettleMs;
        if (startPumps)
        {
            _indigoXpc.StartBackgroundPump();
            _universalXpc.StartBackgroundPump();
        }
    }

    public bool IsScreenDimmed => Volatile.Read(ref _screenDimFlag.State) != 0;
    public bool IsLockedByController => _isLockedByController;

    public void ClearLockState() => _isLockedByController = false;

    internal static HidController CreateForTesting(
        Stream indigoStream,
        Stream universalStream,
        bool enableUniversalKeyboard = false) =>
        new(
            new RemoteXpcClient(indigoStream),
            new RemoteXpcClient(universalStream),
            session: null,
            startPumps: false,
            universalKeyboardUnavailable: !enableUniversalKeyboard);

    public static async Task<HidController> ConnectAsync(IphoneSession session, CancellationToken ct = default)
    {
        RemoteXpcClient? indigoXpc = null;
        RemoteXpcClient? uniXpc = null;
        try
        {
            var indigoStream = await session.OpenServiceStreamAsync(IndigoRsdServiceName, ct).ConfigureAwait(false);
            indigoXpc = new RemoteXpcClient(indigoStream);
            await indigoXpc.DoHandshakeAsync(ct).ConfigureAwait(false);
            indigoXpc.StartBackgroundPump();

            var uniStream = await session.OpenServiceStreamAsync(UniversalHidRsdServiceName, ct).ConfigureAwait(false);
            uniXpc = new RemoteXpcClient(uniStream);
            await uniXpc.DoHandshakeAsync(ct).ConfigureAwait(false);
            uniXpc.StartBackgroundPump();

            await Task.Delay(IndigoFreshOpenSettleMs, ct).ConfigureAwait(false);
            return new HidController(indigoXpc, uniXpc, session);
        }
        catch
        {
            if (uniXpc is not null)
            {
                await uniXpc.DisposeAsync().ConfigureAwait(false);
            }
            if (indigoXpc is not null)
            {
                await indigoXpc.DisposeAsync().ConfigureAwait(false);
            }
            throw;
        }
    }

    public static (ushort X, ushort Y) MapNormalizedToIos(double normX, double normY, int rotationDegrees)
    {
        double nx = Math.Clamp(normX, 0.0, 1.0);
        double ny = Math.Clamp(normY, 0.0, 1.0);
        (double ix, double iy) = ((rotationDegrees % 360 + 360) % 360) switch
        {
            90 => (ny, 1.0 - nx),
            180 => (1.0 - nx, 1.0 - ny),
            270 => (1.0 - ny, nx),
            _ => (nx, ny)
        };
        ushort ux = (ushort)Math.Clamp(Math.Round(ix * 65535.0), 0, 65535);
        ushort uy = (ushort)Math.Clamp(Math.Round(iy * 65535.0), 0, 65535);
        return (ux, uy);
    }

    public static byte[] BuildTouchscreenReport(byte state, ushort x, ushort y, ulong? timestamp48 = null)
    {
        byte[] r = new byte[58];
        r[0] = TouchscreenReportId;
        r[1] = 0x01; // contact count
        r[2] = 0x05; // max contacts
        r[3] = state;
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(4, 2), x);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(6, 2), y);
        r[40] = 0x02;

        ulong ts = timestamp48 ?? GetMonotonicMachTicks48();
        Span<byte> tsBytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(tsBytes, ts);
        tsBytes[..6].CopyTo(r.AsSpan(44, 6));
        return r;
    }

    public static byte[] BuildKeyboardReport39B(IReadOnlyCollection<byte> usages, ulong? timestamp48 = null)
    {
        byte[] report = new byte[39];
        report[0] = 0x01; // KEYBOARD_REPORT_ID
        foreach (byte u in usages)
        {
            if (u < 240)
            {
                report[1 + (u / 8)] |= (byte)(1 << (u % 8));
            }
        }

        ulong ts = timestamp48 ?? GetMonotonicMachTicks48();
        Span<byte> tsBytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(tsBytes, ts);
        tsBytes[..6].CopyTo(report.AsSpan(31, 6));
        return report;
    }

    public static byte[] BuildConsumerReport3B(ushort usage) =>
        [0x02, (byte)(usage & 0xFF), (byte)(usage >> 8)];

    private static readonly long TimestampOrigin = Stopwatch.GetTimestamp();
    private long _touchDownStopwatchTicks;
    private ulong _touchDownMachTicks;
    private ulong _lastTouchMachTicks;

    // HID report timestamps must use the phone's Mach absolute timebase (24 MHz ticks).
    // A wrong unit makes iOS scale every press duration: a normal tap becomes a long press.
    private static ulong GetMonotonicMachTicks48()
    {
        long delta = Stopwatch.GetTimestamp() - TimestampOrigin;
        ulong ticks = (ulong)(delta * (24_000_000.0 / Stopwatch.Frequency));
        return ticks & ((1UL << 48) - 1);
    }

    // A touch shorter than this is reported as a 40 ms contact so iOS classifies it as a tap
    // instead of a long press (UILongPressGestureRecognizer starts around 0.5 s).
    internal const long TapShortenThresholdMs = 420;
    internal const ulong TapReportedDurationTicks = 960000UL; // 40 ms @ 24 MHz

    internal static ulong ComputeReleaseTimestamp(ulong touchDownMach, ulong lastTouchMach, long elapsedMs, ulong nowMach)
    {
        if (elapsedMs >= 0 && elapsedMs < TapShortenThresholdMs)
        {
            const ulong mask = (1UL << 48) - 1;
            ulong shortened = (touchDownMach + TapReportedDurationTicks) & mask;
            // Wrap-aware signed diff: if the shortened release would precede the last sent sample,
            // reuse that sample so iOS never sees a backwards timestamp (which it treats as held).
            long diff = (long)((lastTouchMach - shortened) & mask);
            if (diff > 0 && diff < (1L << 47))
            {
                // Keep the release strictly after the last move sample so iOS never sees a
                // backwards/zero-dt lift (treats contact as still held -> ghost scroll/drag).
                return (lastTouchMach + 24_000UL) & mask; // +1 ms @ 24 MHz
            }
            return shortened & mask;
        }
        return nowMach & ((1UL << 48) - 1);
    }

    public async Task SendTouchAsync(bool touching, ushort x, ushort y, CancellationToken ct = default, bool isMove = false)
    {
        await _touchLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (touching)
            {
                _isLockedByController = false;
            }
            byte state = touching ? StateContact : StateRelease;
            ulong ts;
            if (touching)
            {
                ulong nowMach = GetMonotonicMachTicks48();
                if (_touchDownStopwatchTicks == 0 || !isMove)
                {
                    _touchDownStopwatchTicks = Stopwatch.GetTimestamp();
                    _touchDownMachTicks = nowMach;
                }
                ts = nowMach;
                _lastTouchMachTicks = ts;
            }
            else
            {
                if (_touchDownStopwatchTicks != 0)
                {
                    long elapsedMs = (long)((Stopwatch.GetTimestamp() - _touchDownStopwatchTicks) * 1000.0 / Stopwatch.Frequency);
                    ts = ComputeReleaseTimestamp(_touchDownMachTicks, _lastTouchMachTicks, elapsedMs, GetMonotonicMachTicks48());
                }
                else
                {
                    ts = GetMonotonicMachTicks48();
                }
                _touchDownStopwatchTicks = 0;
                _lastTouchMachTicks = ts;
            }
            byte[] report = BuildTouchscreenReport(state, x, y, ts);
            var msg = BuildUniversalSendXpc(report, MainTouchscreenServiceId);

            await SendChannelWithAutoHealAsync(isUniversal: true, msg, ct).ConfigureAwait(false);
        }
        finally
        {
            _touchLock.Release();
        }
    }

    public async Task SwipeAsync(ushort x1, ushort y1, ushort x2, ushort y2, int steps = 10, int stepDelayMs = 12, CancellationToken ct = default, int pauseBeforeReleaseMs = 0)
    {
        steps = Math.Max(2, steps);
        for (int i = 0; i <= steps; i++)
        {
            double t = (double)i / steps;
            ushort x = (ushort)Math.Round(x1 + (x2 - x1) * t);
            ushort y = (ushort)Math.Round(y1 + (y2 - y1) * t);
            await SendTouchAsync(true, x, y, ct, isMove: true).ConfigureAwait(false);
            if (stepDelayMs > 0) await Task.Delay(stepDelayMs, ct).ConfigureAwait(false);
        }
        if (pauseBeforeReleaseMs > 0)
        {
            // Send stationary contact samples at (x2, y2) before StateRelease so iOS UIScrollView
            // computes zero release velocity instead of launching an inertial fling from step N-1 -> N.
            int brakeSamples = Math.Clamp(pauseBeforeReleaseMs / 16, 2, 4);
            int brakeIntervalMs = Math.Max(12, pauseBeforeReleaseMs / brakeSamples);
            for (int b = 0; b < brakeSamples; b++)
            {
                await Task.Delay(brakeIntervalMs, ct).ConfigureAwait(false);
                await SendTouchAsync(true, x2, y2, ct, isMove: true).ConfigureAwait(false);
            }
        }
        await SendTouchAsync(false, x2, y2, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Navigates directly to the iPhone Home Screen via Consumer HID Home (0x0C / 0x0040)
    /// without executing any touchscreen swipe (preventing unwanted scrolling inside open apps).
    /// </summary>
    public Task GoHomeAsync(CancellationToken ct = default) =>
        PressButtonAsync(IndigoButtonKind.Home, holdMs: 45, ct);

    public Task SwipeHomeAsync(int rotationDegrees = 0, CancellationToken ct = default)
    {
        var start = MapNormalizedToIos(0.5, 0.99, rotationDegrees);
        var end = MapNormalizedToIos(0.5, 0.28, rotationDegrees);
        return SwipeAsync(start.X, start.Y, end.X, end.Y, steps: 8, stepDelayMs: 10, ct);
    }

    public Task SwipeUnlockFromBottomAsync(int rotationDegrees = 0, CancellationToken ct = default)
    {
        var start = MapNormalizedToIos(0.5, 0.985, rotationDegrees);
        var end = MapNormalizedToIos(0.5, 0.12, rotationDegrees);
        return SwipeAsync(start.X, start.Y, end.X, end.Y, steps: 12, stepDelayMs: 16, ct);
    }

    public Task SwipeBackAsync(int rotationDegrees = 0, CancellationToken ct = default)
    {
        var start = MapNormalizedToIos(0.01, 0.5, rotationDegrees);
        var end = MapNormalizedToIos(0.65, 0.5, rotationDegrees);
        return SwipeAsync(start.X, start.Y, end.X, end.Y, steps: 8, stepDelayMs: 10, ct);
    }

    public async Task PressButtonAsync(IndigoButtonKind button, int holdMs = 60, CancellationToken ct = default)
    {
        (ulong page, ulong usage) = button switch
        {
            IndigoButtonKind.Wake or IndigoButtonKind.Home => (0x0CUL, 0x0040UL),
            IndigoButtonKind.PowerLock => (0x0CUL, 0x0030UL),
            IndigoButtonKind.VolumeUp => (0x0CUL, 0x00E9UL),
            IndigoButtonKind.VolumeDown => (0x0CUL, 0x00EAUL),
            IndigoButtonKind.Mute => (0x0CUL, 0x00E2UL),
            IndigoButtonKind.BrightnessUp => (0x0CUL, 0x006FUL),
            IndigoButtonKind.BrightnessDown => (0x0CUL, 0x0070UL),
            IndigoButtonKind.Eject => (0x0CUL, 0x00B8UL),
            _ => (0x0CUL, 0x0040UL)
        };

        if (button is IndigoButtonKind.Wake or IndigoButtonKind.Home)
        {
            _isLockedByController = false;
        }
        else if (button == IndigoButtonKind.PowerLock)
        {
            holdMs = Math.Clamp(holdMs, 60, 85);
        }

        try
        {
            await SendConsumerButtonStateAsync(page, usage, HidButtonState.Down, ct).ConfigureAwait(false);
        }
        catch when (page == 0x0CUL)
        {
            await SendConsumerUniversalHidAsync((ushort)usage, isDown: true, ct).ConfigureAwait(false);
        }
        try
        {
            if (holdMs > 0) await Task.Delay(holdMs, ct).ConfigureAwait(false);
        }
        finally
        {
            // Always release the button, even when cancelled during the hold delay, so the
            // iPhone never sees a stuck Power/Volume/Brightness button.
            try
            {
                await SendConsumerButtonStateAsync(page, usage, HidButtonState.Up, CancellationToken.None).ConfigureAwait(false);
            }
            catch when (page == 0x0CUL)
            {
                try { await SendConsumerUniversalHidAsync((ushort)usage, isDown: false, CancellationToken.None).ConfigureAwait(false); } catch { }
            }
            catch
            {
            }
        }

        if (button == IndigoButtonKind.PowerLock)
        {
            _isLockedByController = !_isLockedByController;
        }
    }

    public async Task PressButtonsTogetherAsync(IReadOnlyList<IndigoButtonKind> buttons, int holdMs = 70, CancellationToken ct = default)
    {
        if (buttons.Count == 0) return;
        var codes = new List<(ulong Page, ulong Usage)>();
        foreach (var b in buttons)
        {
            ulong usage = b switch
            {
                IndigoButtonKind.Wake => 0x0040UL,
                IndigoButtonKind.PowerLock => 0x0030UL,
                IndigoButtonKind.VolumeUp => 0x00E9UL,
                IndigoButtonKind.VolumeDown => 0x00EAUL,
                IndigoButtonKind.BrightnessUp => 0x006FUL,
                IndigoButtonKind.BrightnessDown => 0x0070UL,
                _ => 0UL,
            };
            if (usage != 0) codes.Add((0x0CUL, usage));
        }
        if (codes.Count == 0) return;
        int pressed = 0;
        try
        {
            for (; pressed < codes.Count; pressed++)
            {
                await SendIndigoButtonAsync(codes[pressed].Page, codes[pressed].Usage, HidButtonState.Down, ct).ConfigureAwait(false);
            }
            if (holdMs > 0) await Task.Delay(holdMs, ct).ConfigureAwait(false);
        }
        finally
        {
            for (int i = pressed - 1; i >= 0; i--)
            {
                try { await SendIndigoButtonAsync(codes[i].Page, codes[i].Usage, HidButtonState.Up, CancellationToken.None).ConfigureAwait(false); } catch { }
            }
        }
    }

    /// <summary>
    /// Restores brightness first if dimmed (waiting <paramref name="postUndimSettleMs"/>), then sends
    /// a crisp 70 ms Consumer PowerLock tap (0x0C / 0x0030) with a 600 ms anti-Siri debounce.
    /// </summary>
    public async Task<bool> LockScreenAsync(
        int holdMs = LockHoldDurationMs,
        int postUndimSettleMs = PostUndimSettleMs,
        int postLockSettleMs = 60,
        bool respectDebounce = true,
        bool force = false,
        CancellationToken ct = default)
    {
        if (!force && _isLockedByController && !IsScreenDimmed)
        {
            return false;
        }

        if (respectDebounce && !TryAcquireLockDebounce())
        {
            return false;
        }

        try
        {
            bool restoredBrightness = await UndimScreenAsync(ct: ct).ConfigureAwait(false);
            if (restoredBrightness && postUndimSettleMs > 0)
            {
                await Task.Delay(postUndimSettleMs, ct).ConfigureAwait(false);
            }

            int clampedHold = Math.Clamp(holdMs, 60, 85);
            bool sentIndigo = false;
            try
            {
                await SendIndigoButtonAsync(0x0CUL, 0x0030UL, HidButtonState.Down, ct).ConfigureAwait(false);
                sentIndigo = true;
            }
            catch when (!ct.IsCancellationRequested)
            {
            }
            if (!sentIndigo)
            {
                await SendConsumerUniversalHidAsync(0x0030, isDown: true, ct).ConfigureAwait(false);
            }
            try
            {
                if (clampedHold > 0) await Task.Delay(clampedHold, ct).ConfigureAwait(false);
            }
            finally
            {
                // Always lift the Power button, even on cancellation, so it never sticks.
                if (sentIndigo)
                {
                    try { await SendIndigoButtonAsync(0x0CUL, 0x0030UL, HidButtonState.Up, CancellationToken.None).ConfigureAwait(false); } catch { }
                }
                else
                {
                    try { await SendConsumerUniversalHidAsync(0x0030, isDown: false, CancellationToken.None).ConfigureAwait(false); } catch { }
                }
            }

            _isLockedByController = true;
            if (postLockSettleMs > 0)
            {
                await Task.Delay(postLockSettleMs, ct).ConfigureAwait(false);
            }
            return true;
        }
        catch
        {
            if (respectDebounce)
            {
                Interlocked.Exchange(ref _lastLockSentTickMs, 0);
            }
            throw;
        }
    }

    private bool TryAcquireLockDebounce()
    {
        long now = Environment.TickCount64;
        if (now <= 0) now = 1;
        while (true)
        {
            long prev = Interlocked.Read(ref _lastLockSentTickMs);
            if (prev > 0 && now - prev < LockDebounceMs)
            {
                return false;
            }
            if (Interlocked.CompareExchange(ref _lastLockSentTickMs, now, prev) == prev)
            {
                return true;
            }
        }
    }

    /// <summary>
    /// Dims the physical iPhone screen via Consumer HID Brightness Down (0x0C / 0x0070) steps.
    /// Idempotent unless <paramref name="force"/> is true.
    /// </summary>
    public Task<bool> DimScreenAsync(
        int steps = DefaultDimSteps,
        bool force = false,
        int holdMs = 15,
        int pauseMs = 10,
        CancellationToken ct = default) =>
        RunIdempotentConsumerSequenceAsync(
            _screenDimFlag,
            enable: true,
            button: IndigoButtonKind.BrightnessDown,
            steps: Math.Clamp(steps, 1, 24),
            holdMs: holdMs,
            pauseMs: pauseMs,
            force: force,
            ct: ct);

    /// <summary>
    /// Restores the physical iPhone screen brightness via Consumer HID Brightness Up (0x0C / 0x006F)
    /// when dimmed during this session (idempotent guard prevents over-brightening).
    /// </summary>
    public Task<bool> UndimScreenAsync(
        int steps = DefaultUndimSteps,
        bool force = false,
        int holdMs = 15,
        int pauseMs = 10,
        CancellationToken ct = default) =>
        RunIdempotentConsumerSequenceAsync(
            _screenDimFlag,
            enable: false,
            button: IndigoButtonKind.BrightnessUp,
            steps: Math.Clamp(steps, 1, 16),
            holdMs: holdMs,
            pauseMs: pauseMs,
            force: force,
            ct: ct);

    private async Task<bool> RunIdempotentConsumerSequenceAsync(
        AtomicStateFlag flag,
        bool enable,
        IndigoButtonKind button,
        int steps,
        int holdMs,
        int pauseMs,
        bool force,
        CancellationToken ct)
    {
        int expected = enable ? 0 : 1;
        int target = enable ? 1 : 0;
        if (Interlocked.CompareExchange(ref flag.State, target, expected) != expected && !force)
        {
            return false;
        }
        if (force)
        {
            Volatile.Write(ref flag.State, target);
        }

        int sentSteps = 0;
        try
        {
            for (int i = 0; i < steps; i++)
            {
                await PressButtonAsync(button, holdMs, ct).ConfigureAwait(false);
                sentSteps++;
                if (pauseMs > 0 && i + 1 < steps)
                {
                    await Task.Delay(pauseMs, ct).ConfigureAwait(false);
                }
            }
            return true;
        }
        catch
        {
            // Any partial/failed sequence leaves the phone state uncertain; revert so the next
            // call retries instead of believing the target (dimmed/muted) was reached.
            if (sentSteps < steps)
            {
                Volatile.Write(ref flag.State, expected);
            }
            throw;
        }
    }

    public async Task SendKeyboardKeyAsync(byte hidUsageCode, HidButtonState state, CancellationToken ct = default)
    {
        bool sentUniversal = false;
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (state == HidButtonState.Down)
            {
                _isLockedByController = false;
                _pressedKeyboardUsages.Add(hidUsageCode);
            }
            else
            {
                _pressedKeyboardUsages.Remove(hidUsageCode);
            }

            if (!_universalKeyboardUnavailable)
            {
                sentUniversal = await TrySendUniversalKeyboardReportLockedAsync(_pressedKeyboardUsages, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _sendLock.Release();
        }

        if (!sentUniversal)
        {
            await SendIndigoKeyboardKeyAsync(hidUsageCode, state, ct).ConfigureAwait(false);
        }
    }

    public async Task SendKeyboardUsagesAsync(IReadOnlyCollection<byte> usages, CancellationToken ct = default)
    {
        bool sentUniversal = false;
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (usages.Count > 0)
            {
                _isLockedByController = false;
            }
            _pressedKeyboardUsages.Clear();
            foreach (byte u in usages)
            {
                _pressedKeyboardUsages.Add(u);
            }

            if (!_universalKeyboardUnavailable)
            {
                sentUniversal = await TrySendUniversalKeyboardReportLockedAsync(_pressedKeyboardUsages, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _sendLock.Release();
        }

        if (!sentUniversal)
        {
            if (usages.Count == 0)
            {
                return;
            }
            foreach (byte u in usages)
            {
                await SendIndigoKeyboardKeyAsync(u, HidButtonState.Down, ct).ConfigureAwait(false);
            }
        }
    }

    public Task ReleaseAllKeyboardKeysAsync(CancellationToken ct = default) =>
        SendKeyboardUsagesAsync([], ct);

    private Task SendIndigoKeyboardKeyAsync(byte hidUsageCode, HidButtonState state, CancellationToken ct)
    {
        var payload = new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["usageCode"] = XpcObject.UInt64(hidUsageCode),
            ["state"] = XpcObject.UInt64((ulong)state)
        };
        return SendIndigoEventAsync(
            "IndigoKeyboardButtonEvent",
            "com.apple.coredevice.feature.remote.hid.keyboard",
            payload,
            ct);
    }

    public async Task SendKeyboardTapAsync(byte hidUsageCode, bool withShift = false, bool withCmd = false, CancellationToken ct = default, int holdMs = 18)
    {
        if (withCmd) await SendKeyboardKeyAsync(KeyLeftGui, HidButtonState.Down, ct).ConfigureAwait(false);
        if (withShift) await SendKeyboardKeyAsync(KeyLeftShift, HidButtonState.Down, ct).ConfigureAwait(false);

        await SendKeyboardKeyAsync(hidUsageCode, HidButtonState.Down, ct).ConfigureAwait(false);
        await Task.Delay(Math.Max(8, holdMs), ct).ConfigureAwait(false);
        await SendKeyboardKeyAsync(hidUsageCode, HidButtonState.Up, ct).ConfigureAwait(false);

        if (withShift) await SendKeyboardKeyAsync(KeyLeftShift, HidButtonState.Up, ct).ConfigureAwait(false);
        if (withCmd) await SendKeyboardKeyAsync(KeyLeftGui, HidButtonState.Up, ct).ConfigureAwait(false);
    }

    public async Task TypeTextAsync(string text, CancellationToken ct = default)
    {
        foreach (char ch in text)
        {
            if (TryMapCharToHidUsage(ch, out byte usage, out bool shift))
            {
                await SendKeyboardTapAsync(usage, withShift: shift, withCmd: false, ct).ConfigureAwait(false);
                await Task.Delay(14, ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task<long> BarrierPingAsync(RemoteXpcClient xpc, CancellationToken ct)
    {
        try
        {
            long? rtt = await xpc.PingAndMeasureRttMsAsync(TimeSpan.FromMilliseconds(1800), ct).ConfigureAwait(false);
            return rtt ?? 0;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is IOException or TimeoutException or ObjectDisposedException)
        {
            return 0;
        }
    }

    private async Task<(long DownRttMs, long UpRttMs)> SendBarrierKeyboardTapAsync(byte hidUsageCode, bool withShift, int holdMs, CancellationToken ct)
    {
        RemoteXpcClient barrierXpc = _universalKeyboardUnavailable ? _indigoXpc : _universalXpc;

        if (withShift) await SendKeyboardKeyAsync(KeyLeftShift, HidButtonState.Down, ct).ConfigureAwait(false);
        await SendKeyboardKeyAsync(hidUsageCode, HidButtonState.Down, ct).ConfigureAwait(false);
        long downRtt = await BarrierPingAsync(barrierXpc, ct).ConfigureAwait(false);
        await Task.Delay(Math.Max(16, holdMs), ct).ConfigureAwait(false);
        await SendKeyboardKeyAsync(hidUsageCode, HidButtonState.Up, ct).ConfigureAwait(false);
        if (withShift) await SendKeyboardKeyAsync(KeyLeftShift, HidButtonState.Up, ct).ConfigureAwait(false);
        long upRtt = await BarrierPingAsync(barrierXpc, ct).ConfigureAwait(false);
        return (downRtt, upRtt);
    }

    /// <summary>
    /// Wakes the iPhone screen, swipes up past Face ID, and injects saved passcode digits.
    /// Uses HTTP/2 PING RTT barriers + adaptive pacing per key transition so Wi-Fi jitter/bursts never eat digits.
    /// Enforces a hard single-attempt-per-session limit to prevent iOS lockout timers.
    /// </summary>
    public async Task<bool> TryAutoUnlockWithPinAsync(
        string? pin,
        bool noPin,
        CancellationToken ct = default,
        Action<string>? diagnosticLog = null,
        bool allowRepeatAfterManualLock = false)
    {
        if ((!allowRepeatAfterManualLock && _unlockAttemptedThisSession) || noPin || string.IsNullOrWhiteSpace(pin))
        {
            return false;
        }
        _unlockAttemptedThisSession = true;
        _isLockedByController = false;

        string clean = new(pin.Where(c => !char.IsControl(c)).Take(32).ToArray());
        if (clean.Length == 0) return false;

        // 1. Pre-warm Magic Keyboard and clear any stale modifier/key state before waking Lock Screen.
        await PrewarmKeyboardSurfaceAsync(ct).ConfigureAwait(false);
        diagnosticLog?.Invoke($"[AutoUnlock] Prewarmed kbdSvc={_keyboardServiceId?.ToString() ?? "fallback"}");
        try { await ReleaseAllKeyboardKeysAsync(ct).ConfigureAwait(false); } catch when (!ct.IsCancellationRequested) { }

        // 2. Wake iPhone screen and wait for HTTP/2 PING ACK barrier so Wi-Fi RTT doesn't eat wake settle.
        await PressButtonAsync(IndigoButtonKind.Wake, holdMs: 65, ct).ConfigureAwait(false);
        long rttWake = await BarrierPingAsync(_indigoXpc, ct).ConfigureAwait(false);
        int wakeSettleMs = Math.Clamp(900 + (int)rttWake, 900, 1400);
        await Task.Delay(wakeSettleMs, ct).ConfigureAwait(false);

        // 3. Swipe up reliably and barrier-sync on UniversalHID while Face ID transitions to Passcode UI.
        await SwipeUnlockFromBottomAsync(0, ct).ConfigureAwait(false);
        long rttSwipe = await BarrierPingAsync(_universalXpc, ct).ConfigureAwait(false);
        long maxRtt = Math.Max(rttWake, rttSwipe);
        int keypadSettleMs = Math.Clamp(1550 + (int)Math.Min(700, maxRtt), 1550, 2250);
        diagnosticLog?.Invoke($"[AutoUnlock] wakeRtt={rttWake}ms (settle {wakeSettleMs}ms), swipeRtt={rttSwipe}ms (settle {keypadSettleMs}ms)");
        await Task.Delay(keypadSettleMs, ct).ConfigureAwait(false);

        // Bind SpringBoard Passcode view to Magic Keyboard using a harmless 0-attempt Backspace tap before digit 1.
        try
        {
            await ReleaseAllKeyboardKeysAsync(ct).ConfigureAwait(false);
            await SendBarrierKeyboardTapAsync(KeyBackspace, withShift: false, holdMs: 45, ct).ConfigureAwait(false);
            await Task.Delay(160, ct).ConfigureAwait(false);
        }
        catch when (!ct.IsCancellationRequested)
        {
        }

        // 4. Deliver each digit with per-edge HTTP/2 PING barrier, firm hold, and extra gap on repeated digits.
        int keyHoldMs = 55;
        int interDigitMs = Math.Clamp(115 + (int)(maxRtt / 2), 115, 200);
        char? prevChar = null;
        int digitIndex = 0;
        foreach (char ch in clean)
        {
            if (TryMapCharToHidUsage(ch, out byte usage, out bool shift))
            {
                if (prevChar == ch)
                {
                    await Task.Delay(65, ct).ConfigureAwait(false);
                }
                var (dRtt, uRtt) = await SendBarrierKeyboardTapAsync(usage, withShift: shift, holdMs: keyHoldMs, ct).ConfigureAwait(false);
                diagnosticLog?.Invoke($"[AutoUnlock] Digit #{++digitIndex} (usage=0x{usage:X2}) downRtt={dRtt}ms upRtt={uRtt}ms");
                await Task.Delay(interDigitMs, ct).ConfigureAwait(false);
                prevChar = ch;
            }
        }

        // Non-standard (or alphanumeric) passcodes require Enter to submit.
        bool isStandardNumeric = clean.All(char.IsAsciiDigit) && (clean.Length == 4 || clean.Length == 6);
        if (!isStandardNumeric)
        {
            await SendBarrierKeyboardTapAsync(KeyEnter, withShift: false, holdMs: keyHoldMs, ct).ConfigureAwait(false);
        }

        await BarrierPingAsync(_universalKeyboardUnavailable ? _indigoXpc : _universalXpc, ct).ConfigureAwait(false);
        return true;
    }

    public static bool TryMapCharToHidUsage(char ch, out byte usage, out bool needsShift)
    {
        needsShift = false;
        if (ch is >= 'a' and <= 'z')
        {
            usage = (byte)(0x04 + (ch - 'a'));
            return true;
        }
        if (ch is >= 'A' and <= 'Z')
        {
            usage = (byte)(0x04 + (ch - 'A'));
            needsShift = true;
            return true;
        }
        switch (ch)
        {
            case ' ': usage = KeySpace; return true;
            case '\n': case '\r': usage = KeyEnter; return true;
            case '\t': usage = KeyTab; return true;
        }

        const string plain = "1234567890-=[]\\;',./`";
        const string shift = "!@#$%^&*()_+{}|:\"<>?~";
        ReadOnlySpan<byte> codes =
        [
            0x1E, 0x1F, 0x20, 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27,
            0x2D, 0x2E, 0x2F, 0x30, 0x31, 0x33, 0x34, 0x36, 0x37, 0x38, 0x35
        ];

        int pIdx = plain.IndexOf(ch);
        if (pIdx >= 0)
        {
            usage = codes[pIdx];
            return true;
        }
        int sIdx = shift.IndexOf(ch);
        if (sIdx >= 0)
        {
            usage = codes[sIdx];
            needsShift = true;
            return true;
        }
        usage = 0;
        return false;
    }

    public static bool TryMapVirtualKeyToHidUsage(int vk, out byte usage)
    {
        if (vk is >= 0x41 and <= 0x5A) // A-Z
        {
            usage = (byte)(0x04 + (vk - 0x41));
            return true;
        }
        if (vk is >= 0x31 and <= 0x39) // 1-9
        {
            usage = (byte)(0x1E + (vk - 0x31));
            return true;
        }
        usage = vk switch
        {
            0x30 => 0x27, // 0
            0x0D => KeyEnter,
            0x1B => KeyEscape,
            0x08 => KeyBackspace,
            0x09 => KeyTab,
            0x14 => KeyCapsLock,
            0x20 => KeySpace,
            0x21 => 0x4B, // PageUp
            0x22 => 0x4E, // PageDown
            0x23 => 0x4D, // End
            0x24 => 0x4A, // Home
            0x25 => 0x50, // Left
            0x26 => 0x52, // Up
            0x27 => 0x4F, // Right
            0x28 => 0x51, // Down
            0x2D => 0x49, // Insert
            0x2E => 0x4C, // Delete
            0x10 or 0xA0 => KeyLeftShift,
            0xA1 => KeyRightShift,
            0x11 or 0xA2 => KeyLeftCtrl,
            0xA3 => KeyRightCtrl,
            0x12 or 0xA4 => KeyLeftAlt,
            0xA5 => KeyRightAlt,
            0x5B => KeyLeftGui,
            0x5C => KeyRightGui,
            >= 0x60 and <= 0x69 => vk == 0x60 ? (byte)0x62 : (byte)(0x59 + (vk - 0x61)), // Numpad 0..9
            0x6A => 0x55, // Numpad *
            0x6B => 0x57, // Numpad +
            0x6D => 0x56, // Numpad -
            0x6E => 0x63, // Numpad .
            0x6F => 0x54, // Numpad /
            >= 0x70 and <= 0x7B => (byte)(0x3A + (vk - 0x70)), // F1..F12
            0xBD => 0x2D, // -_
            0xBB => 0x2E, // =+
            0xDB => 0x2F, // [{
            0xDD => 0x30, // ]}
            0xDC => 0x31, // \|
            0xBA => 0x33, // ;:
            0xDE => 0x34, // '"
            0xC0 => 0x35, // `~
            0xBC => 0x36, // ,<
            0xBE => 0x37, // .>
            0xBF => 0x38, // /?
            _ => 0
        };
        return usage != 0;
    }

    private Task SendConsumerButtonStateAsync(ulong page, ulong code, HidButtonState state, CancellationToken ct) =>
        SendIndigoButtonAsync(page, code, state, ct);

    private async Task SendConsumerUniversalHidAsync(ushort usage, bool isDown, CancellationToken ct)
    {
        if (_universalConsumerUnavailable)
        {
            return;
        }

        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_universalXpc.IsFaulted && _session is not null)
            {
                await ReopenUniversalLockedAsync(ct).ConfigureAwait(false);
            }

            ulong? svcId = await EnsureConsumerSurfaceLockedAsync(ct).ConfigureAwait(false);
            if (!svcId.HasValue)
            {
                return;
            }

            byte[] report = BuildConsumerReport3B(isDown ? usage : (ushort)0);
            var msg = BuildUniversalSendXpc(report, svcId.Value);
            try
            {
                await _universalXpc.SendObjectAsync(msg, expectReply: false, ct).ConfigureAwait(false);
            }
            catch when (_session is not null && !ct.IsCancellationRequested)
            {
                await ReopenUniversalLockedAsync(ct).ConfigureAwait(false);
                ulong? reopenedId = await EnsureConsumerSurfaceLockedAsync(ct).ConfigureAwait(false);
                if (reopenedId.HasValue)
                {
                    await _universalXpc.SendObjectAsync(BuildUniversalSendXpc(report, reopenedId.Value), expectReply: false, ct)
                        .ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task<bool> TrySendUniversalKeyboardReportLockedAsync(IReadOnlyCollection<byte> usages, CancellationToken ct)
    {
        try
        {
            if (_universalXpc.IsFaulted && _session is not null)
            {
                await ReopenUniversalLockedAsync(ct).ConfigureAwait(false);
            }

            ulong? svcId = await EnsureKeyboardSurfaceLockedAsync(ct).ConfigureAwait(false);
            if (!svcId.HasValue)
            {
                return false;
            }

            byte[] report = BuildKeyboardReport39B(usages, GetMonotonicMachTicks48());
            try
            {
                await _universalXpc.SendObjectAsync(BuildUniversalSendXpc(report, svcId.Value), expectReply: false, ct)
                    .ConfigureAwait(false);
                return true;
            }
            catch when (_session is not null && !ct.IsCancellationRequested)
            {
                await ReopenUniversalLockedAsync(ct).ConfigureAwait(false);
                ulong? reopenedId = await EnsureKeyboardSurfaceLockedAsync(ct).ConfigureAwait(false);
                if (!reopenedId.HasValue)
                {
                    return false;
                }

                byte[] retryReport = BuildKeyboardReport39B(usages, GetMonotonicMachTicks48());
                await _universalXpc.SendObjectAsync(BuildUniversalSendXpc(retryReport, reopenedId.Value), expectReply: false, ct)
                    .ConfigureAwait(false);
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException)
        {
            return false;
        }
    }

    public async Task PrewarmKeyboardSurfaceAsync(CancellationToken ct = default)
    {
        if (_disposed || _universalKeyboardUnavailable)
        {
            return;
        }
        try { await _sendLock.WaitAsync(ct).ConfigureAwait(false); }
        catch (ObjectDisposedException) { return; }
        try
        {
            if (!_universalKeyboardUnavailable)
            {
                await EnsureKeyboardSurfaceLockedAsync(ct).ConfigureAwait(false);
                // Send a harmless key press/release so iOS treats this as a hardware keyboard
                // and hides the on-screen keyboard. Preserve any currently held keys in both reports.
                try
                {
                    var held = new HashSet<byte>(_pressedKeyboardUsages);
                    held.Add(0xE5);
                    await TrySendUniversalKeyboardReportLockedAsync(held, ct).ConfigureAwait(false);
                    await Task.Delay(50, ct).ConfigureAwait(false);
                    await TrySendUniversalKeyboardReportLockedAsync(_pressedKeyboardUsages, ct).ConfigureAwait(false);
                }
                catch { }
            }
        }
        finally
        {
            try { _sendLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    /// <summary>
    /// Re-sends an empty hardware-keyboard report. iOS drops the "external keyboard attached"
    /// state after a period without reports and then shows the on-screen keyboard again, so the
    /// caller pulses this while mirroring is live.
    /// </summary>
    public async Task PulseKeyboardPresenceAsync(CancellationToken ct = default)
    {
        if (_disposed || _universalKeyboardUnavailable)
        {
            return;
        }
        try { await _sendLock.WaitAsync(ct).ConfigureAwait(false); }
        catch (ObjectDisposedException) { return; }
        try
        {
            if (!_universalKeyboardUnavailable)
            {
                // Re-send the currently held keys, not an empty report: a pulse between Down and
                // Up would otherwise release a held digit/modifier mid-sequence.
                await TrySendUniversalKeyboardReportLockedAsync(_pressedKeyboardUsages, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            try { _sendLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private async Task<ulong?> EnsureKeyboardSurfaceLockedAsync(CancellationToken ct)
    {
        if (_keyboardServiceId.HasValue)
        {
            return _keyboardServiceId.Value;
        }
        if (_universalKeyboardUnavailable)
        {
            return null;
        }

        await WaitAuthSettleAsync(ct).ConfigureAwait(false);
        try
        {
            if (_universalXpc.IsFaulted && _session is not null)
            {
                await ReopenUniversalLockedAsync(ct).ConfigureAwait(false);
            }
            var req = BuildCreateVirtualHidServiceXpc(
                usagePage: 1,
                usage: 6,
                vendorId: 0x05AC,
                productId: 0x0250,
                manufacturer: "Apple Inc.",
                product: "Magic Keyboard",
                reportDescriptor: KeyboardReportDescriptor68B,
                serviceId: DefaultKeyboardServiceId);

            await _universalXpc.SendObjectAsync(req, expectReply: true, ct).ConfigureAwait(false);
            var reply = await _universalXpc.ReceiveAsync(TimeSpan.FromMilliseconds(4000), ct).ConfigureAwait(false);
            ulong assigned = reply.Get("serviceID")?.AsUInt64() ?? DefaultKeyboardServiceId;
            await Task.Delay(KeyboardAttachSettleMs, ct).ConfigureAwait(false);
            _keyboardServiceId = assigned;
            return assigned;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && (ex is EndOfStreamException or IOException))
        {
            _universalKeyboardUnavailable = true;
            return null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && (ex is TimeoutException or OperationCanceledException))
        {
            // Internal ReceiveAsync timeout (not caller cancellation): the XPC client is faulted
            // and will be reopened on the next attempt; do not permanently disable the keyboard.
            return null;
        }
    }

    private async Task<ulong?> EnsureConsumerSurfaceLockedAsync(CancellationToken ct)
    {
        if (_consumerServiceId.HasValue)
        {
            return _consumerServiceId.Value;
        }
        if (_universalConsumerUnavailable)
        {
            return null;
        }

        await WaitAuthSettleAsync(ct).ConfigureAwait(false);
        try
        {
            if (_universalXpc.IsFaulted && _session is not null)
            {
                await ReopenUniversalLockedAsync(ct).ConfigureAwait(false);
            }
            var req = BuildCreateVirtualHidServiceXpc(
                usagePage: 0x0C,
                usage: 0x01,
                vendorId: 0x05AC,
                productId: 0x0251,
                manufacturer: "Apple Inc.",
                product: "Apple Consumer Control",
                reportDescriptor: ConsumerControlReportDescriptor25B,
                serviceId: DefaultConsumerServiceId);

            await _universalXpc.SendObjectAsync(req, expectReply: true, ct).ConfigureAwait(false);
            var reply = await _universalXpc.ReceiveAsync(TimeSpan.FromMilliseconds(3000), ct).ConfigureAwait(false);
            ulong assigned = reply.Get("serviceID")?.AsUInt64() ?? DefaultConsumerServiceId;
            await Task.Delay(ConsumerAttachSettleMs, ct).ConfigureAwait(false);
            _consumerServiceId = assigned;
            return assigned;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && (ex is EndOfStreamException or IOException))
        {
            _universalConsumerUnavailable = true;
            return null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && (ex is TimeoutException or OperationCanceledException))
        {
            // Internal ReceiveAsync timeout (not caller cancellation): the XPC client is faulted
            // and will be reopened on the next attempt; do not permanently disable the consumer control.
            return null;
        }
    }

    private async Task WaitAuthSettleAsync(CancellationToken ct)
    {
        long remaining = _authReadyTickMs - Environment.TickCount64;
        if (remaining > 0 && remaining <= TouchAuthSettleMs)
        {
            await Task.Delay((int)remaining, ct).ConfigureAwait(false);
        }
    }

    private static XpcObject BuildUniversalSendXpc(byte[] report, ulong serviceId) =>
        XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["featureIdentifier"] = XpcObject.String("com.apple.coredevice.feature.remote.universalhidservice"),
            ["messageType"] = XpcObject.String("Request"),
            ["payload"] = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
            {
                ["send"] = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
                {
                    ["_0"] = XpcObject.Data(report),
                    ["_1"] = XpcObject.UInt64(serviceId)
                })
            })
        });

    private static XpcObject BuildCreateVirtualHidServiceXpc(
        long usagePage,
        long usage,
        long vendorId,
        long productId,
        string manufacturer,
        string product,
        byte[] reportDescriptor,
        ulong serviceId)
    {
        static XpcObject Wrap(string key, XpcObject inner) =>
            XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal) { [key] = inner });

        var usagePairCodable = Wrap("dictionary", XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["DeviceUsage"] = Wrap("int", XpcObject.Int64(usage)),
            ["DeviceUsagePage"] = Wrap("int", XpcObject.Int64(usagePage))
        }));

        var storage = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["Manufacturer"] = Wrap("string", XpcObject.String(manufacturer)),
            ["Product"] = Wrap("string", XpcObject.String(product)),
            ["ProductID"] = Wrap("int", XpcObject.Int64(productId)),
            ["VendorID"] = Wrap("int", XpcObject.Int64(vendorId)),
            ["PrimaryUsage"] = Wrap("int", XpcObject.Int64(usage)),
            ["PrimaryUsagePage"] = Wrap("int", XpcObject.Int64(usagePage)),
            ["DeviceUsagePairs"] = Wrap("array", XpcObject.Array([usagePairCodable])),
            ["Transport"] = Wrap("string", XpcObject.String("USB")),
            ["ReportDescriptor"] = Wrap("data", XpcObject.Data(reportDescriptor)),
            ["UniversalControlVirtualService"] = Wrap("bool", XpcObject.Bool(true)),
            ["_ServiceID"] = Wrap("uint", XpcObject.UInt64(serviceId))
        });

        var topPair = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["DeviceUsage"] = XpcObject.Int64(usage),
            ["DeviceUsagePage"] = XpcObject.Int64(usagePage)
        });

        var descDict = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["DeviceUsagePairs"] = XpcObject.Array([topPair]),
            ["PrimaryUsage"] = XpcObject.UInt64((ulong)usage),
            ["PrimaryUsagePage"] = XpcObject.UInt64((ulong)usagePage),
            ["Product"] = XpcObject.String(product),
            ["ProductID"] = XpcObject.Int64(productId),
            ["VendorID"] = XpcObject.Int64(vendorId),
            ["_CoreDevice_codablePropertyStorage"] = storage,
            ["_ServiceID"] = XpcObject.UInt64(serviceId)
        });

        return XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["featureIdentifier"] = XpcObject.String("com.apple.coredevice.feature.remote.universalhidservice"),
            ["messageType"] = XpcObject.String("Request"),
            ["payload"] = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
            {
                ["createService"] = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
                {
                    ["_0"] = descDict
                })
            })
        });
    }

    private async Task SendChannelWithAutoHealAsync(bool isUniversal, XpcObject msg, CancellationToken ct)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(HidController));
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed) throw new ObjectDisposedException(nameof(HidController));
            RemoteXpcClient xpc = isUniversal ? _universalXpc : _indigoXpc;
            if (xpc.IsFaulted && _session is not null)
            {
                if (isUniversal) await ReopenUniversalLockedAsync(ct).ConfigureAwait(false);
                else await ReopenIndigoLockedAsync(ct).ConfigureAwait(false);
                xpc = isUniversal ? _universalXpc : _indigoXpc;
            }

            try
            {
                await xpc.SendObjectAsync(msg, expectReply: false, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (_session is not null && !ct.IsCancellationRequested && ex is IOException or ObjectDisposedException or TimeoutException)
            {
                if (isUniversal) await ReopenUniversalLockedAsync(ct).ConfigureAwait(false);
                else await ReopenIndigoLockedAsync(ct).ConfigureAwait(false);
                xpc = isUniversal ? _universalXpc : _indigoXpc;
                await xpc.SendObjectAsync(msg, expectReply: false, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task ReopenUniversalLockedAsync(CancellationToken ct)
    {
        if (_session is null)
        {
            return;
        }

        RemoteXpcClient old = _universalXpc;
        _keyboardServiceId = null;
        _consumerServiceId = null;
        _universalKeyboardUnavailable = false;
        _universalConsumerUnavailable = false;
        Stream? freshStream = await _session.OpenServiceStreamAsync(UniversalHidRsdServiceName, ct).ConfigureAwait(false);
        RemoteXpcClient? fresh = null;
        try
        {
            fresh = new RemoteXpcClient(freshStream);
            freshStream = null;
            await fresh.DoHandshakeAsync(ct).ConfigureAwait(false);
            fresh.StartBackgroundPump();
            _universalXpc = fresh;
            fresh = null;
            await old.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            if (fresh is not null)
            {
                await fresh.DisposeAsync().ConfigureAwait(false);
            }
            else if (freshStream is not null)
            {
                await freshStream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task ReopenIndigoLockedAsync(CancellationToken ct)
    {
        if (_session is null)
        {
            return;
        }

        RemoteXpcClient old = _indigoXpc;
        Stream? freshStream = await _session.OpenServiceStreamAsync(IndigoRsdServiceName, ct).ConfigureAwait(false);
        RemoteXpcClient? fresh = null;
        try
        {
            fresh = new RemoteXpcClient(freshStream);
            freshStream = null;
            await fresh.DoHandshakeAsync(ct).ConfigureAwait(false);
            fresh.StartBackgroundPump();
            await Task.Delay(IndigoFreshOpenSettleMs, ct).ConfigureAwait(false);
            _indigoXpc = fresh;
            fresh = null;
            await old.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            if (fresh is not null)
            {
                await fresh.DisposeAsync().ConfigureAwait(false);
            }
            else if (freshStream is not null)
            {
                await freshStream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private Task SendIndigoButtonAsync(ulong page, ulong code, HidButtonState state, CancellationToken ct)
    {
        var payload = new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["state"] = XpcObject.UInt64((ulong)state),
            ["usagePage"] = XpcObject.UInt64(page),
            ["usageCode"] = XpcObject.UInt64(code)
        };
        return SendIndigoEventAsync(
            "IndigoButtonEvent",
            "com.apple.coredevice.feature.remote.hid.button",
            payload,
            ct);
    }

    private async Task SendIndigoEventAsync(
        string messageType,
        string featureId,
        Dictionary<string, XpcObject> payload,
        CancellationToken ct)
    {
        var msg = XpcObject.Dict(new Dictionary<string, XpcObject>(StringComparer.Ordinal)
        {
            ["messageType"] = XpcObject.String(messageType),
            ["payload"] = XpcObject.Dict(payload),
            ["featureIdentifier"] = XpcObject.String(featureId)
        });

        await SendChannelWithAutoHealAsync(isUniversal: false, msg, ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        // Wait for in-flight sends to finish before disposing the XPC clients, so concurrent
        // senders see a clean completion instead of ObjectDisposedException mid-write.
        bool sendLockTaken = false;
        bool touchLockTaken = false;
        // Lock order matches SendTouchAsync (touchLock -> sendLock) to avoid deadlock.
        try { touchLockTaken = await _touchLock.WaitAsync(TimeSpan.FromMilliseconds(300)).ConfigureAwait(false); } catch { }
        try { sendLockTaken = await _sendLock.WaitAsync(TimeSpan.FromMilliseconds(800)).ConfigureAwait(false); } catch { }
        await _indigoXpc.DisposeAsync().ConfigureAwait(false);
        await _universalXpc.DisposeAsync().ConfigureAwait(false);
        if (touchLockTaken)
        {
            _touchLock.Release();
        }
        if (sendLockTaken)
        {
            _sendLock.Release();
            _sendLock.Dispose();
        }
        // Dispose the touch lock too: without it a later DisposeAsync-style teardown leaks a
        // SemaphoreSlim wait handle. It is released above before disposal, so no waiter survives.
        _touchLock.Dispose();
    }
}

public enum ScrollActionKind
{
    None,
    BeginAndMove,
    Move,
    ResetRunwayAndMove,
    BrakeAndRelease
}

public readonly record struct ScrollStepCommand(
    ScrollActionKind Kind,
    double AnchorX,
    double FromY,
    double ToY,
    bool Horizontal = false);

/// <summary>
/// Converts high-frequency Windows Precision Trackpad deltas and discrete mouse-wheel notches
/// into a smooth, rate-capped continuous virtual finger drag with zero-velocity stationary braking.
/// </summary>
public sealed class TrackpadScrollPlanner
{
    // Wider drag runway so long flings need fewer finger-lifts.
    public const double RunwayMinY = 0.10;
    public const double RunwayMaxY = 0.90;
    public const double RunwayAnchorY = 0.50;
    // Trackpad wheel notch -> pixels; tuned so a typical 3-line notch moves roughly a list row.
    public const double ScrollDistancePerNotch = 0.075;
    // Slow, native-like pacing: one screen height takes ~45 ticks, and bursts cannot stack into
    // an accelerated "fast scroll".
    public const double MaxNormalizedStepPerTick = 0.022;
    public const double MaxPendingNotches = 1.5;
    public const int StartDeadzoneDelta = 6;
    // Release after this idle gap; the planner emits a zero-velocity brake so no fling follows.
    public const long IdleReleaseMs = 110;

    private bool _active;
    private double _anchorX = 0.50;
    private double _currentY = RunwayAnchorY;
    private double _pendingDelta;
    private int _idlePreStartDelta;
    private long _lastDeltaTickMs;

    public bool IsActive => _active;
    public double CurrentY => _currentY;
    public double AnchorX => _anchorX;

    public void AddWheelDelta(int delta, double normalizedX, long nowTickMs)
    {
        if (delta == 0)
        {
            return;
        }

        double clampedX = Math.Clamp(normalizedX, 0.16, 0.84);
        if (!_active)
        {
            if (nowTickMs - _lastDeltaTickMs > 90 || (_idlePreStartDelta != 0 && Math.Sign(delta) != Math.Sign(_idlePreStartDelta)))
            {
                _idlePreStartDelta = 0;
            }
            _lastDeltaTickMs = nowTickMs;
            _idlePreStartDelta += delta;
            if (Math.Abs(_idlePreStartDelta) < StartDeadzoneDelta)
            {
                return;
            }
            _pendingDelta = _idlePreStartDelta;
            _idlePreStartDelta = 0;
            _anchorX = clampedX;
            _currentY = RunwayAnchorY;
        }
        else
        {
            if (_pendingDelta != 0 && Math.Sign(delta) != Math.Sign(_pendingDelta))
            {
                _pendingDelta = 0;
            }
            _lastDeltaTickMs = nowTickMs;
            double maxDelta = MaxPendingNotches * 120.0;
            _pendingDelta = Math.Clamp(_pendingDelta + delta, -maxDelta, maxDelta);
            // Smoothly follow slight cursor X shifts without sudden lateral jumps
            _anchorX = _anchorX * 0.85 + clampedX * 0.15;
        }
    }

    public ScrollStepCommand Step(long nowTickMs)
    {
        if (!_active && Math.Abs(_pendingDelta) < 0.5)
        {
            return default;
        }

        if (Math.Abs(_pendingDelta) >= 0.5)
        {
            double rawNorm = (_pendingDelta / 120.0) * ScrollDistancePerNotch;
            double stepNorm = Math.Clamp(rawNorm, -MaxNormalizedStepPerTick, MaxNormalizedStepPerTick);
            double consumedDelta = (stepNorm / ScrollDistancePerNotch) * 120.0;
            _pendingDelta -= consumedDelta;
            if (Math.Abs(_pendingDelta) < 0.5)
            {
                _pendingDelta = 0;
            }

            if (!_active)
            {
                _active = true;
                double nextStart = Math.Clamp(RunwayAnchorY + stepNorm, RunwayMinY, RunwayMaxY);
                _currentY = nextStart;
                return new ScrollStepCommand(ScrollActionKind.BeginAndMove, _anchorX, RunwayAnchorY, nextStart);
            }

            double nextY = _currentY + stepNorm;
            if (nextY < RunwayMinY || nextY > RunwayMaxY)
            {
                double edgeY = Math.Clamp(_currentY, RunwayMinY, RunwayMaxY);
                double restartedY = Math.Clamp(RunwayAnchorY + stepNorm, RunwayMinY, RunwayMaxY);
                _currentY = restartedY;
                return new ScrollStepCommand(ScrollActionKind.ResetRunwayAndMove, _anchorX, edgeY, restartedY);
            }

            double prevY = _currentY;
            _currentY = nextY;
            return new ScrollStepCommand(ScrollActionKind.Move, _anchorX, prevY, nextY);
        }

        if (_active && nowTickMs - _lastDeltaTickMs >= IdleReleaseMs)
        {
            double endY = _currentY;
            _active = false;
            _currentY = RunwayAnchorY;
            _pendingDelta = 0;
            _idlePreStartDelta = 0;
            return new ScrollStepCommand(ScrollActionKind.BrakeAndRelease, _anchorX, endY, endY);
        }

        return default;
    }

    public ScrollStepCommand? CancelActive()
    {
        _pendingDelta = 0;
        _idlePreStartDelta = 0;
        if (!_active)
        {
            return null;
        }
        double endY = _currentY;
        _active = false;
        _currentY = RunwayAnchorY;
        return new ScrollStepCommand(ScrollActionKind.BrakeAndRelease, _anchorX, endY, endY);
    }
}

namespace IphoneFluent.App.Services;

/// <summary>
/// Tracks Ctrl+V key presses that trigger a synthetic paste so the matching physical
/// key-up is swallowed, while stale entries expire if the key-up never arrives.
/// </summary>
public sealed class SyntheticPasteTracker
{
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromSeconds(5);

    private readonly long _ttlMs;
    private readonly object _sync = new();
    private int _pending;
    private long _lastPasteTickMs;

    public SyntheticPasteTracker(TimeSpan? ttl = null)
    {
        _ttlMs = (long)Math.Max(100, (ttl ?? DefaultTtl).TotalMilliseconds);
    }

    public int PendingCount
    {
        get
        {
            lock (_sync)
            {
                ExpireLocked(Environment.TickCount64);
                return _pending;
            }
        }
    }

    public void NoteSyntheticPaste() =>
        NoteSyntheticPaste(Environment.TickCount64);

    public void NoteSyntheticPaste(long nowMs)
    {
        lock (_sync)
        {
            ExpireLocked(nowMs);
            _pending++;
            _lastPasteTickMs = nowMs;
        }
    }

    /// <summary>Returns true when this physical key-up belongs to a pending synthetic paste.</summary>
    public bool TryConsumePhysicalKeyUp() => TryConsumePhysicalKeyUp(Environment.TickCount64);

    public bool TryConsumePhysicalKeyUp(long nowMs)
    {
        lock (_sync)
        {
            ExpireLocked(nowMs);
            if (_pending <= 0)
            {
                return false;
            }
            _pending--;
            return true;
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            _pending = 0;
            _lastPasteTickMs = 0;
        }
    }

    private void ExpireLocked(long nowMs)
    {
        if (_pending > 0 && nowMs - _lastPasteTickMs > _ttlMs)
        {
            _pending = 0;
        }
    }
}

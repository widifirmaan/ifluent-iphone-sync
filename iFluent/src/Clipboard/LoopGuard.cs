using System.Security.Cryptography;
using System.Text;

namespace IphoneFluent.Clipboard;

public enum ClipboardOrigin
{
    Pc,
    IPhone
}

public sealed class LoopGuard
{
    private const int MaxEntries = 16;
    private readonly TimeSpan _cooldown;
    private readonly object _gate = new();
    private readonly List<(string Hash, ClipboardOrigin Origin, DateTimeOffset At)> _entries = new();

    public LoopGuard(TimeSpan? cooldown = null)
    {
        _cooldown = cooldown ?? TimeSpan.FromSeconds(4);
    }

    public static string ComputePayloadHash(ReadOnlySpan<byte> payload, string kind)
    {
        byte[] prefix = Encoding.UTF8.GetBytes(kind + ":");
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hasher.AppendData(prefix);
        hasher.AppendData(payload);
        return Convert.ToHexString(hasher.GetHashAndReset());
    }

    public bool ShouldSuppressEcho(string hash, ClipboardOrigin incomingFrom, DateTimeOffset now)
    {
        lock (_gate)
        {
            PruneExpiredLocked(now);
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                var e = _entries[i];
                if (string.Equals(e.Hash, hash, StringComparison.Ordinal) &&
                    e.Origin != incomingFrom)
                {
                    return true;
                }
            }
            return false;
        }
    }

    public void RecordSync(string hash, ClipboardOrigin origin, DateTimeOffset now)
    {
        lock (_gate)
        {
            PruneExpiredLocked(now);
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_entries[i].Hash, hash, StringComparison.Ordinal) &&
                    _entries[i].Origin == origin)
                {
                    _entries.RemoveAt(i);
                }
            }
            _entries.Add((hash, origin, now));
            while (_entries.Count > MaxEntries)
            {
                _entries.RemoveAt(0);
            }
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _entries.Clear();
        }
    }

    private void PruneExpiredLocked(DateTimeOffset now)
    {
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            if ((now - _entries[i].At) > _cooldown)
            {
                _entries.RemoveAt(i);
            }
        }
    }
}

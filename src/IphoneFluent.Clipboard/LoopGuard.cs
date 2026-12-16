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
    private readonly TimeSpan _cooldown;
    private readonly object _gate = new();
    private string? _lastHash;
    private ClipboardOrigin _lastOrigin;
    private DateTimeOffset _lastAt;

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
            if (_lastHash is not null &&
                string.Equals(_lastHash, hash, StringComparison.Ordinal) &&
                _lastOrigin != incomingFrom &&
                (now - _lastAt) <= _cooldown)
            {
                return true;
            }
            return false;
        }
    }

    public void RecordSync(string hash, ClipboardOrigin origin, DateTimeOffset now)
    {
        lock (_gate)
        {
            _lastHash = hash;
            _lastOrigin = origin;
            _lastAt = now;
        }
    }
}

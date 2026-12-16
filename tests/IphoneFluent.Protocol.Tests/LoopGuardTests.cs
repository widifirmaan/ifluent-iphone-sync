using IphoneFluent.Clipboard;

namespace IphoneFluent.Protocol.Tests;

public class LoopGuardTests
{
    [Fact]
    public void SuppressesReverseOriginEchoWithinCooldown()
    {
        var guard = new LoopGuard(TimeSpan.FromSeconds(4));
        var now = DateTimeOffset.UtcNow;
        string hash = LoopGuard.ComputePayloadHash("hello"u8, "text");

        guard.RecordSync(hash, ClipboardOrigin.IPhone, now);

        Assert.True(guard.ShouldSuppressEcho(hash, ClipboardOrigin.Pc, now.AddSeconds(1)));
        Assert.False(guard.ShouldSuppressEcho(hash, ClipboardOrigin.IPhone, now.AddSeconds(1)));
        Assert.False(guard.ShouldSuppressEcho(hash, ClipboardOrigin.Pc, now.AddSeconds(5)));
    }
}

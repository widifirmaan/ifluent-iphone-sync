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

    [Fact]
    public void DualHashRecording_DoesNotOverwriteEarlierHash()
    {
        var guard = new LoopGuard(TimeSpan.FromSeconds(5));
        var now = DateTimeOffset.UtcNow;
        string fileHash = LoopGuard.ComputePayloadHash("raw-heic-bytes"u8, "file");
        string imgHash = LoopGuard.ComputePayloadHash("transcoded-png-bytes"u8, "image");

        guard.RecordSync(fileHash, ClipboardOrigin.IPhone, now);
        guard.RecordSync(imgHash, ClipboardOrigin.IPhone, now);

        Assert.True(guard.ShouldSuppressEcho(fileHash, ClipboardOrigin.Pc, now.AddSeconds(1)));
        Assert.True(guard.ShouldSuppressEcho(imgHash, ClipboardOrigin.Pc, now.AddSeconds(1)));
        Assert.False(guard.ShouldSuppressEcho(fileHash, ClipboardOrigin.Pc, now.AddSeconds(6)));
    }
}

using IphoneFluent.AppleProtocol.Plist;

namespace IphoneFluent.AppleProtocol.Lockdown;

// Interacts with Apple Mobile File Integrity (com.apple.amfi.lockdown) to check, reveal, enable, or accept Developer Mode on iOS 16+.
public sealed class AmfiClient : IAsyncDisposable, IDisposable
{
    public const string LockdownServiceName = "com.apple.amfi.lockdown";
    public const string RsdServiceName = "com.apple.amfi.lockdown.shim.remote";

    private readonly Stream _stream;

    public AmfiClient(Stream stream)
    {
        _stream = stream;
    }

    public Task RevealDeveloperModeOptionAsync(CancellationToken ct = default) =>
        SendActionAsync(0, "reveal", ct);

    public Task EnableDeveloperModeAsync(CancellationToken ct = default) =>
        SendActionAsync(1, "enable", ct);

    public Task AcceptDeveloperModeAsync(CancellationToken ct = default) =>
        SendActionAsync(2, "accept", ct);

    public async Task<bool> GetDeveloperModeStatusAsync(CancellationToken ct = default)
    {
        var req = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["action"] = PlistValue.Integer(3)
        });
        await LockdownClient.SendPlistAsync(_stream, req, ct).ConfigureAwait(false);
        var res = await LockdownClient.ReadPlistAsync(_stream, ct).ConfigureAwait(false);

        if (res.Get("success")?.AsBool() != true)
        {
            throw new LockdownException("AMFI action=3 did not return success=true.");
        }
        return res.Get("status")?.AsBool()
            ?? throw new LockdownException("AMFI action=3 response missing status boolean.");
    }

    private async Task SendActionAsync(int action, string opName, CancellationToken ct)
    {
        // Ported from pymobiledevice3 services/amfi.py (commit 64bbc80): responses carry an optional
        // "Error" string ("Device has a passcode set" blocks enable) and must report success=true.
        var req = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["action"] = PlistValue.Integer(action)
        });
        await LockdownClient.SendPlistAsync(_stream, req, ct).ConfigureAwait(false);
        var res = await LockdownClient.ReadPlistAsync(_stream, ct).ConfigureAwait(false);

        string? error = res.Get("Error")?.AsString();
        if (error is not null)
        {
            throw new LockdownException($"AMFI refused {opName}: {error}", error);
        }
        if (res.Get("success")?.AsBool() != true)
        {
            throw new LockdownException($"AMFI {opName} did not report success.");
        }
    }

    public void Dispose() => _stream.Dispose();

    public ValueTask DisposeAsync() => _stream.DisposeAsync();
}

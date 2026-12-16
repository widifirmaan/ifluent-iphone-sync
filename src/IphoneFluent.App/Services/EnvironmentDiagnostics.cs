using IphoneFluent.Media;

namespace IphoneFluent.App.Services;

public sealed record EnvironmentReport(
    bool UsbmuxAvailable,
    bool HevcAvailable,
    bool H264Available,
    bool VcRuntimeAvailable);

/// <summary>
/// Startup readiness checks for portable execution on clean Windows 10/11 PCs,
/// backed by <see cref="AppleProtocol.EnvironmentDiagnostics"/>.
/// </summary>
public static class EnvironmentDiagnostics
{
    public static async Task<EnvironmentReport> ProbeAsync(CancellationToken ct = default)
    {
        var status = await AppleProtocol.EnvironmentDiagnostics
            .ProbeAsync(CodecProbe.ProbeVideoDecoders, ct)
            .ConfigureAwait(false);
        return new EnvironmentReport(
            status.UsbReady,
            status.HevcDecoderAvailable,
            status.H264DecoderAvailable,
            status.VcRuntimeAvailable);
    }
}

using IphoneFluent.AppleProtocol;
using IphoneFluent.Media;

namespace iFluent.Services;

// Result of the startup readiness checks shown in Settings -> Requirement.
public sealed record EnvironmentReport(
    bool UsbmuxAvailable,
    bool HevcAvailable,
    bool H264Available,
    bool VcRuntimeAvailable);

// Probes usbmuxd, the Apple Mobile Device service, media decoders and the VC++ runtime.
public static class EnvironmentCheck
{
    public static async Task<EnvironmentReport> ProbeAsync(CancellationToken ct = default)
    {
        var status = await EnvironmentDiagnostics.ProbeAsync(CodecProbe.ProbeVideoDecoders, ct).ConfigureAwait(false);
        return new EnvironmentReport(
            status.UsbReady,
            status.HevcDecoderAvailable,
            status.H264DecoderAvailable,
            status.VcRuntimeAvailable);
    }
}

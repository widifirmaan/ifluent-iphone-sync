using iFluent.Services;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Usbmux;

namespace iFluent.Pages.Onboarding;

// USB onboarding: the modal workflow shown when an iPhone is plugged in via USB.
// Reset confirmation -> USB pairing flow (Trust, Wi-Fi sync, Developer Mode, RemotePairing, DDI, tunnel, Bluetooth) ->
// PIN prompt -> optional Tailscale prompt -> "unplug USB" -> automatic Wi-Fi connect after unplug.
public partial class OnboardingController
{
    private async Task<uint?> ResolveActiveUsbDeviceIdAsync(string udid, uint? fallbackId, CancellationToken ct)
    {
        Trace.Step("src/Pages/Onboarding/ResolveActiveUsbDeviceIdAsync.cs:13", "enter method");
        try
        {
            Trace.Step("src/Pages/Onboarding/ResolveActiveUsbDeviceIdAsync.cs:15", "enter try");
            await using var mux = await UsbmuxClient.ConnectAsync(ct: ct).ConfigureAwait(false);
            var devices = await mux.ListDevicesAsync(ct).ConfigureAwait(false);
            var match = devices.FirstOrDefault(d =>
                d.ConnectionKind == UsbmuxConnectionKind.Usb &&
                string.Equals(d.Udid, udid, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                Trace.Step("src/Pages/Onboarding/ResolveActiveUsbDeviceIdAsync.cs:22", "enter if");
                lock (_sync)
                {
                    Trace.Step("src/Pages/Onboarding/ResolveActiveUsbDeviceIdAsync.cs:24", "enter lock");
                    _activeUsbDeviceId = match.DeviceId;
                }
                return match.DeviceId;
            }
            return null;
        }
        catch (OperationCanceledException)
        {
            Trace.Step("src/Pages/Onboarding/ResolveActiveUsbDeviceIdAsync.cs:32", "enter catch");
            throw;
        }
        catch
        {
            Trace.Step("src/Pages/Onboarding/ResolveActiveUsbDeviceIdAsync.cs:36", "enter catch");
            lock (_sync)
            {
                Trace.Step("src/Pages/Onboarding/ResolveActiveUsbDeviceIdAsync.cs:38", "enter lock");
                return _activeUsbDeviceId ?? fallbackId;
            }
        }
    }
}

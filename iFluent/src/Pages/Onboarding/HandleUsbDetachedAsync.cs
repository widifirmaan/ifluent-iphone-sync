using iFluent.Services;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Usbmux;

namespace iFluent.Pages.Onboarding;

// USB onboarding: the modal workflow shown when an iPhone is plugged in via USB.
// Reset confirmation -> USB pairing flow (Trust, Wi-Fi sync, Developer Mode, RemotePairing, DDI, tunnel, Bluetooth) ->
// PIN prompt -> optional Tailscale prompt -> "unplug USB" -> automatic Wi-Fi connect after unplug.
public partial class OnboardingController
{
    // Proses ini menghubungkan ke Wi-Fi setelah kabel USB dicabut.
    // Jika record belum punya RemotePairing, proses berhenti; jika ada, tunggu 1.3 detik lalu coba 2x.
    private async Task<bool> HandleUsbDetachedAsync(string? udid)
    {
        Trace.Step("src/Pages/Onboarding/HandleUsbDetachedAsync.cs:15", "enter method");
        if (_app.IsShuttingDown || _app.LifetimeToken.IsCancellationRequested)
        {
            Trace.Step("src/Pages/Onboarding/HandleUsbDetachedAsync.cs:17", "enter if");
            return false;
        }

        Trace.Step("src/Pages/Onboarding/HandleUsbDetachedAsync.cs:21", "before await");
        await _app.Mirror.TeardownForOnboardingAsync(_app.LifetimeToken).ConfigureAwait(false);
        _app.Mirror.SetExternalStatus(ConnectionPhase.SearchingWifi, "USB unplugged. Activating wireless control...", 10);

        if (string.IsNullOrWhiteSpace(udid))
        {
            Trace.Step("src/Pages/Onboarding/HandleUsbDetachedAsync.cs:26", "enter if");
            return false;
        }

        var record = _app.Vault.LoadDevice(udid);
        if (record is null || record.RemotePairingIdentity is null)
        {
            Trace.Step("src/Pages/Onboarding/HandleUsbDetachedAsync.cs:32", "enter if");
            _app.Mirror.SetExternalStatus(ConnectionPhase.Idle, "USB unplugged before wireless pairing completed.", 0);
            return false;
        }

        // Allow iOS time to transition coredevice/remotepairingd listener onto Wi-Fi after unplug.
        try { await Task.Delay(1300, _app.LifetimeToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { return false; }

        Trace.Step("src/Pages/Onboarding/HandleUsbDetachedAsync.cs:41", "before await");
        await _app.Mirror.ConnectWifiRecordAsync(record, maxAttempts: 2).ConfigureAwait(false);
        return _app.Mirror.IsConnected;
    }
}

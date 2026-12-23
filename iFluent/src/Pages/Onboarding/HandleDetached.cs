using iFluent.Services;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Usbmux;

namespace iFluent.Pages.Onboarding;

// USB onboarding: the modal workflow shown when an iPhone is plugged in via USB.
// Reset confirmation -> USB pairing flow (Trust, Wi-Fi sync, Developer Mode, RemotePairing, DDI, tunnel, Bluetooth) ->
// PIN prompt -> optional Tailscale prompt -> "unplug USB" -> automatic Wi-Fi connect after unplug.
public partial class OnboardingController
{
    // Proses ini dipanggil saat iPhone dicabut dari USB.
    // Jika setup sudah selesai (readyForUnplugWifi), sesi Wi-Fi diaktifkan otomatis setelah jeda 1.3 detik.
    // Jika setup belum selesai, flow dibatalkan dan status kembali idle/error.
    public void HandleDetached(uint detachedDeviceId)
    {
        Trace.Step("src/Pages/Onboarding/HandleDetached.cs:16", "enter method");
        string? unpluggedUdid;
        bool readyForWifi;
        bool declined;
        CancellationTokenSource? ctsToCancel;

        lock (_sync)
        {
            Trace.Step("src/Pages/Onboarding/HandleDetached.cs:23", "enter lock");
            if (_activeUsbDeviceId != detachedDeviceId)
            {
                Trace.Step("src/Pages/Onboarding/HandleDetached.cs:25", "enter if");
                return;
            }
            unpluggedUdid = _activeUsbUdid;
            readyForWifi = _usbReadyForUnplugWifi;
            declined = _usbDeclinedOnCurrentPlug;
            ctsToCancel = _flowCts;

            _activeUsbDeviceId = null;
            _activeUsbUdid = null;
            _usbReadyForUnplugWifi = false;
            _usbDeclinedOnCurrentPlug = false;
            _flowCts = null;
        }

        if (readyForWifi)
        {
            Trace.Step("src/Pages/Onboarding/HandleDetached.cs:41", "enter if");
            _app.Log($"[USB] Unplugged DeviceID={detachedDeviceId}. Switching to Wi-Fi...");
            _ = Task.Run(async () =>
            {
                try
                {
                    Trace.Step("src/Pages/Onboarding/HandleDetached.cs:46", "enter try");
                    bool connected = await HandleUsbDetachedAsync(unpluggedUdid).ConfigureAwait(false);
                    if (!connected && !_app.IsShuttingDown)
                    {
                        Trace.Step("src/Pages/Onboarding/HandleDetached.cs:49", "enter if");
                        _app.Log("[USB] Post-unplug Wi-Fi handoff did not connect; leaving session idle.");
                    }
                }
                catch (OperationCanceledException)
                {
                    Trace.Step("src/Pages/Onboarding/HandleDetached.cs:54", "enter catch");
                }
                catch (Exception ex)
                {
                    Trace.Step("src/Pages/Onboarding/HandleDetached.cs:57", "enter catch");
                    _app.Log($"[USB] Post-unplug Wi-Fi handoff failed: {ex.Message}");
                    if (!_app.IsShuttingDown)
                    {
                        Trace.Step("src/Pages/Onboarding/HandleDetached.cs:60", "enter if");
                        _app.Mirror.SetExternalStatus(ConnectionPhase.Idle, string.Empty, 0);
                        _app.RaiseBanner($"Could not reconnect over Wi-Fi after USB unplug: {ex.Message}", BannerKind.Warning);
                    }
                }
            }, _app.LifetimeToken);
            return;
        }

        if (ctsToCancel is not null)
        {
            Trace.Step("src/Pages/Onboarding/HandleDetached.cs:70", "enter if");
            try { ctsToCancel.Cancel(); } catch { }
        }

        if (!declined && _app.Mirror.IsConnected == false && !_app.IsShuttingDown)
        {
            Trace.Step("src/Pages/Onboarding/HandleDetached.cs:76", "enter if");
            const string abortedMsg = "USB disconnected during pairing setup. Plug your iPhone back into USB to restart from the beginning.";
            _app.Mirror.SetExternalStatus(ConnectionPhase.Error, abortedMsg, 0);
            _app.RaiseBanner(abortedMsg, BannerKind.Warning);
        }
        _app.Log($"[USB] Unplugged DeviceID={detachedDeviceId} before setup completed; pairing failed and will restart cleanly when reconnected.");
    }
}

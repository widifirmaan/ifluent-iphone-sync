using iFluent.Services;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Usbmux;

namespace iFluent.Pages.Onboarding;

// USB onboarding: the modal workflow shown when an iPhone is plugged in via USB.
// Reset confirmation -> USB pairing flow (Trust, Wi-Fi sync, Developer Mode, RemotePairing, DDI, tunnel, Bluetooth) ->
// PIN prompt -> optional Tailscale prompt -> "unplug USB" -> automatic Wi-Fi connect after unplug.
public partial class OnboardingController
{
    private void AbortToIdle()
    {
        Trace.Step("src/Pages/Onboarding/AbortToIdle.cs:13", "enter method");
        lock (_sync)
        {
            Trace.Step("src/Pages/Onboarding/AbortToIdle.cs:16", "enter lock");
            _usbReadyForUnplugWifi = false;
            if (_activeUsbDeviceId is not null)
            {
                Trace.Step("src/Pages/Onboarding/AbortToIdle.cs:19", "enter if");
                _usbDeclinedOnCurrentPlug = true;
            }
        }
        _app.RefreshSavedDevices();
        _app.Mirror.SetExternalStatus(ConnectionPhase.Idle, string.Empty, 0);
    }
}

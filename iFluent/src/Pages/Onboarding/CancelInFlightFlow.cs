using iFluent.Services;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Usbmux;

namespace iFluent.Pages.Onboarding;

// USB onboarding: the modal workflow shown when an iPhone is plugged in via USB.
// Reset confirmation -> USB pairing flow (Trust, Wi-Fi sync, Developer Mode, RemotePairing, DDI, tunnel, Bluetooth) ->
// PIN prompt -> optional Tailscale prompt -> "unplug USB" -> automatic Wi-Fi connect after unplug.
public partial class OnboardingController
{
    public void CancelInFlightFlow(bool resetDeclinedFlag)
    {
        Trace.Step("src/Pages/Onboarding/CancelInFlightFlow.cs:13", "enter method");
        CancellationTokenSource? toCancel;
        lock (_sync)
        {
            Trace.Step("src/Pages/Onboarding/CancelInFlightFlow.cs:16", "enter lock");
            toCancel = _flowCts;
            _flowCts = null;
            _usbReadyForUnplugWifi = false;
            if (resetDeclinedFlag)
            {
                Trace.Step("src/Pages/Onboarding/CancelInFlightFlow.cs:21", "enter if");
                _usbDeclinedOnCurrentPlug = false;
                _activeUsbDeviceId = null;
                _activeUsbUdid = null;
            }
        }
        if (toCancel is not null)
        {
            Trace.Step("src/Pages/Onboarding/CancelInFlightFlow.cs:28", "enter if");
            try { toCancel.Cancel(); } catch { }
        }
    }
}

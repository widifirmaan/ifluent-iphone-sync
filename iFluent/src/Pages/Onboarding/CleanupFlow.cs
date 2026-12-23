using iFluent.Services;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Usbmux;

namespace iFluent.Pages.Onboarding;

// USB onboarding: the modal workflow shown when an iPhone is plugged in via USB.
// Reset confirmation -> USB pairing flow (Trust, Wi-Fi sync, Developer Mode, RemotePairing, DDI, tunnel, Bluetooth) ->
// PIN prompt -> optional Tailscale prompt -> "unplug USB" -> automatic Wi-Fi connect after unplug.
public partial class OnboardingController
{
    private void CleanupFlow(CancellationTokenSource flowCts)
    {
        Trace.Step("src/Pages/Onboarding/CleanupFlow.cs:13", "enter method");
        lock (_sync)
        {
            Trace.Step("src/Pages/Onboarding/CleanupFlow.cs:15", "enter lock");
            if (ReferenceEquals(_flowCts, flowCts))
            {
                Trace.Step("src/Pages/Onboarding/CleanupFlow.cs:17", "enter if");
                _flowCts = null;
            }
        }
        try { flowCts.Dispose(); } catch { }
    }
}

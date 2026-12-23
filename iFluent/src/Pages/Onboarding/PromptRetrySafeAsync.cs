using iFluent.Services;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Usbmux;

namespace iFluent.Pages.Onboarding;

// USB onboarding: the modal workflow shown when an iPhone is plugged in via USB.
// Reset confirmation -> USB pairing flow (Trust, Wi-Fi sync, Developer Mode, RemotePairing, DDI, tunnel, Bluetooth) ->
// PIN prompt -> optional Tailscale prompt -> "unplug USB" -> automatic Wi-Fi connect after unplug.
public partial class OnboardingController
{
    private Task<bool> PromptRetrySafeAsync(string title, string message, CancellationToken ct) =>
        _prompts is null || ct.IsCancellationRequested || _activeUsbDeviceId is null
            ? Task.FromResult(false)
            : _prompts.PromptActionRetryAsync(title, message, ct);
}

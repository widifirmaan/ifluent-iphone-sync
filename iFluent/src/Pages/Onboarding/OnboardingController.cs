using iFluent.Services;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Usbmux;

namespace iFluent.Pages.Onboarding;

// USB onboarding: the modal workflow shown when an iPhone is plugged in via USB.
// Reset confirmation -> USB pairing flow (Trust, Wi-Fi sync, Developer Mode, RemotePairing, DDI, tunnel, Bluetooth) ->
// PIN prompt -> optional Tailscale prompt -> "unplug USB" -> automatic Wi-Fi connect after unplug.
public partial class OnboardingController
{
    private readonly AppController _app;
    private readonly object _sync = new();
    private readonly OnboardingPrompts _prompts;
    private CancellationTokenSource? _flowCts;
    private Task? _flowTask;
    private uint? _activeUsbDeviceId;
    private string? _activeUsbUdid;
    private bool _usbReadyForUnplugWifi;
    private bool _usbDeclinedOnCurrentPlug;

    public OnboardingController(AppController app, OnboardingPrompts prompts)
    {
        Trace.Step("src/Pages/Onboarding/OnboardingController.cs:23", "enter method");
        _app = app;
        _prompts = prompts;
    }
}

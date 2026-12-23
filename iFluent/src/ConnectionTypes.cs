using IphoneFluent.AppleProtocol.Tunnel;
using IphoneFluent.AppleProtocol.RemoteXpc;

namespace IphoneFluent.AppleProtocol;

// Lifecycle phases shown by the mirroring/onboarding UI.
public enum ConnectionPhase
{
    Idle,
    UsbDetected,
    WaitingForTrust,
    ProvisioningWifiAndDdi,
    WaitingForPinSetup,
    ConnectedUsb,
    SearchingWifi,
    ConnectingWifi,
    ConnectedWifi,
    Error,
    WaitingForUsbUnplug
}

// Wireless connect preferences: local Wi-Fi is default; Tailscale is optional fallback or override.
public sealed record ConnectWirelessOptions(
    bool TailscaleEnabled = false,
    bool PreferTailscale = false,
    bool TailscaleOnly = false,
    string? OverrideTailscaleIp = null);

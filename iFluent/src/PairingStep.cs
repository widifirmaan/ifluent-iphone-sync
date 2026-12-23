using IphoneFluent.AppleProtocol.Lockdown;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.RemotePairing;
using IphoneFluent.AppleProtocol.RemoteXpc;
using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Tunnel;
using IphoneFluent.AppleProtocol.Usbmux;

namespace iFluent;

// USB provisioning steps, in execution order. Each step does one thing and throws ActionRequiredException when the user must act on the iPhone.
public enum PairingStep
{
    // Read or create the Lockdown pairing record (Trust prompt).
    PairingRecord,
    // Open an authenticated Lockdown session, repairing a stale record.
    LockdownSession,
    // Read DeviceName, ProductType, ProductVersion, ECID, BluetoothAddress.
    DeviceInfo,
    // Enable Wi-Fi sync so the iPhone stays reachable after unplug.
    WifiSync,
    // Ensure Developer Mode is ON.
    DeveloperMode,
    // Provision RemotePairing identity (AltIrk + keys) for wireless Pair-Verify.
    RemotePairing,
    // Mount the Developer Disk Image if needed.
    DeveloperDiskImage,
    // Open the USB CoreDevice tunnel and verify RSD.
    UsbTunnel,
    // Pair Windows Bluetooth Classic/BLE and wait for the ANCS GATT endpoint.
    Bluetooth
}

public sealed record PairingProgress(PairingStep Step, int Percent, string Message);

// A step needs a physical action from the user. The UI shows Title and UserMessage with a Retry button.
public sealed class ActionRequiredException : Exception
{
    public string Title { get; }
    public string UserMessage { get; }

    public ActionRequiredException(string title, string userMessage, Exception? innerException = null)
        : base(userMessage, innerException)
    {
        Trace.Step("src/PairingStep.cs:44", "enter method");
        Title = title;
        UserMessage = userMessage;
    }
}

public sealed partial class PairingFlow
{
    public const string CoreDeviceProxyServiceName = "com.apple.internal.devicecompute.CoreDeviceProxy";
    public const string RemotePairingLockdownServiceName = "com.apple.dt.remotepairingdeviced.lockdown";

    private readonly DeviceSecretVault _vault;
    private readonly string _hostName;
    private readonly IProgress<PairingProgress>? _progress;

    public event Action<PairingStep, string>? StepChanged;

    // -----------------------------------------------------------------
    // 1. Pairing record
    // -----------------------------------------------------------------

    // -----------------------------------------------------------------
    // 2. Lockdown session
    // -----------------------------------------------------------------

    // -----------------------------------------------------------------
    // 3. Device info
    // -----------------------------------------------------------------

    // -----------------------------------------------------------------
    // 4. Wi-Fi sync
    // -----------------------------------------------------------------

    // -----------------------------------------------------------------
    // 5. Developer Mode
    // -----------------------------------------------------------------

    // -----------------------------------------------------------------
    // 6. RemotePairing identity
    // -----------------------------------------------------------------

    // -----------------------------------------------------------------
    // 7-8. DDI + USB tunnel
    // -----------------------------------------------------------------

    // -----------------------------------------------------------------
    // Shared helpers
    // -----------------------------------------------------------------

    // -----------------------------------------------------------------
    // Step state
    // -----------------------------------------------------------------

    private sealed record UsbDeviceInfo(string Name, string ProductType, string ProductVersion, ulong Ecid, string? BluetoothMac);

    private sealed record UsbDevice(
        uint UsbDeviceId, string Udid, UsbDeviceInfo Info, LockdownClient Lockdown, PairingRecord Record);
}

// Result of a completed USB pairing flow.
public sealed record PairedUsbDevice(
    string Udid,
    string Name,
    string Model,
    string ProductVersion,
    ulong Ecid,
    string? BluetoothMac,
    UserspaceIpv6TunnelStack Tunnel,
    RsdHandshake Rsd);

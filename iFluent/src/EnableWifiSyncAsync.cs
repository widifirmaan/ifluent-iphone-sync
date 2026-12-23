using IphoneFluent.AppleProtocol.Lockdown;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.RemotePairing;
using IphoneFluent.AppleProtocol.RemoteXpc;
using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Tunnel;
using IphoneFluent.AppleProtocol.Usbmux;

namespace iFluent;

public sealed partial class PairingFlow
{
    private async Task EnableWifiSyncAsync(UsbDevice device, CancellationToken ct)
    {
        Trace.Step("src/EnableWifiSyncAsync.cs:14", "enter method");
        // Proses ini memanggil EnableWifiConnections agar iPhone tetap bisa dihubungi lewat Wi-Fi.
        // Jika gagal, user diminta unlock iPhone saat tersambung USB lalu klik Retry.
        Report(PairingStep.WifiSync, 25, $"Enabling Wi-Fi sync on {device.Info.Name}...");
        try
        {
            Trace.Step("src/EnableWifiSyncAsync.cs:19", "enter try");
            Trace.Step("src/EnableWifiSyncAsync.cs:20", "before await");
            await device.Lockdown.EnableWifiConnectionsAsync(true, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Trace.Step("src/EnableWifiSyncAsync.cs:23", "enter catch");
            throw new ActionRequiredException(
                "Enable Wi-Fi Sync Failed",
                $"Could not enable Wi-Fi sync on \"{device.Info.Name}\". Unlock your iPhone on USB and click Retry.",
                ex);
        }
    }
}

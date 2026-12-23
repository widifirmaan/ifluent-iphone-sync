using System.Collections.ObjectModel;
using System.Net.NetworkInformation;
using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Usbmux;
using Microsoft.UI.Dispatching;

namespace iFluent.Services;

// Application-level state shared by every page: vault, preferences, Tailscale, log, ANCS server, Bluetooth pairing.
// Owns the USB watcher loop and exposes settings/notification actions to the Settings and Notifications pages.
public partial class AppController
{
    private async Task RunUsbLoopAsync(CancellationToken ct)
    {
        Task<EnvironmentReport> envTask = RefreshEnvironmentAsync();
        _ = NotifyStartupEnvironmentAsync(envTask, ct);

        bool initialUsbPresent = false;
        try
        {
            await using var initMux = await UsbmuxClient.ConnectAsync(ct: ct).ConfigureAwait(false);
            var devices = await initMux.ListDevicesAsync(ct).ConfigureAwait(false);
            var firstUsb = devices.FirstOrDefault(d =>
                d.ConnectionKind == UsbmuxConnectionKind.Usb && !string.IsNullOrWhiteSpace(d.Udid));
            if (firstUsb is not null)
            {
                initialUsbPresent = true;
                Onboarding.HandleAttached(firstUsb.DeviceId, firstUsb.Udid);
            }
        }
        catch
        {
        }

        if (!initialUsbPresent)
        {
            var firstSaved = _vault.ListDevices().FirstOrDefault(d => d.RemotePairingIdentity is not null);
            if (firstSaved is not null)
            {
                Notifications.SetTargetDeviceHint(firstSaved.BluetoothMac, firstSaved.DeviceName);
                _ = Task.Run(() => Mirror.TryStartupSavedWifiAsync(ct), ct);
            }
            else
            {
            }
        }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var mux = await UsbmuxClient.ConnectAsync(ct: ct).ConfigureAwait(false);
                Log("[USB] Listening for iPhone plug-in / unplug events...");

                await foreach (var ev in mux.ListenAsync(ct).ConfigureAwait(false))
                {
                    if (ev is UsbmuxListenEvent.Attached attached &&
                        attached.Device.ConnectionKind == UsbmuxConnectionKind.Usb &&
                        !string.IsNullOrWhiteSpace(attached.Device.Udid))
                    {
                        Onboarding.HandleAttached(attached.Device.DeviceId, attached.Device.Udid);
                    }
                    else if (ev is UsbmuxListenEvent.Detached detached)
                    {
                        Onboarding.HandleDetached(detached.DeviceId);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Log($"[USB] usbmuxd offline ({ex.Message}); retrying in 4s...");
                try { await Task.Delay(4000, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            }
        }
    }
}

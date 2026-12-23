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
    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable || _isShuttingDown)
        {
            return;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                // Windows reports availability flaps during adapter/Wi-Fi/VPN re-negotiation.
                // Require sustained unavailability before tearing down a live wireless session.
                for (int check = 0; check < 4; check++)
                {
                    await Task.Delay(750).ConfigureAwait(false);
                    if (_isShuttingDown || NetworkInterface.GetIsNetworkAvailable())
                    {
                        return;
                    }
                }

                Log("[Network] Network connection lost; closing wireless session.");
                await Mirror.HandleConnectionLostAsync("network connection lost", "Wi-Fi/network connection lost. Disconnected from iPhone.")
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log($"[Network] Loss handler failed: {ex.Message}");
            }
        });
    }
}

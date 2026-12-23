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
    private async Task NotifyStartupEnvironmentAsync(Task<EnvironmentReport> envTask, CancellationToken ct)
    {
        try
        {
            EnvironmentReport env = await envTask.ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;

            if (!env.HevcAvailable)
            {
                RaiseBanner(
                    "HEVC decoder missing on this Windows PC. Install Microsoft 'HEVC Video Extensions' or ensure a supported GPU for iPhone screen mirroring.",
                    BannerKind.Warning);
            }
            if (!env.UsbmuxAvailable)
            {
                RaiseBanner(
                    "Apple Mobile Device Service (usbmuxd on 127.0.0.1:27015) is not running. Install Apple Devices / iTunes Driver to enable USB plug-in provisioning.",
                    BannerKind.Warning);
            }
        }
        catch
        {
        }
    }
}

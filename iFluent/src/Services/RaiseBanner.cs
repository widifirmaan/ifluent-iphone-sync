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
    public void RaiseBanner(string message, BannerKind kind)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            UiThread.Post(_ui, () => BannerNotification?.Invoke(message, kind));
        }
    }
}

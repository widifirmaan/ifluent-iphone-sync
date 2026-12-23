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
    private void OnRealtimeNotificationReceived(NotificationHistoryItem entry, string? cachedIconPath, bool isSilent)
    {
        if (_isShuttingDown || !_preferences.Current.ForwardNotificationsToWindows)
        {
            return;
        }
        if (!_winNotifier.TryShowToast(
                entry,
                cachedIconPath,
                isSilent,
                onActivated: () => UiThread.Post(_ui, () => NotificationActivationRequested?.Invoke(entry.AppIdentifier)),
                out string? err) &&
            !string.IsNullOrWhiteSpace(err))
        {
            Log($"[ANCS] Windows notification forward failed: {err}");
        }
    }
}

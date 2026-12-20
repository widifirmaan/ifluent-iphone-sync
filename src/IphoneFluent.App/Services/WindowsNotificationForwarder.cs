using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using IphoneFluent.AppleProtocol.Services.Ancs;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace IphoneFluent.App.Services;

/// <summary>
/// Forwards real-time iPhone ANCS notifications to native Windows 11 Action Center toasts
/// using per-user HKCU AppUserModelId registration so unpackaged single-file portable EXEs work cleanly.
/// </summary>
public sealed class WindowsNotificationForwarder
{
    public const string Aumid = "IphoneFluent.Controller";
    public const string AppDisplayName = "iPhone Fluent";
    public const string ToastGroup = "ancs";

    private readonly object _initSync = new();
    private volatile bool _registered;
    // WinRT toast objects must stay rooted until dismissed/failed or their Activated handler
    // can be collected before the user clicks the toast.
    private readonly ConcurrentDictionary<uint, ToastNotification> _activeToasts = new();

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    public void EnsureRegistered()
    {
        if (_registered) return;
        lock (_initSync)
        {
            if (_registered) return;
            try
            {
                _ = SetCurrentProcessExplicitAppUserModelID(Aumid);
                using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{Aumid}");
                key?.SetValue("DisplayName", AppDisplayName, RegistryValueKind.String);
                key?.SetValue("ShowInSettings", 1, RegistryValueKind.DWord);
                _registered = true;
            }
            catch
            {
                // Leave _registered = false or retry safely if registry is restricted.
            }
        }
    }

    public bool TryShowToast(
        NotificationHistoryItem item,
        string? iconPath,
        bool silent,
        Action? onActivated,
        out string? error)
    {
        error = null;
        try
        {
            EnsureRegistered();

            string xml = AncsForwardingPolicy.BuildToastXml(
                item.Title,
                item.Subtitle,
                item.Message,
                item.AppName,
                iconPath,
                silent);

            var doc = new XmlDocument();
            doc.LoadXml(xml);

            var toast = new ToastNotification(doc)
            {
                Tag = item.NotificationUid.ToString(CultureInfo.InvariantCulture),
                Group = ToastGroup,
                SuppressPopup = false
            };

            void RemoveThisToast()
            {
                // Only remove this exact toast: ANCS reuses UIDs, so a stale toast's event must
                // not drop the root of a newer toast registered under the same UID.
                ((System.Collections.Generic.ICollection<System.Collections.Generic.KeyValuePair<uint, ToastNotification>>)_activeToasts)
                    .Remove(new System.Collections.Generic.KeyValuePair<uint, ToastNotification>(item.NotificationUid, toast));
            }

            if (onActivated is not null)
            {
                toast.Activated += (_, _) =>
                {
                    RemoveThisToast();
                    try { onActivated(); } catch { }
                };
            }
            toast.Failed += (_, _) => RemoveThisToast();
            toast.Dismissed += (_, _) => RemoveThisToast();

            _activeToasts[item.NotificationUid] = toast;
            try
            {
                ToastNotificationManager.CreateToastNotifier(Aumid).Show(toast);
            }
            catch
            {
                RemoveThisToast();
                throw;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public void DismissToast(uint notificationUid)
    {
        _activeToasts.TryRemove(notificationUid, out _);
        try
        {
            ToastNotificationManager.History.Remove(
                notificationUid.ToString(CultureInfo.InvariantCulture),
                ToastGroup,
                Aumid);
        }
        catch
        {
        }
    }

    public void ClearDelivered()
    {
        // Do not drop roots for still-displayed toasts: their Activated handlers must survive
        // until Windows dismisses them. Only clear the history list.
        try
        {
            ToastNotificationManager.History.RemoveGroup(ToastGroup, Aumid);
        }
        catch
        {
        }
    }
}

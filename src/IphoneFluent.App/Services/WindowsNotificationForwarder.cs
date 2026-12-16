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
    private bool _registered;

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

            if (onActivated is not null)
            {
                toast.Activated += (_, _) =>
                {
                    try { onActivated(); } catch { }
                };
            }

            ToastNotificationManager.CreateToastNotifier(Aumid).Show(toast);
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
        try
        {
            ToastNotificationManager.History.RemoveGroup(ToastGroup, Aumid);
        }
        catch
        {
        }
    }
}

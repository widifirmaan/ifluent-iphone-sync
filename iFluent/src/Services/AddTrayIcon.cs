using System.Runtime.InteropServices;

namespace iFluent.Services;

// Win32 shell tray icon + window message hook for a single WinUI window.
// Subclasses the window proc to receive tray clicks, clipboard updates, minimize/restore and session end.
public partial class TrayIcon
{
    private void AddTrayIcon(string iconPath)
    {
        if (_trayIconAdded || _hwnd == 0) return;
        try
        {
            var nid = new NotifyIconData
            {
                cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
                hWnd = _hwnd,
                uID = TrayIconId,
                uFlags = NifMessage | NifIcon | NifTip,
                uCallbackMessage = WmTrayIcon,
                hIcon = _trayIconHandle = LoadImage(nint.Zero, iconPath, ImageIcon, 16, 16, LrLoadFromFile),
                szTip = "iPhone Fluent"
            };
            if (Shell_NotifyIcon(NimAdd, ref nid))
            {
                _trayIconAdded = true;
            }
            else if (_trayIconHandle != nint.Zero)
            {
                DestroyIcon(_trayIconHandle);
                _trayIconHandle = nint.Zero;
            }
        }
        catch
        {
        }
    }
}

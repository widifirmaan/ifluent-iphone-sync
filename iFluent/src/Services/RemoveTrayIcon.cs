using System.Runtime.InteropServices;

namespace iFluent.Services;

// Win32 shell tray icon + window message hook for a single WinUI window.
// Subclasses the window proc to receive tray clicks, clipboard updates, minimize/restore and session end.
public partial class TrayIcon
{
    public void RemoveTrayIcon()
    {
        if (!_trayIconAdded) return;
        try
        {
            var nid = new NotifyIconData
            {
                cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
                hWnd = _hwnd,
                uID = TrayIconId
            };
            Shell_NotifyIcon(NimDelete, ref nid);
            _trayIconAdded = false;
        }
        catch
        {
        }
        finally
        {
            if (_trayIconHandle != nint.Zero)
            {
                try { DestroyIcon(_trayIconHandle); } catch { }
                _trayIconHandle = nint.Zero;
            }
        }
    }
}

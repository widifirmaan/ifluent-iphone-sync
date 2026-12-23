using System.Runtime.InteropServices;

namespace iFluent.Services;

// Win32 shell tray icon + window message hook for a single WinUI window.
// Subclasses the window proc to receive tray clicks, clipboard updates, minimize/restore and session end.
public partial class TrayIcon
{
    private void ShowTrayContextMenu()
    {
        try
        {
            nint menu = CreatePopupMenu();
            AppendMenu(menu, MfString, TrayMenuShow, "Show");
            AppendMenu(menu, MfString, TrayMenuExit, "Exit");
            GetCursorPos(out TrayPoint pt);
            if (_hwnd != 0)
            {
                SetForegroundWindow(_hwnd);
            }
            uint cmd = TrackPopupMenu(menu, TpmReturnCmd, pt.X, pt.Y, 0, _hwnd, nint.Zero);
            DestroyMenu(menu);
            if (cmd == TrayMenuShow)
            {
                ShowRequested?.Invoke();
            }
            else if (cmd == TrayMenuExit)
            {
                ExitRequested?.Invoke();
            }
        }
        catch
        {
        }
    }
}

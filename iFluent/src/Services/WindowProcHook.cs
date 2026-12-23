using System.Runtime.InteropServices;

namespace iFluent.Services;

// Win32 shell tray icon + window message hook for a single WinUI window.
// Subclasses the window proc to receive tray clicks, clipboard updates, minimize/restore and session end.
public partial class TrayIcon
{
    private nint WindowProcHook(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WmTrayIcon:
            {
                uint mouseMsg = (uint)(lParam & 0xFFFF);
                if (mouseMsg == TrayCallbackLButtonUp)
                {
                    ShowRequested?.Invoke();
                }
                else if (mouseMsg == TrayCallbackRButtonUp)
                {
                    ShowTrayContextMenu();
                }
                return 0;
            }
            case WmClipboardUpdate:
                ClipboardUpdated?.Invoke();
                break;
            case WmSize:
                if ((int)wParam == SizeMinimized)
                {
                    MinimizedChanged?.Invoke(true);
                }
                else
                {
                    MinimizedChanged?.Invoke(false);
                }
                break;
            case WmQueryEndSession:
                SessionEnding?.Invoke();
                break;
            case WmEndSession:
                EndSessionConfirmed?.Invoke(wParam != 0);
                break;
        }
        return _prevWndProc != 0 ? CallWindowProc(_prevWndProc, hWnd, msg, wParam, lParam) : 0;
    }
}

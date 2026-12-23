using System.Runtime.InteropServices;

namespace iFluent.Services;

// Win32 shell tray icon + window message hook for a single WinUI window.
// Subclasses the window proc to receive tray clicks, clipboard updates, minimize/restore and session end.
public partial class TrayIcon
{
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RemoveTrayIcon();
        try
        {
            if (_hwnd != 0 && _prevWndProc != 0)
            {
                SetWindowLongPtr(_hwnd, GwlpWndProc, _prevWndProc);
                _prevWndProc = 0;
            }
        }
        catch
        {
        }
    }
}

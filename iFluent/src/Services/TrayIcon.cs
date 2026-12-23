using System.Runtime.InteropServices;

namespace iFluent.Services;

// Win32 shell tray icon + window message hook for a single WinUI window.
// Subclasses the window proc to receive tray clicks, clipboard updates, minimize/restore and session end.
public sealed partial class TrayIcon : IDisposable
{
    private const int WmTrayIcon = 0x0401;
    private const uint TrayCallbackLButtonUp = 0x0202;
    private const uint TrayCallbackRButtonUp = 0x0205;
    private const uint NimAdd = 0x00;
    private const uint NimDelete = 0x02;
    private const uint NifMessage = 0x01;
    private const uint NifIcon = 0x02;
    private const uint NifTip = 0x04;
    private const uint TrayIconId = 1;
    private const uint TrayMenuShow = 1001;
    private const uint TrayMenuExit = 1002;
    private const uint MfString = 0x0000;
    private const uint TpmReturnCmd = 0x0100;
    private const int GwlpWndProc = -4;
    private const uint WmQueryEndSession = 0x0011;
    private const uint WmEndSession = 0x0016;
    private const uint WmClipboardUpdate = 0x031D;
    private const uint WmSize = 0x0005;
    private const int SizeMinimized = 1;
    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x00000010;

    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    private static extern nint CallWindowProc(nint lpPrevWndFunc, nint hWnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct TrayPoint { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NotifyIconData pnid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint LoadImage(nint hInst, string lpszName, uint uType, int cxDesired, int cyDesired, uint fuLoad);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint hIcon);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out TrayPoint lpPoint);

    [DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(nint hMenu, uint uFlags, nuint uIDNewItem, string lpNewItem);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenu(nint hMenu, uint uFlags, int x, int y, int nReserved, nint hwnd, nint prcRect);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(nint hMenu);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);


    private readonly nint _hwnd;
    private nint _prevWndProc;
    private WndProcDelegate? _wndProcDelegate;
    private bool _trayIconAdded;
    private nint _trayIconHandle;
    private bool _disposed;

    public event Action? ShowRequested;
    public event Action? ExitRequested;
    public event Action? ClipboardUpdated;
    public event Action<bool>? MinimizedChanged;
    public event Action? SessionEnding;
    public event Action<bool>? EndSessionConfirmed;

    public TrayIcon(nint hwnd, string iconPath)
    {
        _hwnd = hwnd;
        if (_hwnd == 0)
        {
            return;
        }
        _wndProcDelegate = WindowProcHook;
        nint ptr = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate);
        _prevWndProc = SetWindowLongPtr(_hwnd, GwlpWndProc, ptr);
        AddTrayIcon(iconPath);
    }
}

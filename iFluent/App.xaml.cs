using System.Runtime.InteropServices;
using System.Text;
using iFluent.Services;
using Microsoft.UI.Xaml;

namespace iFluent;


public partial class App : Application
{
    private static AppController? s_controller;
    private static ConsoleCtrlDelegate? s_consoleCtrlHandler;
    private SingleInstanceGuard? _instanceGuard;
    private MainWindow? _window;

    private const int SwRestore = 9;
    private delegate bool ConsoleCtrlDelegate(uint ctrlType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleCtrlHandler(ConsoleCtrlDelegate handlerRoutine, bool add);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    public App()
    {
        InitializeComponent();
        UnhandledException += OnXamlUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        Console.CancelKeyPress += OnConsoleCancelKeyPress;
        try
        {
            s_consoleCtrlHandler = OnConsoleCtrlEvent;
            SetConsoleCtrlHandler(s_consoleCtrlHandler, true);
        }
        catch
        {
        }
    }
}

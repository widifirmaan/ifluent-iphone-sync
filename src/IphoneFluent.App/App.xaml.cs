using System.Runtime.InteropServices;
using System.Text;
using IphoneFluent.App.Services;
using Microsoft.UI.Xaml;

namespace IphoneFluent.App;

public partial class App : Application
{
    private static IphoneControllerService? s_controller;
    private static ConsoleCtrlDelegate? s_consoleCtrlHandler;
    private SingleInstanceGuard? _instanceGuard;
    private Window? _window;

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

    internal static void RegisterController(IphoneControllerService controller) =>
        Volatile.Write(ref s_controller, controller);

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _instanceGuard = new SingleInstanceGuard();
        if (!_instanceGuard.IsPrimary)
        {
            SingleInstanceGuard.SignalPrimary();
            _instanceGuard.Dispose();
            _instanceGuard = null;
            Application.Current.Exit();
            return;
        }

        _window = new MainWindow();
        _window.Activate();
        _instanceGuard.ListenForActivation(() =>
        {
            _window?.DispatcherQueue.TryEnqueue(() =>
            {
                try { _window.Activate(); } catch { }
                try
                {
                    nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_window);
                    if (hwnd != 0)
                    {
                        ShowWindow(hwnd, SwRestore);
                        SetForegroundWindow(hwnd);
                    }
                }
                catch
                {
                }
                if (_window is MainWindow mw)
                {
                    _ = mw.ShowFromTrayAsync();
                }
            });
        });
    }

    private static void ShutdownActiveControllerOnExit()
    {
        var controller = Volatile.Read(ref s_controller);
        controller?.ShutdownSynchronouslyOnExit(2200);
    }

    private void DisposeInstanceGuard()
    {
        try { _instanceGuard?.Dispose(); } catch { }
        _instanceGuard = null;
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        ShutdownActiveControllerOnExit();
        DisposeInstanceGuard();
    }

    private static void OnConsoleCancelKeyPress(object? sender, ConsoleCancelEventArgs e) =>
        ShutdownActiveControllerOnExit();

    private static bool OnConsoleCtrlEvent(uint ctrlType)
    {
        ShutdownActiveControllerOnExit();
        return false;
    }

    private static void OnXamlUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        LogCrash("XAML UnhandledException", e.Exception ?? new Exception(e.Message));
        // A handled XAML exception must not tear down a live mirroring session: the app can keep
        // running after a failed UI action, and exiting here also loses the pairing state.
        if (e.Exception is not null)
        {
            e.Handled = true;
            return;
        }
        ShutdownActiveControllerOnExit();
    }

    private static void OnDomainUnhandledException(object sender, System.UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            LogCrash($"AppDomain UnhandledException (terminating={e.IsTerminating})", ex);
        }
        ShutdownActiveControllerOnExit();
    }

    private static void LogCrash(string kind, Exception ex)
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IphoneFluent");
            Directory.CreateDirectory(dir);
            string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {kind}: {ex}{Environment.NewLine}";
            // Crash log is a separate file: session.log is owned by SessionLogWriter's rotation,
            // and two writers on one path truncate each other.
            File.AppendAllText(Path.Combine(dir, "crash.log"), line, Encoding.UTF8);
        }
        catch
        {
        }
    }
}

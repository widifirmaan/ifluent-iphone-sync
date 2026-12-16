using System.Runtime.InteropServices;
using System.Text;
using IphoneFluent.App.Services;
using Microsoft.UI.Xaml;

namespace IphoneFluent.App;

public partial class App : Application
{
    private static IphoneControllerService? s_controller;
    private static ConsoleCtrlDelegate? s_consoleCtrlHandler;
    private Window? _window;

    private delegate bool ConsoleCtrlDelegate(uint ctrlType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleCtrlHandler(ConsoleCtrlDelegate handlerRoutine, bool add);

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
        _window = new MainWindow();
        _window.Activate();
    }

    private static void ShutdownActiveControllerOnExit()
    {
        var controller = Volatile.Read(ref s_controller);
        controller?.ShutdownSynchronouslyOnExit(2200);
    }

    private static void OnProcessExit(object? sender, EventArgs e) =>
        ShutdownActiveControllerOnExit();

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
            File.AppendAllText(Path.Combine(dir, "session.log"), line, Encoding.UTF8);
        }
        catch
        {
        }
    }
}

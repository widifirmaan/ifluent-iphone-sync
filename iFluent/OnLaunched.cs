using System.Runtime.InteropServices;
using System.Text;
using iFluent.Services;
using Microsoft.UI.Xaml;

namespace iFluent;


public partial class App
{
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
                if (_window is not null)
                {
                    _ = _window.ShowFromTrayAsync();
                }
            });
        });
    }
}

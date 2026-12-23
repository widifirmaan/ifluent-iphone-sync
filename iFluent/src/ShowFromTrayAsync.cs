using System.Diagnostics;
using System.Runtime.InteropServices;
using iFluent.Pages.Mirroring;
using iFluent.Pages.Onboarding;
using iFluent.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace iFluent;

// Application shell: navigation between Mirroring / Notifications / Settings pages, window sizing to the
// video aspect, the window-scoped alert modal + InfoBar, tray icon integration, dialog serialization and
// onboarding prompt wiring. Page-specific behavior lives in each page's folder.
public partial class MainWindow
{
    public async Task ShowFromTrayAsync()
    {
        Trace.Step("src/ShowFromTrayAsync.cs:23", "enter method");
        Trace.Step("src/ShowFromTrayAsync.cs:24", "check if");
        if (_closingStarted) return;
        Interlocked.Increment(ref _showFromTrayGeneration);
        try
        {
            Trace.Step("src/ShowFromTrayAsync.cs:27", "enter try");
            if (_hwnd != 0)
            {
                Trace.Step("src/ShowFromTrayAsync.cs:29", "enter if");
                ShowWindow(_hwnd, SwRestore);
                SetForegroundWindow(_hwnd);
            }
            Activate();
            ShowMirrorPage();
            Trace.Step("src/ShowFromTrayAsync.cs:35", "before await");
            await Controller.Mirror.ResumeMirrorAsync();
            Trace.Step("src/ShowFromTrayAsync.cs:36", "before await");
            await Controller.Mirror.ResumeMirrorFromMinimizeAsync();
        }
        catch
        {
            Trace.Step("src/ShowFromTrayAsync.cs:39", "enter catch");
        }
    }
}

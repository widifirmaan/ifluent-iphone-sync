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
    private async Task HideToTrayAsync()
    {
        Trace.Step("src/HideToTrayAsync.cs:23", "enter method");
        Trace.Step("src/HideToTrayAsync.cs:24", "check if");
        if (_hideToTrayInProgress) return;
        _hideToTrayInProgress = true;
        int showGen = Volatile.Read(ref _showFromTrayGeneration);
        try
        {
            Trace.Step("src/HideToTrayAsync.cs:28", "enter try");
            Trace.Step("src/HideToTrayAsync.cs:29", "before await");
            // Closing to tray must not abort an in-progress USB pairing/onboarding flow (Bluetooth pairing
            // continues in the tray); only pause the mirror, undim/unmute iPhone, and keep clipboard + ANCS alive.
            await Controller.Mirror.MinimizeToTrayAsync();
        }
        catch
        {
            Trace.Step("src/HideToTrayAsync.cs:32", "enter catch");
        }
        if (_hwnd != 0 && showGen == Volatile.Read(ref _showFromTrayGeneration))
        {
            Trace.Step("src/HideToTrayAsync.cs:35", "enter if");
            ShowWindow(_hwnd, SwHide);
        }
        _hideToTrayInProgress = false;
    }
}

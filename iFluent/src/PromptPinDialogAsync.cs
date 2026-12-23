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
    private async Task<(string? Pin, bool NoPin)> PromptPinDialogAsync(string udid, string deviceName, CancellationToken ct)
    {
        // ShowPinDialogAsync already serializes through _dialogGate; wrapping it again would deadlock.
        var existing = Controller.Vault.LoadDevice(udid);
        var res = await ShowPinDialogAsync(deviceName, udid, existing?.Pin, existing?.NoPin ?? false, ct);
        // "Skip for now" must preserve the current PIN state instead of saving NoPin=true.
        return res.Saved ? (res.Pin, res.NoPin) : (existing?.Pin, existing?.NoPin ?? false);
    }
}

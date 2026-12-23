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
    public Task<PinPromptResult> ShowPinDialogAsync(
        string deviceName, string udid, string? existingPin, bool existingNoPin, CancellationToken ct = default) =>
        ShowSerializedDialogAsync(
            () => OnboardingDialogs.ShowPinPromptAsync(Content.XamlRoot, deviceName, udid, existingPin, existingNoPin, ct),
            ct);
}

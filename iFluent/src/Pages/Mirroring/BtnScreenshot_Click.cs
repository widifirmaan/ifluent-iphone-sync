using Microsoft.UI.Input;
using iFluent.Services;
using Windows.Foundation;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using WinRT;

namespace iFluent.Pages.Mirroring;

// The mirroring page view: screen stage (SwapChainPanel + touch overlay), bottom action bar and the
// connection/lock/clipboard modals. All protocol work stays in MirroringController, LockState and InputForwarder.
public partial class MirroringPage
{
    private async void BtnScreenshot_Click(object sender, RoutedEventArgs e)
    {
        Trace.Step("src/Pages/Mirroring/BtnScreenshot_Click.cs:22", "enter method");
        FocusStageIfConnected();
        try
        {
            Trace.Step("src/Pages/Mirroring/BtnScreenshot_Click.cs:25", "enter try");
            string? path = await Mirror.TakeScreenshotAsync();
            if (path is null)
            {
                Trace.Step("src/Pages/Mirroring/BtnScreenshot_Click.cs:28", "enter if");
                App.RaiseBanner("Screenshot failed: no frame yet. Wait for mirroring to start.", BannerKind.Warning);
            }
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Mirroring/BtnScreenshot_Click.cs:33", "enter catch");
            App.RaiseBanner($"Screenshot error: {ex.Message}", BannerKind.Warning);
        }
    }
}

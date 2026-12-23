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
    private async Task ReconnectAsync()
    {
        Trace.Step("src/Pages/Mirroring/ReconnectAsync.cs:22", "enter method");
        var first = App.SavedDevices.FirstOrDefault(d => d.HasRemotePairing);
        if (first is not null)
        {
            Trace.Step("src/Pages/Mirroring/ReconnectAsync.cs:25", "enter if");
            try
            {
                Trace.Step("src/Pages/Mirroring/ReconnectAsync.cs:27", "enter try");
                Trace.Step("src/Pages/Mirroring/ReconnectAsync.cs:28", "before await");
                await Mirror.ConnectWifiManualAsync(first.Udid);
            }
            catch (Exception ex)
            {
                Trace.Step("src/Pages/Mirroring/ReconnectAsync.cs:31", "enter catch");
                App.RaiseBanner($"Connect failed: {ex.Message}", BannerKind.Warning);
            }
        }
    }
}

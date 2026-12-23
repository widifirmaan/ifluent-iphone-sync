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
    private async void BtnMuteToggle_Click(object sender, RoutedEventArgs e)
    {
        Trace.Step("src/Pages/Mirroring/BtnMuteToggle_Click.cs:22", "enter method");
        FocusStageIfConnected();
        try { await Mirror.ToggleMuteAsync(); }
        catch (Exception ex) { App.RaiseBanner($"Mute failed: {ex.Message}", BannerKind.Warning); }
    }
}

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
    private void MirrorSwapChainPanel_CompositionScaleChanged(SwapChainPanel sender, object args)
    {
        Trace.Step("src/Pages/Mirroring/MirrorSwapChainPanel_CompositionScaleChanged.cs:22", "enter method");
        if (!_swapChainAttached)
        {
            Trace.Step("src/Pages/Mirroring/MirrorSwapChainPanel_CompositionScaleChanged.cs:24", "enter if");
            AttachSwapChainIfReady();
            return;
        }

        float scale = Math.Max(1.0f, sender.CompositionScaleX);
        uint pw = (uint)Math.Max(16, Math.Ceiling(sender.ActualWidth * scale));
        uint ph = (uint)Math.Max(16, Math.Ceiling(sender.ActualHeight * scale));
        Mirror.Presenter.Resize(pw, ph, scale);
    }
}

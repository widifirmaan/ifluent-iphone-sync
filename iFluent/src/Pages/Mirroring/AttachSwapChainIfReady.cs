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
    private void AttachSwapChainIfReady()
    {
        Trace.Step("src/Pages/Mirroring/AttachSwapChainIfReady.cs:22", "enter method");
        Trace.Step("src/Pages/Mirroring/AttachSwapChainIfReady.cs:23", "check if");
        if (_swapChainAttached) return;

        double w = MirrorSwapChainPanel.ActualWidth;
        double h = MirrorSwapChainPanel.ActualHeight;
        Trace.Step("src/Pages/Mirroring/AttachSwapChainIfReady.cs:27", "check if");
        if (w < 16 || h < 16) return;

        float scale = Math.Max(1.0f, MirrorSwapChainPanel.CompositionScaleX);
        uint pw = (uint)Math.Max(16, Math.Ceiling(w * scale));
        uint ph = (uint)Math.Max(16, Math.Ceiling(h * scale));

        nint panelPtr = ((IWinRTObject)MirrorSwapChainPanel).NativeObject.ThisPtr;
        Mirror.Presenter.AttachPanel(panelPtr, pw, ph, scale);
        _swapChainAttached = true;
    }
}

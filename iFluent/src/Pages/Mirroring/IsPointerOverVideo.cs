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
    // True when the pointer is over the letterboxed video, not the black bars.
    private bool IsPointerOverVideo(PointerPoint pt)
    {
        Trace.Step("src/Pages/Mirroring/IsPointerOverVideo.cs:23", "enter method");
        double panelW = TouchOverlay.ActualWidth;
        double panelH = TouchOverlay.ActualHeight;
        if (panelW < 1 || panelH < 1 ||
            !TryGetVideoFitRect(panelW, panelH, out double fitLeft, out double fitTop, out double fitW, out double fitH))
        {
            Trace.Step("src/Pages/Mirroring/IsPointerOverVideo.cs:28", "enter if");
            return false;
        }
        double x = pt.Position.X;
        double y = pt.Position.Y;
        return x >= fitLeft && x <= fitLeft + fitW && y >= fitTop && y <= fitTop + fitH;
    }
}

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
    private bool TryMapPointerToNormalized(PointerPoint pt, out double normX, out double normY)
    {
        Trace.Step("src/Pages/Mirroring/TryMapPointerToNormalized.cs:22", "enter method");
        double panelW = TouchOverlay.ActualWidth;
        double panelH = TouchOverlay.ActualHeight;
        if (panelW < 1 || panelH < 1 || !TryGetVideoFitRect(panelW, panelH, out double fitLeft, out double fitTop, out double fitW, out double fitH))
        {
            Trace.Step("src/Pages/Mirroring/TryMapPointerToNormalized.cs:26", "enter if");
            normX = 0.5;
            normY = 0.5;
            return false;
        }

        normX = Math.Clamp((pt.Position.X - fitLeft) / Math.Max(1.0, fitW), 0.0, 1.0);
        normY = Math.Clamp((pt.Position.Y - fitTop) / Math.Max(1.0, fitH), 0.0, 1.0);
        return true;
    }
}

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
    private void TouchOverlay_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        Trace.Step("src/Pages/Mirroring/TouchOverlay_PointerWheelChanged.cs:22", "enter method");
        e.Handled = true;
        if (!Mirror.IsConnected || _pointerDown || Mirror.IsIphoneLocked || Mirror.IsUnlocking)
        {
            Trace.Step("src/Pages/Mirroring/TouchOverlay_PointerWheelChanged.cs:25", "enter if");
            return;
        }

        var pt = e.GetCurrentPoint(TouchOverlay);
        int delta = pt.Properties.MouseWheelDelta;
        if (delta == 0 || !TryMapPointerToNormalized(pt, out double nx, out double ny))
        {
            Trace.Step("src/Pages/Mirroring/TouchOverlay_PointerWheelChanged.cs:32", "enter if");
            return;
        }

        TrackpadScrollPlanner target = pt.Properties.IsHorizontalMouseWheel ? _scrollPlannerH : _scrollPlanner;
        TrackpadScrollPlanner other = ReferenceEquals(target, _scrollPlanner) ? _scrollPlannerH : _scrollPlanner;
        var cancelled = other.CancelActive();
        if (cancelled is { } c)
        {
            _ = Mirror.ExecuteScrollCommandAsync(c with { Horizontal = !ReferenceEquals(other, _scrollPlanner) });
        }

        target.AddWheelDelta(delta, pt.Properties.IsHorizontalMouseWheel ? ny : nx, Environment.TickCount64);
        EnsureScrollPumpRunning();
    }
}

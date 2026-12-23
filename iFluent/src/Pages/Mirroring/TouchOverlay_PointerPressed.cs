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
    private void TouchOverlay_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        Trace.Step("src/Pages/Mirroring/TouchOverlay_PointerPressed.cs:22", "enter method");
        TouchOverlay.Focus(FocusState.Pointer);
        if (!Mirror.IsConnected || Mirror.IsIphoneLocked || Mirror.IsUnlocking)
        {
            Trace.Step("src/Pages/Mirroring/TouchOverlay_PointerPressed.cs:25", "enter if");
            return;
        }

        CancelActiveTrackpadScroll();

        var pt = e.GetCurrentPoint(TouchOverlay);
        if (!pt.Properties.IsLeftButtonPressed && e.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
        {
            Trace.Step("src/Pages/Mirroring/TouchOverlay_PointerPressed.cs:33", "enter if");
            if (pt.Properties.IsRightButtonPressed)
            {
                Trace.Step("src/Pages/Mirroring/TouchOverlay_PointerPressed.cs:35", "enter if");
                e.Handled = true;
                _ = Mirror.SwipeBackAsync();
            }
            return;
        }

        e.Handled = true;
        if (!IsPointerOverVideo(pt))
        {
            Trace.Step("src/Pages/Mirroring/TouchOverlay_PointerPressed.cs:44", "enter if");
            return;
        }

        _pointerDown = true;
        _pointerMovedPastDeadzone = false;
        _pressPixelX = pt.Position.X;
        _pressPixelY = pt.Position.Y;
        if (!TouchOverlay.CapturePointer(e.Pointer))
        {
            Trace.Step("src/Pages/Mirroring/TouchOverlay_PointerPressed.cs:53", "enter if");
            _pointerDown = false;
            return;
        }
        if (TryMapPointerToNormalized(pt, out double nx, out double ny))
        {
            Trace.Step("src/Pages/Mirroring/TouchOverlay_PointerPressed.cs:58", "enter if");
            _lastNormX = nx;
            _lastNormY = ny;
            _ = Mirror.SendTouchNormalizedAsync(true, nx, ny);
        }
    }
}

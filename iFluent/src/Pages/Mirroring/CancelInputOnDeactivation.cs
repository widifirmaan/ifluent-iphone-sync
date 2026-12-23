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
    public void CancelInputOnDeactivation()
    {
        Trace.Step("src/Pages/Mirroring/CancelInputOnDeactivation.cs:22", "enter method");
        bool hadPointer = _pointerDown;
        bool hadScroll = _scrollPlanner.IsActive || _scrollPlannerH.IsActive;
        _pointerDown = false;
        _pointerMovedPastDeadzone = false;
        CancelActiveTrackpadScroll(sendRelease: true);
        try { TouchOverlay.ReleasePointerCaptures(); } catch { }
        if (hadPointer || hadScroll)
        {
            Trace.Step("src/Pages/Mirroring/CancelInputOnDeactivation.cs:30", "enter if");
            _ = Mirror.ReleaseAllInputAsync(releaseTouch: hadPointer || hadScroll);
        }
    }
}

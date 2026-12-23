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
    private void TouchOverlay_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        Trace.Step("src/Pages/Mirroring/TouchOverlay_PointerExited.cs:22", "enter method");
        if (_pointerDown && !e.GetCurrentPoint(TouchOverlay).Properties.IsLeftButtonPressed)
        {
            Trace.Step("src/Pages/Mirroring/TouchOverlay_PointerExited.cs:24", "enter if");
            EndPointerTouch(e);
        }
    }
}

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
    // Called by the shell when the page becomes visible again.
    public void OnShown()
    {
        Trace.Step("src/Pages/Mirroring/OnShown.cs:23", "enter method");
        if (Mirror.Presenter.CurrentVideoSize.Width > 0)
        {
            Trace.Step("src/Pages/Mirroring/OnShown.cs:25", "enter if");
            _reanchorVerifyBudget = 2;
            Host.FitWindowToVideoAspect();
        }
    }
}

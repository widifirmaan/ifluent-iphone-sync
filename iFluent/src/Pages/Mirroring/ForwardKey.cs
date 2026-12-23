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
    public void ForwardKey(KeyRoutedEventArgs e, bool down)
    {
        Trace.Step("src/Pages/Mirroring/ForwardKey.cs:22", "enter method");
        if (!Mirror.IsConnected || Visibility != Visibility.Visible)
        {
            Trace.Step("src/Pages/Mirroring/ForwardKey.cs:24", "enter if");
            return;
        }

        if (XamlRoot is { } xamlRoot &&
            FocusManager.GetFocusedElement(xamlRoot) is TextBox or PasswordBox or RichEditBox or AutoSuggestBox or ComboBox)
        {
            return;
        }

        bool isModifierKey = e.Key is VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift
            or VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl
            or VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu
            or VirtualKey.LeftWindows or VirtualKey.RightWindows;
        bool ctrl = IsKeyDown(VirtualKey.Control);
        bool shift = IsKeyDown(VirtualKey.Shift);
        bool alt = IsKeyDown(VirtualKey.Menu);
        bool win = IsKeyDown(VirtualKey.LeftWindows) || IsKeyDown(VirtualKey.RightWindows);
        if (down && e.KeyStatus.WasKeyDown &&
            (isModifierKey || ((ctrl || win) && e.Key is VirtualKey.V or VirtualKey.C or VirtualKey.X)))
        {
            Trace.Step("src/Pages/Mirroring/ForwardKey.cs:44", "enter if");
            e.Handled = true;
            return;
        }

        e.Handled = true;
        _ = Mirror.SendKeyboardKeyAsync((int)e.Key, down, ctrl, shift, alt, win);
    }
}

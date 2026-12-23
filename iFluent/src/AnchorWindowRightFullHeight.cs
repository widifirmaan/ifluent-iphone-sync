using System.Diagnostics;
using System.Runtime.InteropServices;
using iFluent.Pages.Mirroring;
using iFluent.Pages.Onboarding;
using iFluent.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace iFluent;

// Application shell: navigation between Mirroring / Notifications / Settings pages, window sizing to the
// video aspect, the window-scoped alert modal + InfoBar, tray icon integration, dialog serialization and
// onboarding prompt wiring. Page-specific behavior lives in each page's folder.
public partial class MainWindow
{
    // Places the window flush to the right edge of the work area at full height; width follows the video aspect.
    public void AnchorWindowRightFullHeight()
    {
        Trace.Step("src/AnchorWindowRightFullHeight.cs:24", "enter method");
        try
        {
            Trace.Step("src/AnchorWindowRightFullHeight.cs:26", "enter try");
            var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            Trace.Step("src/AnchorWindowRightFullHeight.cs:28", "check if");
            if (work.Width <= 0 || work.Height <= 0) return;

            var panel = MirrorPage.Panel;
            double scale = Math.Max(1.0, panel.CompositionScaleX);
            var (vw, vh) = Controller.Mirror.Presenter.CurrentVideoSize;
            bool landscape = _landscapeMode || (vw > 0 && vh > 0 && vw > vh);
            double aspect = (vw > 0 && vh > 0) ? (double)vw / vh : (landscape ? 2556.0 / 1179.0 : 1179.0 / 2556.0);

            double overheadPxW;
            double overheadPxH;
            var outer = AppWindow.Size;
            if (MirrorPage.Visibility == Visibility.Visible &&
                panel.ActualWidth >= 64 &&
                panel.ActualHeight >= 64 &&
                outer.Width > 0 &&
                outer.Height > 0)
            {
                Trace.Step("src/AnchorWindowRightFullHeight.cs:44", "enter if");
                overheadPxW = Math.Max(0, outer.Width - (panel.ActualWidth * scale));
                overheadPxH = Math.Max(0, outer.Height - (panel.ActualHeight * scale));
            }
            else
            {
                Trace.Step("src/AnchorWindowRightFullHeight.cs:49", "enter else");
                var client = AppWindow.ClientSize;
                int frameW = (outer.Width > 0 && client.Width > 0 && outer.Width >= client.Width)
                    ? outer.Width - client.Width
                    : (int)Math.Round(16 * scale);
                int frameH = (outer.Height > 0 && client.Height > 0 && outer.Height >= client.Height)
                    ? outer.Height - client.Height
                    : (int)Math.Round(8 * scale);

                double titleDip = AppTitleBar.ActualHeight > 0 ? AppTitleBar.ActualHeight : 32;
                double paneDip = ContentHost.ActualWidth > 0 && RootNav.ActualWidth > 0
                    ? Math.Max(0, RootNav.ActualWidth - ContentHost.ActualWidth)
                    : (RootNav.IsPaneOpen ? RootNav.OpenPaneLength : RootNav.CompactPaneLength);

                overheadPxW = frameW + (paneDip + 12) * scale;
                overheadPxH = frameH + (titleDip + 84) * scale;
            }

            double maxPanelPxW = Math.Max(160, work.Width - overheadPxW);
            double maxPanelPxH = Math.Max(120, work.Height - overheadPxH);

            double panelPxH = maxPanelPxH;
            double panelPxW = panelPxH * aspect;
            if (panelPxW > maxPanelPxW)
            {
                Trace.Step("src/AnchorWindowRightFullHeight.cs:73", "enter if");
                panelPxW = maxPanelPxW;
                panelPxH = panelPxW / aspect;
            }

            int w = (int)Math.Round(Math.Clamp(overheadPxW + panelPxW, 300, work.Width));
            int h = (int)Math.Round(Math.Clamp(overheadPxH + panelPxH, 300, work.Height));
            int x = work.X + work.Width - w;
            int y = work.Y + Math.Max(0, (work.Height - h) / 2);
            AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
        }
        catch
        {
            Trace.Step("src/AnchorWindowRightFullHeight.cs:85", "enter catch");
        }
    }
}

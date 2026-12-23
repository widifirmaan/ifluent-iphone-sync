using System.Diagnostics;
using iFluent.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace iFluent.Pages.Settings;

// The settings page view: active session, requirement checks, automation toggles, Tailscale and session log.
public partial class SettingsPage
{
    private void ApplyEnvironmentReport(EnvironmentReport report)
    {
        Trace.Step("src/Pages/Settings/ApplyEnvironmentReport.cs:15", "enter method");
        DiagUsbmuxText.Text = report.UsbmuxAvailable ? "usbmuxd: Installed" : "usbmuxd: Missing (USB disabled)";
        DiagHevcText.Text = report.HevcAvailable ? "HEVC: Installed" : "HEVC: Missing";
        DiagH264Text.Text = report.H264Available ? "H.264: Installed" : "H.264: Missing";
        DiagVcText.Text = report.VcRuntimeAvailable ? "VC++ CRT: Installed" : "VC++ CRT: Missing";

        BtnGetAppleDriver.IsEnabled = !report.UsbmuxAvailable;
        BtnGetHevc.IsEnabled = !report.HevcAvailable;
        BtnGetH264.IsEnabled = !report.H264Available;
        BtnGetVcRuntime.IsEnabled = !report.VcRuntimeAvailable;
    }
}

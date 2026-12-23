using System.Diagnostics;
using iFluent.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace iFluent.Pages.Settings;

// The settings page view: active session, requirement checks, automation toggles, Tailscale and session log.
public sealed partial class SettingsPage : UserControl
{
    private const string AppleDevicesStoreUrl = "https://apps.microsoft.com/detail/9np83lwlpz9k";
    private const string HevcStoreUrl = "ms-windows-store://pdp/?ProductId=9n4wgh0z6vhq";
    private const string MediaFeaturePackUrl = "https://support.microsoft.com/windows/media-feature-pack-for-windows-n-8622b390-4ce6-43c9-9b42-549e5328e407";
    private const string VcRedistX64Url = "https://aka.ms/vs/17/release/vc_redist.x64.exe";

    private static readonly SolidColorBrush WhiteBrush = new(Microsoft.UI.Colors.White);
    private static readonly SolidColorBrush TailscaleOfflineBrush = new(Color.FromArgb(255, 90, 90, 95));
    private static readonly SolidColorBrush TailscaleConnectedBrush = new(Color.FromArgb(255, 16, 124, 16));
    private static readonly SolidColorBrush TailscaleWarnBrush = new(Color.FromArgb(255, 157, 93, 0));

    private AppController? _app;
    private MainWindow? _host;
    private DispatcherTimer? _tailscalePollTimer;
    private bool _tailscalePollBusy;
    private bool _tailscaleAuthBusy;
    private bool _syncingUi;
    private TailscaleStatusSnapshot? _lastAppliedTailscale;
    private bool _isVisible;

    public SettingsPage()
    {
        Trace.Step("src/Pages/Settings/SettingsPage.xaml.cs:34", "enter method");
        InitializeComponent();
    }
}

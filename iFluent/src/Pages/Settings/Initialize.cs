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
    public void Initialize(AppController app, MainWindow host)
    {
        Trace.Step("src/Pages/Settings/Initialize.cs:15", "enter method");
        _app = app;
        _host = host;
        LogListView.ItemsSource = app.Logs.Lines;
        TailscalePeerCombo.ItemsSource = app.TailscalePeers;
    }
}

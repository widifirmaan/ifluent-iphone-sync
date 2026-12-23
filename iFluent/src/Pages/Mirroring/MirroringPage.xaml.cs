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
public sealed partial class MirroringPage : UserControl
{
    private readonly TrackpadScrollPlanner _scrollPlanner = new();
    private readonly TrackpadScrollPlanner _scrollPlannerH = new();
    private DispatcherTimer? _scrollPumpTimer;
    private bool _swapChainAttached;
    private bool _pointerDown;
    private bool _pointerMovedPastDeadzone;
    private double _pressPixelX;
    private double _pressPixelY;
    private double _lastNormX = 0.5;
    private double _lastNormY = 0.5;
    private int _reanchorVerifyBudget;
    private bool _wasConnected;
    private bool _closing;

    public MirroringPage()
    {
        Trace.Step("src/Pages/Mirroring/MirroringPage.xaml.cs:36", "enter method");
        InitializeComponent();
        LockedPrivacyModal.ScrimBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        ConnectionModal.ScrimBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public SwapChainPanel Panel => MirrorSwapChainPanel;
    public AppController App { get; set; } = null!;
    public MainWindow Host { get; set; } = null!;

    private MirroringController Mirror => App.Mirror;

    // ------------------------------------------------------------------
    // Touch / pointer
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // Keyboard forwarding
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // Bottom bar buttons
    // ------------------------------------------------------------------
}

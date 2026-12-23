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
    // Proses ini menyinkronkan tampilan halaman mirror dengan state MirroringController:
    // modal koneksi, blur privacy/lock, modal progress clipboard, dan tombol bottom bar.
    public void RefreshUi()
    {
        Trace.Step("src/Pages/Mirroring/RefreshUi.cs:24", "enter method");
        Trace.Step("src/Pages/Mirroring/RefreshUi.cs:25", "check if");
        if (_closing) return;
        bool connected = Mirror.IsConnected;
        bool streamReady = Mirror.IsMirrorStreamReady;
        var phase = Mirror.Phase;

        ConnectionModal.Visibility = streamReady ? Visibility.Collapsed : Visibility.Visible;
        bool lockedOverlay = streamReady && (Mirror.IsIphoneLocked || Mirror.IsUnlocking);
        bool blurVisible = !streamReady || lockedOverlay;
        MirrorBlurScrim.Visibility = blurVisible ? Visibility.Visible : Visibility.Collapsed;
        LockedPrivacyModal.Visibility = lockedOverlay ? Visibility.Visible : Visibility.Collapsed;
        LockedPrivacyModal.Glyph = "\uE72E";
        if (Mirror.IsUnlocking)
        {
            Trace.Step("src/Pages/Mirroring/RefreshUi.cs:37", "enter if");
            LockedPrivacyModal.Title = "Unlocking iPhone...";
            LockedPrivacyModal.Message = "Waking screen and entering saved passcode.";
        }
        else if (lockedOverlay)
        {
            Trace.Step("src/Pages/Mirroring/RefreshUi.cs:42", "enter else if");
            LockedPrivacyModal.Title = "iPhone Locked";
            LockedPrivacyModal.Message = "Screen blurred for privacy. Click Unlock below to resume.";
        }
        Mirror.Presenter.SetPrivacyBlur(blurVisible);

        bool busy = !streamReady && (connected || phase is ConnectionPhase.UsbDetected
            or ConnectionPhase.WaitingForTrust
            or ConnectionPhase.ProvisioningWifiAndDdi
            or ConnectionPhase.WaitingForPinSetup
            or ConnectionPhase.SearchingWifi
            or ConnectionPhase.ConnectingWifi
            or ConnectionPhase.ConnectedUsb
            or ConnectionPhase.ConnectedWifi);

        ConnectionModal.Glyph = "\uE8EA";
        ConnectionModal.Title = phase switch
        {
            ConnectionPhase.UsbDetected => "USB iPhone Detected",
            ConnectionPhase.WaitingForTrust => "Confirm Pairing on iPhone",
            ConnectionPhase.ProvisioningWifiAndDdi => "Provisioning Wi-Fi & DDI",
            ConnectionPhase.WaitingForPinSetup => "Waiting for PIN Entry",
            ConnectionPhase.SearchingWifi => "Searching...",
            ConnectionPhase.ConnectingWifi => Mirror.StatusMessage.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)
                ? "Pairing via Tailscale"
                : "Pairing via Wi-Fi Lokal",
            ConnectionPhase.ConnectedUsb => "Finalizing USB Setup...",
            ConnectionPhase.ConnectedWifi => "Starting Mirror...",
            ConnectionPhase.WaitingForUsbUnplug => "Unplug USB Cable",
            ConnectionPhase.Idle when !App.SavedDevices.Any(d => d.HasRemotePairing) => "Pair iPhone via USB",
            _ => "iPhone Disconnected"
        };

        bool firstTimeSetup = phase == ConnectionPhase.Idle && !App.SavedDevices.Any(d => d.HasRemotePairing);
        ConnectionModal.Message = (busy || phase is ConnectionPhase.Error or ConnectionPhase.WaitingForUsbUnplug) &&
            !string.IsNullOrWhiteSpace(Mirror.StatusMessage)
            ? Mirror.StatusMessage
            : firstTimeSetup
                ? "Plug in your iPhone with a USB cable. This app will pair it over USB, then switch to Wi-Fi mirroring."
                : phase == ConnectionPhase.WaitingForTrust
                    ? "If your iPhone shows a pairing code, tap Pair to confirm the pairing. Waiting for you..."
                    : string.Empty;

        ConnectionModal.ShowBusyBar = busy;
        ConnectionModal.IsBusyIndeterminate = phase is ConnectionPhase.SearchingWifi or ConnectionPhase.WaitingForTrust or ConnectionPhase.ConnectedUsb or ConnectionPhase.ConnectedWifi;
        ConnectionModal.BusyValue = Mirror.ProgressPercent;

        bool transferVisible = Mirror.IsClipboardTransferActive && connected;
        ClipboardTransferModal.Visibility = transferVisible ? Visibility.Visible : Visibility.Collapsed;
        if (transferVisible)
        {
            Trace.Step("src/Pages/Mirroring/RefreshUi.cs:86", "enter if");
            ClipboardTransferModal.Glyph = string.Empty;
            ClipboardTransferModal.Title = Mirror.ClipboardTransferTitle;
            ClipboardTransferModal.Message = Mirror.ClipboardTransferDetail;
            ClipboardTransferModal.ShowPercent = true;
            ClipboardTransferModal.ProgressValue = Mirror.ClipboardTransferPercent;
        }

        bool hasSavedWifi = App.SavedDevices.Any(d => d.HasRemotePairing);
        bool showReconnect = !connected && !busy && phase != ConnectionPhase.WaitingForUsbUnplug && hasSavedWifi;
        ConnectionModal.ShowPrimary = showReconnect;
        ConnectionModal.PrimaryText = "Reconnect";

        bool iconEnabled = connected && !Mirror.IsUnlocking && !Mirror.IsIphoneLocked;
        BtnRotateToggle.IsEnabled = iconEnabled;
        BtnMuteToggle.IsEnabled = iconEnabled;
        BtnHomeBar.IsEnabled = iconEnabled;
        BtnScreenshot.IsEnabled = iconEnabled && !Mirror.IsScreenshotInProgress;
        BtnLockToggle.IsEnabled = connected && !Mirror.IsUnlocking;
        MuteIcon.Glyph = Mirror.IsIphoneSilent ? "\uE74F" : "\uE767";
        ToolTipService.SetToolTip(BtnMuteToggle, Mirror.IsIphoneSilent ? "Unmute iPhone" : "Mute iPhone");
        LockIcon.Glyph = Mirror.IsIphoneLocked ? "\uE785" : "\uE72E";
        ToolTipService.SetToolTip(BtnLockToggle, Mirror.IsIphoneLocked ? "Unlock iPhone (Auto-PIN)" : "Lock screen");
        ToolTipService.SetToolTip(BtnRotateToggle, Mirror.IsLandscape ? "Rotate to portrait" : "Rotate to landscape");

        if (streamReady && !_wasConnected && Visibility == Visibility.Visible)
        {
            Trace.Step("src/Pages/Mirroring/RefreshUi.cs:112", "enter if");
            TouchOverlay.Focus(FocusState.Programmatic);
        }
        _wasConnected = streamReady;
    }
}

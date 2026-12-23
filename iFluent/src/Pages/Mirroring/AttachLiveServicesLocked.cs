using iFluent.Services;
using System.Collections.ObjectModel;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.AppleProtocol.Services.DisplayStream;
using IphoneFluent.AppleProtocol.Tunnel;
using IphoneFluent.Clipboard;
using IphoneFluent.Media;
using Microsoft.UI.Dispatching;

namespace iFluent.Pages.Mirroring;

// The mirroring page logic: owns the live IphoneSession, display/audio stream, HID, orientation, clipboard server.
// It connects over Wi-Fi/Tailscale (ConnectionWireless), starts mirroring, forwards input (InputForwarder),
// handles lock state (LockState) and keeps the stream alive with retries.
public sealed partial class MirroringController : IAsyncDisposable
{
    // Proses ini menyalakan semua layanan setelah tunnel + RSD siap: HID, orientation, display stream,
    // auto-unlock PIN, clipboard server, ANCS hint, keyboard presence, audio forwarding, auto-dim.
    // Jika layanan opsional gagal (HID, orientation, display, clipboard), kegagalannya dicatat dan sesi tetap jalan.
    private async Task AttachLiveServicesLocked(IphoneSession session, bool isWifiAutoUnlock, CancellationToken ct)
    {
        Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:24", "enter method");
        ct.ThrowIfCancellationRequested();
        _hasFirstVideoFrame = false;
        _lockState.Reset();
        Volatile.Write(ref _session, session);
        _presenter.ResetStream(preservePrivacyBlur: true);
        _presenter.SuppressExternalLockTransitions(suppressDetectMs: isWifiAutoUnlock ? 6500 : 1200);

        try
        {
            Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:33", "enter try");
            var hid = await HidController.ConnectAsync(session, ct).ConfigureAwait(false);
            Volatile.Write(ref _hid, hid);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:38", "enter catch");
            throw;
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:42", "enter catch");
            _app.Log($"[HID] Could not connect HID channels: {ex.Message}");
        }

        try
        {
            Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:47", "enter try");
            if (session.Rsd.TryGetService(OrientationServiceClient.RsdServiceName, out _))
            {
                Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:49", "enter if");
                _orientation = await OrientationServiceClient.CreateAsync(session, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:54", "enter catch");
            _app.Log($"[Orientation] Service unavailable: {ex.Message}");
        }

        StoredDeviceRecord? pinRecord = isWifiAutoUnlock && Volatile.Read(ref _hid) is not null
            ? _vault.LoadDevice(session.Device.Udid)
            : null;
        bool willAutoUnlock = pinRecord is not null && !pinRecord.NoPin && !string.IsNullOrWhiteSpace(pinRecord.Pin);

        // Remote mirroring is not running yet: silence and dim the iPhone right after HID is up.
        var earlyPrefs = _app.Preferences.Current;
        if (earlyPrefs.AutoMuteOnConnect && Volatile.Read(ref _hid) is { } muteHid && !_isIphoneSilent)
        {
            try
            {
                await muteHid.PressButtonAsync(IndigoButtonKind.Mute, holdMs: 60, ct).ConfigureAwait(false);
                _isIphoneSilent = true;
                _app.Log("[HID] Auto-muted iPhone before remote connection started.");
            }
            catch (Exception ex)
            {
                _app.Log($"[HID] Auto-mute failed: {ex.Message}");
            }
        }
        if (earlyPrefs.AutoDimScreenOnConnect && !willAutoUnlock && Volatile.Read(ref _hid) is { } earlyDimHid)
        {
            try
            {
                if (await earlyDimHid.DimScreenAsync(ct: ct).ConfigureAwait(false))
                {
                    _app.Log("[HID] Auto-dimmed iPhone before remote connection started.");
                }
            }
            catch (Exception ex)
            {
                _app.Log($"[HID] Auto-dim failed: {ex.Message}");
            }
        }

        _lockState.BeginAutoUnlock(willAutoUnlock);
        Interlocked.Exchange(ref _lastDisplayRecoveryRestartTickMs, 0);
        SetStatus(_phase, willAutoUnlock ? "Unlocking iPhone..." : "Starting screen stream...", 90);
        try
        {
            Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:67", "enter try");
            var display = await DisplayMediaStreamSession.StartAsync(session, enableAudio: true, ct).ConfigureAwait(false);
            Volatile.Write(ref _latestFaultedDisplay, null);
            Volatile.Write(ref _displaySession, display);
            AttachDisplaySessionEvents(display);
            _ = Task.Run(() => RunDisplayLockMonitorLoopAsync(display, _lifetimeCts.Token));
            if (display.AudioStartupError is { } audioErr)
            {
                _app.Log($"[Audio] CoreDevice audio stream unavailable: {audioErr}");
            }
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:79", "enter catch");
            _hasFirstVideoFrame = true;
            _lockState.BeginAutoUnlock(false);
            _presenter.SetPrivacyBlur(false);
            _app.Log($"[Display] Screen stream failed: {ex.Message}");
            _app.RaiseBanner($"Screen stream unavailable (Developer Mode or DDI required): {ex.Message}", BannerKind.Warning);
        }

        if (willAutoUnlock && Volatile.Read(ref _hid) is not null && pinRecord is not null)
        {
            Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:88", "enter if");
            Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:89", "before await");
            await _lockState.RunAutoUnlockIfNeededAsync(Volatile.Read(ref _hid), pinRecord, ct).ConfigureAwait(false);
        }
        else if (Volatile.Read(ref _displaySession) is not null)
        {
            Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:92", "enter else if");
            if (!_presenter.IsExternalBlackScreenLocked)
            {
                Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:94", "enter if");
                _presenter.SetPrivacyBlur(false);
            }
            RaiseStateChanged();
        }

        Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:100", "before await");
        await AttachClipboardLocked(session, ct).ConfigureAwait(false);

        if (session.Device.Transport == ConnectionTransportKind.Usb)
        {
            Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:103", "enter if");
            _app.Notifications.SetTargetDeviceHint(session.Device.BluetoothMac, session.Device.Name, signalReconnect: false);
            _ = Task.Run(async () =>
            {
                try
                {
                    Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:108", "enter try");
                    _app.Log($"[BLE Pair] Checking Bluetooth & ANCS pairing for {session.Device.Name}...");
                    bool paired = await _app.Bluetooth.EnsurePairedAsync(
                        session.Device.BluetoothMac,
                        session.Device.Name,
                        _lifetimeCts.Token).ConfigureAwait(false);
                    if (paired)
                    {
                        Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:115", "enter if");
                        _app.Log($"[BLE Pair] Bluetooth & ANCS ready for {session.Device.Name}.");
                    }
                    RaiseStateChanged();
                }
                catch (OperationCanceledException)
                {
                    Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:121", "enter catch");
                }
                catch (Exception ex)
                {
                    Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:124", "enter catch");
                    _app.Log($"[BLE Pair] Bluetooth pairing check failed: {ex.Message}");
                }
            });
        }
        else
        {
            Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:130", "enter else");
            _app.Notifications.SetTargetDeviceHint(session.Device.BluetoothMac, session.Device.Name);
            if (!_app.Notifications.IsConnected)
            {
                Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:133", "enter if");
                _ = Task.Run(async () =>
                {
                    try
                    {
                        Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:137", "enter try");
                        if (await _app.ReconnectAncsAndRepairAsync(_lifetimeCts.Token).ConfigureAwait(false))
                        {
                            Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:139", "enter if");
                            RaiseStateChanged();
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:144", "enter catch");
                    }
                    catch (Exception ex)
                    {
                        Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:147", "enter catch");
                        _app.Log($"[ANCS] Auto-reconnect failed: {ex.Message}");
                    }
                });
            }
        }

        if (Volatile.Read(ref _hid) is { } liveHid)
        {
            _ = Task.Run(() => liveHid.PrewarmKeyboardSurfaceAsync(_lifetimeCts.Token));
            _ = Task.Run(() => RunKeyboardPresenceLoopAsync(liveHid, session, _lifetimeCts.Token));
        }

        var prefs = _app.Preferences.Current;
        if (prefs.AutoForwardAudioOnConnect && Volatile.Read(ref _displaySession) is not null)
        {
            Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:162", "enter if");
            StartAudioForwarding(prefs);
        }

        if (prefs.AutoDimScreenOnConnect && Volatile.Read(ref _hid) is { } dimHid)
        {
            try { await Task.Delay(150, ct).ConfigureAwait(false); } catch (OperationCanceledException) { }
            try
            {
                Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:170", "enter try");
                if (await dimHid.DimScreenAsync(ct: ct).ConfigureAwait(false))
                {
                    Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:172", "enter if");
                    _app.Log("[HID] Auto-dimmed iPhone screen on connect.");
                }
            }
            catch (Exception ex)
            {
                Trace.Step("src/Pages/Mirroring/AttachLiveServicesLocked.cs:177", "enter catch");
                _app.Log($"[HID] {ex.Message}");
            }
        }

        RaiseStateChanged();
    }
}

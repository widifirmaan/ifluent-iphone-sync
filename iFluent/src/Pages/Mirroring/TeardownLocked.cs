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
    // Proses ini memutus sesi dan membersihkan semua sumber daya hardware: stream, audio, clipboard,
    // HID (opsional auto-lock / undim), orientation, lalu tunnel.
    private async Task TeardownLocked(bool allowAutoLock, bool fastShutdown = false)
    {
        Trace.Step("src/Pages/Mirroring/TeardownLocked.cs:23", "enter method");
        _hasFirstVideoFrame = false;
        _lockState.Reset();
        _isMirrorPaused = false;
        _resumeAudioAfterMirrorPause = false;
        Volatile.Write(ref _latestFaultedDisplay, null);

        var displaySession = Interlocked.Exchange(ref _displaySession, null);
        var orientation = Interlocked.Exchange(ref _orientation, null);
        var hid = Interlocked.Exchange(ref _hid, null);
        var session = Interlocked.Exchange(ref _session, null);
        var clipboard = Interlocked.Exchange(ref _clipboard, null);

        if (displaySession is null && hid is null && orientation is null && session is null && clipboard is null && !_isAudioForwardedToPc)
        {
            Trace.Step("src/Pages/Mirroring/TeardownLocked.cs:37", "enter if");
            return;
        }

        // Blur immediately so no sharp freeze frame lingers behind the disconnected overlay.
        _presenter.SetPrivacyBlur(true);
        UnforwardAudio();

        if (displaySession is not null)
        {
            Trace.Step("src/Pages/Mirroring/TeardownLocked.cs:46", "enter if");
            displaySession.AccessUnitReceived -= OnVideoAccessUnitReceived;
            displaySession.AudioAccessUnitReceived -= OnAudioAccessUnitReceived;
            try { await displaySession.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        if (hid is not null)
        {
            Trace.Step("src/Pages/Mirroring/TeardownLocked.cs:53", "enter if");
            using var restoreCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1800));
            bool shouldAutoLock = allowAutoLock && _app.Preferences.Current.AutoLockScreenOnStop;
            if (shouldAutoLock)
            {
                Trace.Step("src/Pages/Mirroring/TeardownLocked.cs:57", "enter if");
                try
                {
                    Trace.Step("src/Pages/Mirroring/TeardownLocked.cs:59", "enter try");
                    bool wasDimmed = hid.IsScreenDimmed;
                    bool needsLockTap = !hid.IsLockedByController || wasDimmed;
                    bool locked = false;
                    if (needsLockTap)
                    {
                        Trace.Step("src/Pages/Mirroring/TeardownLocked.cs:64", "enter if");
                        locked = await hid.LockScreenAsync(
                            respectDebounce: false,
                            force: true,
                            postLockSettleMs: 140,
                            ct: restoreCts.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        Trace.Step("src/Pages/Mirroring/TeardownLocked.cs:72", "enter else");
                        _app.Log("[HID] iPhone already locked by controller; skipping duplicate PowerLock toggle.");
                    }

                    if (wasDimmed && !hid.IsScreenDimmed)
                    {
                        Trace.Step("src/Pages/Mirroring/TeardownLocked.cs:77", "enter if");
                        _app.Log("[HID] Restored iPhone screen brightness (undimmed).");
                    }
                    if (locked)
                    {
                        Trace.Step("src/Pages/Mirroring/TeardownLocked.cs:81", "enter if");
                        _app.Log("[HID] Locked iPhone screen on stop mirror.");
                    }
                }
                catch (Exception ex)
                {
                    Trace.Step("src/Pages/Mirroring/TeardownLocked.cs:86", "enter catch");
                    _app.Log($"[HID] Could not restore/lock iPhone screen: {ex.Message}");
                }
            }
            else if (hid.IsScreenDimmed)
            {
                Trace.Step("src/Pages/Mirroring/TeardownLocked.cs:91", "enter else if");
                try
                {
                    Trace.Step("src/Pages/Mirroring/TeardownLocked.cs:93", "enter try");
                    if (await hid.UndimScreenAsync(ct: restoreCts.Token).ConfigureAwait(false))
                    {
                        Trace.Step("src/Pages/Mirroring/TeardownLocked.cs:95", "enter if");
                        _app.Log("[HID] Restored iPhone screen brightness (undimmed).");
                    }
                }
                catch (Exception ex)
                {
                    Trace.Step("src/Pages/Mirroring/TeardownLocked.cs:100", "enter catch");
                    _app.Log($"[HID] Could not restore screen brightness: {ex.Message}");
                }
            }
        }

        if (clipboard is not null)
        {
            Trace.Step("src/Pages/Mirroring/TeardownLocked.cs:107", "enter if");
            try { await clipboard.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        if (orientation is not null)
        {
            Trace.Step("src/Pages/Mirroring/TeardownLocked.cs:112", "enter if");
            try { await orientation.DisposeAsync().ConfigureAwait(false); } catch { }
        }
        if (hid is not null)
        {
            Trace.Step("src/Pages/Mirroring/TeardownLocked.cs:116", "enter if");
            try { await hid.DisposeAsync().ConfigureAwait(false); } catch { }
        }
        if (session is not null)
        {
            Trace.Step("src/Pages/Mirroring/TeardownLocked.cs:120", "enter if");
            try { await session.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        _currentRotationDegrees = 0;
        _presenter.ResetStream(preservePrivacyBlur: true);
        _app.Log("[Session] Clean disconnect complete.");
        RaiseStateChanged();
    }
}

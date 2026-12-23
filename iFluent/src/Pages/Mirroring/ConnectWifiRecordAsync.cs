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
    // Proses ini menghubungkan ke iPhone lewat Wi-Fi Lokal atau Tailscale lalu menyalakan semua layanan.
    // Jika satu percobaan gagal, dicoba ulang sesuai maxAttempts dengan jeda 1.4 detik.
    // Jika semua percobaan gagal, status kembali Idle dan banner peringatan ditampilkan.
    public async Task ConnectWifiRecordAsync(
        StoredDeviceRecord record,
        int maxAttempts = 1,
        bool forceTailscaleOverride = false)
    {
        Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:27", "enter method");
        // Single-flight: only start if no other connect attempt is live.
        if (Interlocked.CompareExchange(ref _connectInFlight, 1, 0) != 0)
        {
            Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:30", "enter if");
            _app.Log("[Session] Connect skipped: another connect attempt is already running.");
            return;
        }

        CancellationTokenSource? attemptCts = null;
        bool lockTaken = false;
        try
        {
            Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:38", "enter try");
            CancelInFlightConnect();
            attemptCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
            _connectAttemptCts = attemptCts;
            Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:43", "before await");
            await _transitionLock.WaitAsync(_lifetimeCts.Token).ConfigureAwait(false);
            lockTaken = true;
            Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:45", "before await");
            await TeardownLocked(allowAutoLock: false).ConfigureAwait(false);
            SetStatus(ConnectionPhase.SearchingWifi, "Searching via Wi-Fi Lokal...", 5);

            if (_app.TailscaleStatus is null || !_app.TailscaleStatus.Peers.Any(p => p.IsIos && p.Online))
            {
                try
                {
                    Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:51", "enter try");
                    using var tsCts = CancellationTokenSource.CreateLinkedTokenSource(attemptCts.Token);
                    tsCts.CancelAfter(TimeSpan.FromMilliseconds(2200));
                    Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:54", "before await");
                    await _app.RefreshTailscaleAsync().ConfigureAwait(false);
                }
                catch
                {
                    Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:57", "enter catch");
                }
            }

            var prefs = _app.Preferences.Current;
            bool tsLoggedIn = _app.TailscaleStatus?.IsLoggedIn == true;
            string? livePeerIp = _app.TailscaleStatus?.Peers.FirstOrDefault(p => p.IsIos && p.Online)?.Ipv4;
            string? fallbackTsIp = livePeerIp ?? prefs.DefaultTailscaleIp ?? record.TailscaleIp;

            var wirelessOpts = new ConnectWirelessOptions(
                TailscaleEnabled: forceTailscaleOverride || prefs.TailscaleEnabled || tsLoggedIn,
                PreferTailscale: forceTailscaleOverride || prefs.PreferTailscaleOverLan,
                TailscaleOnly: forceTailscaleOverride,
                OverrideTailscaleIp: fallbackTsIp);

            IphoneSession? session = null;
            Exception? lastConnectEx = null;
            for (int attempt = 1; attempt <= Math.Max(1, maxAttempts); attempt++)
            {
                Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:75", "enter for");
                try
                {
                    Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:77", "enter try");
                    using var connectTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(attemptCts.Token);
                    connectTimeoutCts.CancelAfter(TimeSpan.FromSeconds(24));

                    session = await ConnectionWireless.ConnectAsync(
                        _vault,
                        _hostName,
                        record,
                        wirelessOpts,
                        (pct, msg) => SetStatus(_phase, msg, pct),
                        connectTimeoutCts.Token).ConfigureAwait(false);
                    break;
                }
                catch (OperationCanceledException) when (attemptCts.IsCancellationRequested)
                {
                    Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:91", "enter catch");
                    throw;
                }
                catch (Exception ex) when (attempt < maxAttempts)
                {
                    Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:95", "enter catch");
                    lastConnectEx = ex;
                    _app.Log($"[Wireless] Attempt {attempt} missed ({ex.Message}); retrying in 1.4s...");
                    Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:98", "before await");
                    await Task.Delay(1400, attemptCts.Token).ConfigureAwait(false);
                }
            }

            if (session is null)
            {
                Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:103", "enter if");
                throw lastConnectEx ?? new TimeoutException("Could not connect to iPhone over Wi-Fi or Tailscale.");
            }

            attemptCts.Token.ThrowIfCancellationRequested();
            Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:108", "before await");
            await AttachLiveServicesLocked(session, isWifiAutoUnlock: true, attemptCts.Token).ConfigureAwait(false);
            _app.RefreshSavedDevices();

            string via = session.Device.Transport == ConnectionTransportKind.Tailscale ? "Tailscale" : "Wi-Fi Lokal";
            _app.Log($"[Session] Connected over {via} ({session.Device.Name}).");
        }
        catch (OperationCanceledException) when (attemptCts?.IsCancellationRequested == true)
        {
            Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:115", "enter catch");
        }
        catch (OperationCanceledException)
        {
            Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:118", "enter catch");
            _app.RefreshSavedDevices();
            SetStatus(ConnectionPhase.Idle, string.Empty, 0);
            _app.RaiseBanner("Could not connect: timed out searching for iPhone.", BannerKind.Warning);
            _app.Log("[Wireless Timeout] Connect attempt timed out.");
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:125", "enter catch");
            _app.RefreshSavedDevices();
            SetStatus(ConnectionPhase.Idle, string.Empty, 0);
            _app.RaiseBanner($"Could not connect: {ex.Message}", BannerKind.Warning);
            _app.Log($"[Wireless Timeout/Error] {ex.Message}");
        }
        finally
        {
            Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:132", "enter finally");
            if (attemptCts is not null && ReferenceEquals(_connectAttemptCts, attemptCts))
            {
                Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:134", "enter if");
                _connectAttemptCts = null;
            }
            attemptCts?.Dispose();
            Volatile.Write(ref _connectInFlight, 0);
            if (lockTaken)
            {
                Trace.Step("src/Pages/Mirroring/ConnectWifiRecordAsync.cs:140", "enter if");
                _transitionLock.Release();
            }
        }
    }
}

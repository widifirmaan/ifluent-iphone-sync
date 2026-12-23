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
    // Proses ini dipanggil saat stream video melaporkan koneksi putus (HTTP/2 liveness gagal).
    // Jika faultedSession adalah stream aktif, sesi dianggap hilang dan di-teardown.
    public async Task HandleConnectionLostAsync(string reason, string userMessage, DisplayMediaStreamSession? faultedSession = null)
    {
        Trace.Step("src/Pages/Mirroring/HandleConnectionLostAsync.cs:23", "enter method");
        if (!await _transitionLock.WaitAsync(TimeSpan.FromMilliseconds(2000)).ConfigureAwait(false))
        {
            Trace.Step("src/Pages/Mirroring/HandleConnectionLostAsync.cs:25", "enter if");
            return;
        }
        try
        {
            Trace.Step("src/Pages/Mirroring/HandleConnectionLostAsync.cs:29", "enter try");
            if (_app.IsShuttingDown)
            {
                Trace.Step("src/Pages/Mirroring/HandleConnectionLostAsync.cs:31", "enter if");
                return;
            }
            if (faultedSession is not null && _displaySession is not null && !ReferenceEquals(_displaySession, faultedSession))
            {
                Trace.Step("src/Pages/Mirroring/HandleConnectionLostAsync.cs:35", "enter if");
                return;
            }
            var session = _session;
            if (session is null)
            {
                Trace.Step("src/Pages/Mirroring/HandleConnectionLostAsync.cs:40", "enter if");
                return;
            }

            _hasFirstVideoFrame = false;
            _presenter.SetPrivacyBlur(true);
            SetStatus(ConnectionPhase.Error, userMessage, 0);
            _app.Log($"[Session] Lost connection to iPhone: {reason}");

            Trace.Step("src/Pages/Mirroring/HandleConnectionLostAsync.cs:49", "before await");
            await TeardownLocked(allowAutoLock: false, fastShutdown: true).ConfigureAwait(false);
            _app.RefreshSavedDevices();
            RaiseStateChanged();
        }
        finally
        {
            Trace.Step("src/Pages/Mirroring/HandleConnectionLostAsync.cs:54", "enter finally");
            _transitionLock.Release();
        }
    }
}

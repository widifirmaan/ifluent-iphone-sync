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
    // Proses ini dipanggil saat tray icon "Show" diklik: jika belum tersambung, konek ulang ke device tersimpan.
    public async Task ResumeMirrorAsync()
    {
        Trace.Step("src/Pages/Mirroring/ResumeMirrorAsync.cs:22", "enter method");
        if (_app.IsShuttingDown || _session is not null)
        {
            Trace.Step("src/Pages/Mirroring/ResumeMirrorAsync.cs:24", "enter if");
            return;
        }
        var saved = _vault.ListDevices().FirstOrDefault(d => d.RemotePairingIdentity is not null);
        if (saved is null)
        {
            Trace.Step("src/Pages/Mirroring/ResumeMirrorAsync.cs:29", "enter if");
            return;
        }
        try
        {
            Trace.Step("src/Pages/Mirroring/ResumeMirrorAsync.cs:34", "enter try");
            Trace.Step("src/Pages/Mirroring/ResumeMirrorAsync.cs:35", "before await");
            await ConnectWifiRecordAsync(saved, maxAttempts: 1).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Mirroring/ResumeMirrorAsync.cs:38", "enter catch");
            _app.Log($"[Session] Resume mirror failed: {ex.Message}");
        }
    }
}

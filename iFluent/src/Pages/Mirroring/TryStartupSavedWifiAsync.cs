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
    // Proses ini mencoba konek otomatis ke iPhone tersimpan saat aplikasi start tanpa USB.
    public async Task TryStartupSavedWifiAsync(CancellationToken ct)
    {
        Trace.Step("src/Pages/Mirroring/TryStartupSavedWifiAsync.cs:22", "enter method");
        var saved = _vault.ListDevices().FirstOrDefault(d => d.RemotePairingIdentity is not null);
        if (saved is not null && !ct.IsCancellationRequested && _session is null)
        {
            Trace.Step("src/Pages/Mirroring/TryStartupSavedWifiAsync.cs:25", "enter if");
            SetStatus(ConnectionPhase.SearchingWifi, "Searching via Wi-Fi Lokal...", 5);
            Trace.Step("src/Pages/Mirroring/TryStartupSavedWifiAsync.cs:27", "before await");
            await ConnectWifiRecordAsync(saved, maxAttempts: 1).ConfigureAwait(false);
        }
    }
}

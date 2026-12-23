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
    // Proses ini membalik silent switch iPhone (HID Mute) dan menyimpan status di memori.
    public async Task ToggleMuteAsync()
    {
        Trace.Step("src/Pages/Mirroring/ToggleMuteAsync.cs:22", "enter method");
        if (Volatile.Read(ref _hid) is not { } hid) return;
        try
        {
            Trace.Step("src/Pages/Mirroring/ToggleMuteAsync.cs:25", "enter try");
            Trace.Step("src/Pages/Mirroring/ToggleMuteAsync.cs:26", "before await");
            await hid.PressButtonAsync(IndigoButtonKind.Mute, holdMs: 60, _lifetimeCts.Token).ConfigureAwait(false);
            _isIphoneSilent = !_isIphoneSilent;
            _app.Log($"[HID] iPhone silent switch -> {(_isIphoneSilent ? "mute" : "unmute")}.");
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Mirroring/ToggleMuteAsync.cs:31", "enter catch");
            _app.Log($"[HID] Mute toggle failed: {ex.Message}");
        }
        RaiseStateChanged();
    }
}

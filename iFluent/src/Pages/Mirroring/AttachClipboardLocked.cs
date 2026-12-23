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
    // Proses ini menyalakan clipboard sync: ClipboardServer menonton pasteboard iPhone dan clipboard PC.
    // Jika attach pertama gagal, dicoba ulang sekali setelah 1.2 detik.
    private async Task AttachClipboardLocked(IphoneSession session, CancellationToken ct)
    {
        Trace.Step("src/Pages/Mirroring/AttachClipboardLocked.cs:23", "enter method");
        var server = new ClipboardServer(session, _clipboardBridge, _inboxWriter);
        server.SyncWarning += msg => _app.Log($"[Clipboard] {msg}");
        server.TransferProgressChanged += OnClipboardTransferProgressChanged;
        server.ItemSynced += OnClipboardItemSynced;
        _clipboard = server;
        try
        {
            Trace.Step("src/Pages/Mirroring/AttachClipboardLocked.cs:30", "enter try");
            Trace.Step("src/Pages/Mirroring/AttachClipboardLocked.cs:31", "before await");
            await server.StartAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Mirroring/AttachClipboardLocked.cs:34", "enter catch");
            _app.Log($"[Clipboard] Initial pasteboard attach failed ({ex.Message}); scheduling automatic retry...");
            _ = Task.Run(async () =>
            {
                try
                {
                    Trace.Step("src/Pages/Mirroring/AttachClipboardLocked.cs:39", "enter try");
                    Trace.Step("src/Pages/Mirroring/AttachClipboardLocked.cs:40", "before await");
                    await Task.Delay(1200, _lifetimeCts.Token).ConfigureAwait(false);
                    if (ReferenceEquals(_session, session) && !_app.IsShuttingDown)
                    {
                        Trace.Step("src/Pages/Mirroring/AttachClipboardLocked.cs:42", "enter if");
                        Trace.Step("src/Pages/Mirroring/AttachClipboardLocked.cs:43", "before await");
                        await server.StartAsync(_lifetimeCts.Token).ConfigureAwait(false);
                        _app.Log("[Clipboard] Pasteboard service attached on retry.");
                    }
                }
                catch (Exception retryEx)
                {
                    Trace.Step("src/Pages/Mirroring/AttachClipboardLocked.cs:48", "enter catch");
                    _app.Log($"[Clipboard] Pasteboard service unavailable: {retryEx.Message}");
                }
            }, _lifetimeCts.Token);
        }
    }
}

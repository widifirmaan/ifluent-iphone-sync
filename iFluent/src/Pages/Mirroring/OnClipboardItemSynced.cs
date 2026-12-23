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
    private void OnClipboardItemSynced(ClipboardHistoryEntry entry)
    {
        Trace.Step("src/Pages/Mirroring/OnClipboardItemSynced.cs:21", "enter method");
        string dir = entry.Origin == ClipboardOrigin.IPhone ? "iPhone -> PC" : "PC -> iPhone";
        string kind = entry.Kind switch
        {
            ClipboardContentKind.Image => "Image",
            ClipboardContentKind.File => "File",
            _ => "Text"
        };
        string detail = string.IsNullOrWhiteSpace(entry.Subtitle) ? entry.Title : $"{entry.Title} ({entry.Subtitle})";
        _app.Log($"[Clipboard] {dir} [{kind}]: {detail}");
        RaiseStateChanged();
    }
}

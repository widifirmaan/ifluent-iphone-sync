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
    private void AttachDisplaySessionEvents(DisplayMediaStreamSession activeDisplay)
    {
        Trace.Step("src/Pages/Mirroring/AttachDisplaySessionEvents.cs:21", "enter method");
        activeDisplay.AccessUnitReceived += OnVideoAccessUnitReceived;
        activeDisplay.AudioAccessUnitReceived += OnAudioAccessUnitReceived;
        activeDisplay.LogMessage += msg => _app.Log($"[Display] {msg}");
        activeDisplay.StreamFaulted += msg =>
        {
            _app.Log($"[Display] {msg}");
            if (!_app.IsShuttingDown &&
                ReferenceEquals(_displaySession, activeDisplay) &&
                (msg.StartsWith("Display ", StringComparison.Ordinal) ||
                 msg.StartsWith("Audio ", StringComparison.Ordinal)))
            {
                Trace.Step("src/Pages/Mirroring/AttachDisplaySessionEvents.cs:32", "enter if");
                _ = HandleDisplayStreamLostAsync(activeDisplay, msg);
            }
        };
    }
}

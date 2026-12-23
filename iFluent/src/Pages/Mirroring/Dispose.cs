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
    public void Dispose()
    {
        Trace.Step("src/Pages/Mirroring/Dispose.cs:21", "enter method");
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            Trace.Step("src/Pages/Mirroring/Dispose.cs:23", "enter if");
            return;
        }
        _audioPresenter.Dispose();
        _presenter.Dispose();
        _clipboardBridge.DetachWindowHandle();
    }
}

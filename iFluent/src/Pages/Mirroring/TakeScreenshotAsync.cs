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
    // Proses ini mengambil screenshot: frame mirror disimpan PNG di Pictures\IphoneFluent, disalin ke clipboard
    // kedua sisi, lalu combo hardware Power + VolumeUp dikirim ke iPhone supaya iOS juga menyimpannya di Photos.
    public async Task<string?> TakeScreenshotAsync()
    {
        Trace.Step("src/Pages/Mirroring/TakeScreenshotAsync.cs:23", "enter method");
        Trace.Step("src/Pages/Mirroring/TakeScreenshotAsync.cs:24", "check if");
        if (Interlocked.Exchange(ref _screenshotGate, 1) != 0) return null;

        _isScreenshotInProgress = true;
        RaiseStateChanged();
        try
        {
            Trace.Step("src/Pages/Mirroring/TakeScreenshotAsync.cs:29", "enter try");
            byte[]? rgba = null;
            uint w = 0;
            uint h = 0;
            byte[]? png = null;
            await Task.Run(async () =>
            {
                rgba = _presenter.TryCaptureFrameRgba(out w, out h);
                if (rgba is not null && w > 0 && h > 0)
                {
                    Trace.Step("src/Pages/Mirroring/TakeScreenshotAsync.cs:38", "enter if");
                    png = await ImageTranscoder.EncodeRgbaToPngAsync(rgba, (int)w, (int)h).ConfigureAwait(false);
                }
            }).ConfigureAwait(false);

            if (rgba is null || w == 0 || h == 0)
            {
                Trace.Step("src/Pages/Mirroring/TakeScreenshotAsync.cs:44", "enter if");
                _app.Log("[Screenshot] No frame available yet.");
                return null;
            }
            if (png is null)
            {
                Trace.Step("src/Pages/Mirroring/TakeScreenshotAsync.cs:49", "enter if");
                _app.Log("[Screenshot] PNG encode failed.");
                return null;
            }

            string dir = AppData.SubDirectory("screenshots");
            Directory.CreateDirectory(dir);
            string fileName = $"screenshot-{DateTime.Now:yyyyMMdd-HHmmss}.png";
            string path = Path.Combine(dir, fileName);
            Trace.Step("src/Pages/Mirroring/TakeScreenshotAsync.cs:58", "before await");
            await File.WriteAllBytesAsync(path, png).ConfigureAwait(false);
            _app.Log($"[Screenshot] Saved to PC: {path}");

            if (_clipboard is { } clipboard)
            {
                try { await clipboard.PushImagePngToBothAsync(png, fileName).ConfigureAwait(false); }
                catch (Exception ex) { _app.Log($"[Screenshot] Clipboard copy skipped: {ex.Message}"); }
            }

            if (Volatile.Read(ref _hid) is not null)
            {
                Trace.Step("src/Pages/Mirroring/TakeScreenshotAsync.cs:68", "enter if");
                Trace.Step("src/Pages/Mirroring/TakeScreenshotAsync.cs:69", "before await");
                await _input.PressButtonsTogetherAsync([IndigoButtonKind.PowerLock, IndigoButtonKind.VolumeUp], holdMs: 70).ConfigureAwait(false);
                _app.Log("[Screenshot] Hardware combo sent (Power + VolumeUp).");
            }
            return path;
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Mirroring/TakeScreenshotAsync.cs:75", "enter catch");
            _app.Log($"[Screenshot] Failed: {ex.Message}");
            return null;
        }
        finally
        {
            Trace.Step("src/Pages/Mirroring/TakeScreenshotAsync.cs:80", "enter finally");
            _isScreenshotInProgress = false;
            Volatile.Write(ref _screenshotGate, 0);
            RaiseStateChanged();
        }
    }
}

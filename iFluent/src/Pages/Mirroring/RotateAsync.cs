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
    // Proses ini memutar orientasi iPhone lewat devicecontrol, lalu menyelaraskan rotasi viewer dan HID.
    // Jika Portrait Orientation Lock aktif, hanya tampilan mirror yang diputar dan banner peringatan ditampilkan.
    public async Task RotateAsync(RotationDirection dir)
    {
        Trace.Step("src/Pages/Mirroring/RotateAsync.cs:23", "enter method");
        bool wasLandscape = IsLandscape || _currentRotationDegrees is 90 or 270;
        OrientationState? deviceState = null;

        if (_orientation is { } ori)
        {
            try
            {
                Trace.Step("src/Pages/Mirroring/RotateAsync.cs:30", "enter try");
                deviceState = await ori.RotateAsync(dir, _lifetimeCts.Token).ConfigureAwait(false);
                if (deviceState.IsLocked)
                {
                    Trace.Step("src/Pages/Mirroring/RotateAsync.cs:33", "enter if");
                    _app.RaiseBanner("iPhone Portrait Orientation Lock is ON — rotating mirror view only.", BannerKind.Warning);
                }
            }
            catch (Exception ex)
            {
                Trace.Step("src/Pages/Mirroring/RotateAsync.cs:38", "enter catch");
                _app.Log($"[Orientation] Device control notice: {ex.Message}");
            }
        }

        string? devOrient = deviceState is null
            ? null
            : (deviceState.Orientation.ToLowerInvariant() is "faceup" or "facedown"
                ? deviceState.NonFlatOrientation.ToLowerInvariant()
                : deviceState.Orientation.ToLowerInvariant());

        int deviceReportedDeg = devOrient switch
        {
            "landscapeleft" => 270,
            "landscaperight" => 90,
            "portraitupsidedown" => 180,
            _ => 0
        };

        var rawSize = _presenter.CurrentVideoSize;
        bool streamIsNaturallyLandscape = _presenter.ManualRotationDegrees == 0 && rawSize.Width > rawSize.Height;

        int nextViewerRot;
        int nextHidRot;
        if (deviceReportedDeg != 0 && !streamIsNaturallyLandscape)
        {
            Trace.Step("src/Pages/Mirroring/RotateAsync.cs:63", "enter if");
            nextViewerRot = deviceReportedDeg;
            nextHidRot = deviceReportedDeg;
        }
        else if (deviceReportedDeg == 0 && streamIsNaturallyLandscape)
        {
            Trace.Step("src/Pages/Mirroring/RotateAsync.cs:68", "enter else if");
            nextViewerRot = wasLandscape ? 90 : 0;
            nextHidRot = nextViewerRot == 90 ? 0 : 270;
        }
        else
        {
            Trace.Step("src/Pages/Mirroring/RotateAsync.cs:73", "enter else");
            nextViewerRot = wasLandscape ? 0 : (dir == RotationDirection.Right ? 270 : 90);
            nextHidRot = nextViewerRot;
        }

        _currentRotationDegrees = nextHidRot;
        _presenter.SetManualRotationDegrees(nextViewerRot);

        if (_displaySession is { } disp)
        {
            try { await disp.RequestKeyframeAsync().ConfigureAwait(false); } catch { }
        }

        _app.Log($"[Orientation] Rotated {dir} -> viewer={nextViewerRot}° hid={nextHidRot}° (device={deviceState?.Orientation ?? "n/a"}, locked={deviceState?.IsLocked ?? false})");
        RaiseStateChanged();
    }
}

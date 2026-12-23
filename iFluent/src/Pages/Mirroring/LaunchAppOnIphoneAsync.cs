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
    // Proses ini membuka aplikasi asal notifikasi di iPhone lewat CoreDevice appservice (launchapplication).
    public async Task<bool> LaunchAppOnIphoneAsync(string? bundleIdentifier)
    {
        Trace.Step("src/Pages/Mirroring/LaunchAppOnIphoneAsync.cs:22", "enter method");
        if (_app.IsShuttingDown || string.IsNullOrWhiteSpace(bundleIdentifier))
        {
            Trace.Step("src/Pages/Mirroring/LaunchAppOnIphoneAsync.cs:24", "enter if");
            return false;
        }
        var session = _session;
        if (session is null)
        {
            Trace.Step("src/Pages/Mirroring/LaunchAppOnIphoneAsync.cs:29", "enter if");
            return false;
        }

        try
        {
            Trace.Step("src/Pages/Mirroring/LaunchAppOnIphoneAsync.cs:34", "enter try");
            using var launchCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
            launchCts.CancelAfter(TimeSpan.FromSeconds(6));
            _app.Log($"[Launch] Opening {bundleIdentifier} on iPhone...");
            var client = await session.OpenCoreDeviceServiceAsync(AppServiceRsdServiceName, launchCts.Token).ConfigureAwait(false);
            await using (client.ConfigureAwait(false))
            {
                var input = new Dictionary<string, PlistValue>(StringComparer.Ordinal)
                {
                    ["applicationSpecifier"] = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
                    {
                        ["bundleIdentifier"] = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
                        {
                            ["_0"] = PlistValue.String(bundleIdentifier)
                        })
                    }),
                    ["options"] = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
                    {
                        ["arguments"] = PlistValue.Array(),
                        ["environmentVariables"] = PlistValue.Dict(),
                        ["standardIOUsesPseudoterminals"] = PlistValue.Boolean(true),
                        ["startStopped"] = PlistValue.Boolean(false),
                        ["terminateExisting"] = PlistValue.Boolean(false),
                        ["user"] = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
                        {
                            ["active"] = PlistValue.Boolean(true),
                            ["shortName"] = PlistValue.String("mobile")
                        }),
                        ["platformSpecificOptions"] = PlistValue.Data(PlistCodec.ToBinaryBytes(PlistValue.Dict()))
                    }),
                    ["standardIOIdentifiers"] = PlistValue.Dict()
                };

                Trace.Step("src/Pages/Mirroring/LaunchAppOnIphoneAsync.cs:67", "before await");
                await client.InvokeWithPlistAsync(LaunchApplicationFeature, input, launchCts.Token).ConfigureAwait(false);
                try { await Task.Delay(250, launchCts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { }
            }
            _app.Log($"[Launch] Opened {bundleIdentifier} on iPhone.");
            return true;
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Mirroring/LaunchAppOnIphoneAsync.cs:74", "enter catch");
            _app.Log($"[Launch] Could not open {bundleIdentifier} on iPhone: {ex.Message}");
            return false;
        }
    }
}

using IphoneFluent.AppleProtocol.Lockdown;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.RemotePairing;
using IphoneFluent.AppleProtocol.RemoteXpc;
using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Tunnel;
using IphoneFluent.AppleProtocol.Usbmux;

namespace iFluent;

public sealed partial class PairingFlow
{
    private async Task<bool> TryEnableDeveloperModeAsync(UsbDevice device, CancellationToken ct)
    {
        Trace.Step("src/TryEnableDeveloperModeAsync.cs:14", "enter method");
        // Proses ini membaca status Developer Mode dari Lockdown; jika sudah ON langsung selesai.
        // Jika OFF, service AMFI dibuka untuk Reveal -> Enable -> Accept, lalu status dicek ulang.
        // Jika semua upaya gagal, hasilnya false dan pemanggil meminta user menyalakan manual.
        var lockdown = device.Lockdown;
        if (await lockdown.GetDeveloperModeStatusViaLockdownAsync(ct).ConfigureAwait(false))
        {
            Trace.Step("src/TryEnableDeveloperModeAsync.cs:20", "enter if");
            return true;
        }

        try
        {
            Trace.Step("src/TryEnableDeveloperModeAsync.cs:25", "enter try");
            var ep = await lockdown.StartServiceAsync(AmfiClient.LockdownServiceName, device.Record.EscrowBag, ct).ConfigureAwait(false);
            Stream amfiStream = await OpenLockdownServiceStreamAsync(device.UsbDeviceId, ep, device.Record, ct).ConfigureAwait(false);
            await using (amfiStream)
            using (var amfi = new AmfiClient(amfiStream))
            {
                Trace.Step("src/TryEnableDeveloperModeAsync.cs:30", "enter using");
                if (await amfi.GetDeveloperModeStatusAsync(ct).ConfigureAwait(false))
                {
                    Trace.Step("src/TryEnableDeveloperModeAsync.cs:32", "enter if");
                    return true;
                }

                Report(PairingStep.DeveloperMode, 32, "Enabling Developer Mode on iPhone...");
                try { await amfi.RevealDeveloperModeOptionAsync(ct).ConfigureAwait(false); } catch { }
                try { await amfi.EnableDeveloperModeAsync(ct).ConfigureAwait(false); } catch { }
                Trace.Step("src/TryEnableDeveloperModeAsync.cs:39", "before await");
                await Task.Delay(250, ct).ConfigureAwait(false);
                try { await amfi.AcceptDeveloperModeAsync(ct).ConfigureAwait(false); } catch { }

                if (await amfi.GetDeveloperModeStatusAsync(ct).ConfigureAwait(false))
                {
                    Trace.Step("src/TryEnableDeveloperModeAsync.cs:43", "enter if");
                    return true;
                }
            }
        }
        catch (OperationCanceledException)
        {
            Trace.Step("src/TryEnableDeveloperModeAsync.cs:49", "enter catch");
            throw;
        }
        catch
        {
            Trace.Step("src/TryEnableDeveloperModeAsync.cs:53", "enter catch");
            // Best effort; re-check via Lockdown below.
        }

        return await lockdown.GetDeveloperModeStatusViaLockdownAsync(ct).ConfigureAwait(false);
    }
}

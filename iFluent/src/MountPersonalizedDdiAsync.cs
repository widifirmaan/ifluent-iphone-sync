using IphoneFluent.AppleProtocol.Ddi;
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
    private async Task MountPersonalizedDdiAsync(UsbDevice device, CancellationToken ct)
    {
        Trace.Step("src/MountPersonalizedDdiAsync.cs:15", "enter method");
        // Proses ini membuka mobile_image_mounter lalu mengecek apakah image "Personalized" sudah terpasang.
        // Jika belum, DDI diunduh/dicari di cache, lalu tiga file (Image.dmg, trustcache, BuildManifest) dibaca
        // dan di-mount dengan ECID iPhone. Jika gagal, error diteruskan ke pemanggil tunnel.
        Report(PairingStep.DeveloperDiskImage, 70, "Checking Personalized Developer Disk Image...");
        async Task<Stream> OpenMounterAsync(CancellationToken token)
        {
            var ep = await device.Lockdown
                .StartServiceAsync(MobileImageMounterClient.LockdownServiceName, device.Record.EscrowBag, token).ConfigureAwait(false);
            return await OpenLockdownServiceStreamAsync(device.UsbDeviceId, ep, device.Record, token).ConfigureAwait(false);
        }

        await using var initialStream = await OpenMounterAsync(ct).ConfigureAwait(false);
        using var mounter = new MobileImageMounterClient(initialStream);
        if (await mounter.IsImageMountedAsync("Personalized", ct).ConfigureAwait(false))
        {
            Trace.Step("src/MountPersonalizedDdiAsync.cs:30", "enter if");
            return;
        }

        string ddiDir = await DdiManager.EnsureDdiDownloadedAsync(
            DdiKind.Personalized,
            (pct, msg) => _progress?.Report(new PairingProgress(PairingStep.DeveloperDiskImage, pct, msg)),
            ct).ConfigureAwait(false);
        byte[] image = await File.ReadAllBytesAsync(Path.Combine(ddiDir, "Image.dmg"), ct).ConfigureAwait(false);
        byte[] trustcache = await File.ReadAllBytesAsync(Path.Combine(ddiDir, "Image.dmg.trustcache"), ct).ConfigureAwait(false);
        byte[] manifest = await File.ReadAllBytesAsync(Path.Combine(ddiDir, "BuildManifest.plist"), ct).ConfigureAwait(false);

        Report(PairingStep.DeveloperDiskImage, 78, "Mounting Personalized Developer Disk Image...");
        Trace.Step("src/MountPersonalizedDdiAsync.cs:43", "before await");
        await mounter.MountPersonalizedAsync(OpenMounterAsync, image, trustcache, manifest, device.Info.Ecid, ct).ConfigureAwait(false);
    }
}

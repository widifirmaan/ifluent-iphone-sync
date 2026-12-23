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
    private async Task ProvisionRemotePairingAsync(UsbDevice device, bool forceFreshPair, CancellationToken ct)
    {
        Trace.Step("src/ProvisionRemotePairingAsync.cs:14", "enter method");
        // Proses ini membuka service RemotePairing lewat USB, lalu menukar/memverifikasi identitas Ed25519 + AltIrk.
        // Jika identity lama tersimpan dan masih valid, dipakai ulang; jika ditolak iPhone, Pair-Setup baru dijalankan.
        // Jika service tidak memberi port atau setup gagal, user diminta unlock iPhone lalu Retry.
        Report(PairingStep.RemotePairing, 35, "Provisioning wireless RemotePairing keys...");
        try
        {
            Trace.Step("src/ProvisionRemotePairingAsync.cs:20", "enter try");
            LockdownServiceEndpoint rpEp = await device.Lockdown
                .StartServiceAsync(RemotePairingLockdownServiceName, device.Record.EscrowBag, ct).ConfigureAwait(false);
            if (rpEp is not { Port: > 0 })
            {
                throw new ActionRequiredException(
                    "Wireless Pairing Unavailable",
                    $"RemotePairing service did not expose a port on \"{device.Info.Name}\". Unlock your iPhone on USB and click Retry.");
            }

            var stored = _vault.LoadDevice(device.Udid);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));

            RemotePairingIdentity? identity = null;
            PeerDeviceInfo? peer = null;

            if (!forceFreshPair && stored?.RemotePairingIdentity is { } existingId)
            {
                try
                {
                    Trace.Step("src/ProvisionRemotePairingAsync.cs:40", "enter try");
                    await using Stream verifyStream = await OpenLockdownServiceStreamAsync(
                        device.UsbDeviceId, rpEp, device.Record, timeoutCts.Token).ConfigureAwait(false);
                    using var verifyClient = new RemotePairingClient(verifyStream, _hostName);
                    (identity, peer) = await verifyClient.PairOrVerifyAsync(existingId, null, timeoutCts.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!timeoutCts.IsCancellationRequested &&
                                           ex is RemotePairingException or EndOfStreamException or IOException)
                {
                    Trace.Step("src/ProvisionRemotePairingAsync.cs:48", "enter catch");
                    // Device rejected the stale key; reopen a clean Lockdown service for fresh Pair-Setup.
                    rpEp = await device.Lockdown
                        .StartServiceAsync(RemotePairingLockdownServiceName, device.Record.EscrowBag, timeoutCts.Token).ConfigureAwait(false);
                }
            }

            if (identity is null)
            {
                Trace.Step("src/ProvisionRemotePairingAsync.cs:56", "enter if");
                await using Stream setupStream = await OpenLockdownServiceStreamAsync(
                    device.UsbDeviceId, rpEp, device.Record, timeoutCts.Token).ConfigureAwait(false);
                using var setupClient = new RemotePairingClient(setupStream, _hostName);
                (identity, peer) = await setupClient.PairOrVerifyAsync(null, null, timeoutCts.Token).ConfigureAwait(false);
            }

            var updated = (stored ?? new StoredDeviceRecord { Udid = device.Udid }) with
            {
                DeviceName = peer?.Name ?? device.Info.Name,
                DeviceModel = peer?.Model ?? device.Info.ProductType,
                BluetoothMac = string.IsNullOrWhiteSpace(device.Info.BluetoothMac) ? stored?.BluetoothMac : device.Info.BluetoothMac,
                RemotePairingIdentity = identity,
                LockdownPairRecordXml = device.Record.ToXmlBytes()
            };
            _vault.SaveDevice(updated);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ActionRequiredException)
        {
            Trace.Step("src/ProvisionRemotePairingAsync.cs:74", "enter catch");
            throw new ActionRequiredException(
                "Wireless Pairing Setup Failed",
                $"Could not provision wireless pairing keys on \"{device.Info.Name}\". Keep your iPhone unlocked on USB and click Retry.",
                ex);
        }
    }
}

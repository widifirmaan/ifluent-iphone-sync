using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using IphoneFluent.AppleProtocol.Ddi;
using IphoneFluent.AppleProtocol.Discovery;
using IphoneFluent.AppleProtocol.Lockdown;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.RemotePairing;
using IphoneFluent.AppleProtocol.RemoteXpc;
using IphoneFluent.AppleProtocol.Security;
using IphoneFluent.AppleProtocol.Tunnel;
using IphoneFluent.AppleProtocol.Usbmux;

namespace IphoneFluent.AppleProtocol;

public enum ConnectionTransportKind
{
    Usb,
    Wifi,
    Tailscale
}

public sealed record ConnectWirelessOptions(
    bool TailscaleEnabled = false,
    bool PreferTailscale = false,
    bool TailscaleOnly = false,
    string? OverrideTailscaleIp = null);

public enum ConnectionPhase
{
    Idle,
    UsbDetected,
    WaitingForTrust,
    ProvisioningWifiAndDdi,
    WaitingForPinSetup,
    ConnectedUsb,
    SearchingWifi,
    ConnectingWifi,
    ConnectedWifi,
    Error,
    WaitingForUsbUnplug
}

public sealed record ConnectedDeviceInfo(
    string Udid,
    string Name,
    string Model,
    string ProductVersion,
    ulong Ecid,
    ConnectionTransportKind Transport,
    string? WifiIp,
    bool DeveloperModeEnabled,
    string? BluetoothMac = null);

/// <summary>
/// Exception carrying actionable user instructions for a failed USB provisioning step so the UI can
/// show what action is required (e.g. Trust, Developer Mode, DDI, RemotePairing) with a Retry button.
/// </summary>
public sealed class UsbSetupStepException : Exception
{
    public string ActionTitle { get; }
    public string UserActionMessage { get; }

    public UsbSetupStepException(string actionTitle, string userActionMessage, Exception? innerException = null)
        : base(userActionMessage, innerException)
    {
        ActionTitle = actionTitle;
        UserActionMessage = userActionMessage;
    }
}

/// <summary>
/// Live tunnel + RSD session to an iPhone over either USB CoreDeviceProxy or Wi-Fi RemotePairing TLS-PSK.
/// </summary>
public sealed class IphoneSession : IAsyncDisposable, IDisposable
{
    private readonly SemaphoreSlim _rsdRefreshLock = new(1, 1);
    private long _lastRsdRefreshTickMs;

    public ConnectedDeviceInfo Device { get; }
    public UserspaceIpv6TunnelStack Tunnel { get; }
    public RsdHandshake Rsd { get; private set; }

    public IphoneSession(ConnectedDeviceInfo device, UserspaceIpv6TunnelStack tunnel, RsdHandshake rsd)
    {
        Device = device;
        Tunnel = tunnel;
        Rsd = rsd;
    }

    public async Task RefreshRsdAsync(CancellationToken ct = default)
    {
        if (Tunnel.Info.ServerRsdPort == 0)
        {
            return;
        }

        await _rsdRefreshLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            long now = Environment.TickCount64;
            if (_lastRsdRefreshTickMs > 0 && now - _lastRsdRefreshTickMs < 800)
            {
                return;
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
            await using var rsdStream = await Tunnel.OpenTcpStreamAsync(Tunnel.Info.ServerRsdPort, timeoutCts.Token)
                .ConfigureAwait(false);
            Rsd = await RsdHandshake.PerformAsync(rsdStream, timeoutCts.Token).ConfigureAwait(false);
            _lastRsdRefreshTickMs = Environment.TickCount64;
        }
        finally
        {
            try { _rsdRefreshLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    public async Task<Stream> OpenServiceStreamAsync(string rsdServiceName, CancellationToken ct = default)
    {
        var svc = Rsd.GetRequiredService(rsdServiceName);
        try
        {
            return await Tunnel.OpenTcpStreamAsync(svc.Port, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
                                   Tunnel.Info.ServerRsdPort != 0 &&
                                   ex is IOException or TimeoutException)
        {
            await RefreshRsdAsync(ct).ConfigureAwait(false);
            var refreshedSvc = Rsd.GetRequiredService(rsdServiceName);
            return await Tunnel.OpenTcpStreamAsync(refreshedSvc.Port, ct).ConfigureAwait(false);
        }
    }

    public async Task<CoreDeviceServiceClient> OpenCoreDeviceServiceAsync(string rsdServiceName, CancellationToken ct = default)
    {
        var stream = await OpenServiceStreamAsync(rsdServiceName, ct).ConfigureAwait(false);
        return await CoreDeviceServiceClient.CreateAsync(stream, ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        Tunnel.Dispose();
        try { _rsdRefreshLock.Dispose(); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        await Tunnel.DisposeAsync().ConfigureAwait(false);
        try { _rsdRefreshLock.Dispose(); } catch { }
    }
}

/// <summary>
/// Coordinates USB plug-in provisioning, DPAPI PIN onboarding, unplug detection,
/// pure C# mDNS discovery, and Wi-Fi TLS-PSK + CDTunnel + RemoteXPC session setup.
/// </summary>
public sealed class ConnectionOrchestrator : IAsyncDisposable, IDisposable
{
    public const string CoreDeviceProxyServiceName = "com.apple.internal.devicecompute.CoreDeviceProxy";
    public const string RemotePairingLockdownServiceName = "com.apple.dt.remotepairingdeviced.lockdown";

    private readonly DeviceSecretVault _vault;
    private readonly string _hostName;

    public ConnectionOrchestrator(DeviceSecretVault vault, string? hostName = null)
    {
        _vault = vault;
        _hostName = string.IsNullOrWhiteSpace(hostName) ? Environment.MachineName : hostName;
    }

    public DeviceSecretVault Vault => _vault;

    public event Action<ConnectionPhase, string>? PhaseChanged;

    public Task<IphoneSession> ProvisionUsbAndConnectAsync(
        uint usbDeviceId,
        string udid,
        Func<string, string, Task<(string? Pin, bool NoPin)>>? requestPinSetupAsync,
        Action<int, string>? onProgress = null,
        CancellationToken ct = default) =>
        ProvisionUsbAndConnectAsync(
            usbDeviceId,
            udid,
            requestPinSetupAsync,
            onProgress,
            forceFreshRemotePairing: false,
            ct);

    public async Task<IphoneSession> ProvisionUsbAndConnectAsync(
        uint usbDeviceId,
        string udid,
        Func<string, string, Task<(string? Pin, bool NoPin)>>? requestPinSetupAsync,
        Action<int, string>? onProgress,
        bool forceFreshRemotePairing,
        CancellationToken ct = default)
    {
        SetPhase(ConnectionPhase.UsbDetected, "USB iPhone detected. Reading pairing record...");
        onProgress?.Invoke(5, "Connecting to Apple usbmuxd...");

        string buid;
        PairingRecord pairRecord;
        bool fromCache = false;

        try
        {
            await using var mux = await UsbmuxClient.ConnectAsync(ct: ct).ConfigureAwait(false);
            buid = await mux.ReadBuidAsync(ct).ConfigureAwait(false);
            byte[]? muxRecordBytes = await mux.TryReadPairRecordAsync(udid, ct).ConfigureAwait(false);
            if (muxRecordBytes is not null)
            {
                pairRecord = PairingRecord.Parse(muxRecordBytes);
                fromCache = true;
            }
            else if (PairingRecord.TryLoadFromSystemLockdownDir(udid) is { } sysRecord)
            {
                pairRecord = sysRecord;
                fromCache = true;
            }
            else
            {
                pairRecord = await PairViaUsbLockdownAsync(usbDeviceId, udid, buid, onProgress, ct).ConfigureAwait(false);
                await mux.SavePairRecordAsync(udid, usbDeviceId, pairRecord.ToXmlBytes(), ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException && ex is not UsbSetupStepException)
        {
            throw new UsbSetupStepException(
                "Authorize PC on iPhone",
                "Unlock your iPhone, tap 'Trust' if prompted, keep the USB cable connected, then click Retry.",
                ex);
        }

        string devName;
        string productType;
        string productVer;
        ulong ecid;
        string? bluetoothMac;
        bool devMode = true;
        LockdownServiceEndpoint? rpEp = null;

        SetPhase(ConnectionPhase.ProvisioningWifiAndDdi, "Verifying USB Trust & Lockdown session...");
        var (lockStream, lockdown, effectiveRecord) = await OpenAuthenticatedLockdownAsync(
            usbDeviceId,
            udid,
            buid,
            pairRecord,
            fromCache,
            onProgress,
            ct).ConfigureAwait(false);
        pairRecord = effectiveRecord;

        await using (lockStream)
        using (lockdown)
        {
            devName = (await lockdown.TryGetValueAsync("DeviceName", null, ct).ConfigureAwait(false))?.AsString() ?? "iPhone";
            productType = (await lockdown.TryGetValueAsync("ProductType", null, ct).ConfigureAwait(false))?.AsString() ?? "iPhone";
            productVer = (await lockdown.TryGetValueAsync("ProductVersion", null, ct).ConfigureAwait(false))?.AsString() ?? "18.0";
            ecid = (await lockdown.TryGetValueAsync("UniqueChipID", null, ct).ConfigureAwait(false))?.AsUInt64() ?? 0;
            bluetoothMac = (await lockdown.TryGetValueAsync("BluetoothAddress", null, ct).ConfigureAwait(false))?.AsString();

            SetPhase(ConnectionPhase.ProvisioningWifiAndDdi, $"Enabling Wi-Fi sync & Developer Mode on {devName}...");
            try
            {
                await lockdown.EnableWifiConnectionsAsync(true, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new UsbSetupStepException(
                    "Enable Wi-Fi Sync Failed",
                    $"Could not enable Wi-Fi sync on \"{devName}\". Unlock your iPhone on USB and click Retry.",
                    ex);
            }

            devMode = await EnsureDeveloperModeAsync(usbDeviceId, lockdown, pairRecord, onProgress, ct).ConfigureAwait(false);
            if (!devMode)
            {
                throw new UsbSetupStepException(
                    "Enable Developer Mode on iPhone",
                    $"Developer Mode is OFF on \"{devName}\". Open Settings -> Privacy & Security -> Developer Mode on your iPhone, turn it ON, restart & unlock your iPhone while connected via USB, then click Retry.");
            }

            // Provision RemotePairing identity over USB before opening CDTunnel
            try
            {
                rpEp = await lockdown.StartServiceAsync(RemotePairingLockdownServiceName, pairRecord.EscrowBag, ct).ConfigureAwait(false);
                if (rpEp is { Port: > 0 } validRpEp)
                {
                    await ProvisionRemotePairingOverUsbAsync(
                        usbDeviceId,
                        lockdown,
                        validRpEp,
                        udid,
                        devName,
                        productType,
                        bluetoothMac,
                        pairRecord,
                        forceFreshRemotePairing,
                        onProgress,
                        ct).ConfigureAwait(false);
                }
                else
                {
                    throw new UsbSetupStepException(
                        "Wireless Pairing Unavailable",
                        $"RemotePairing service did not expose a port on \"{devName}\". Unlock your iPhone on USB and click Retry.");
                }
            }
            catch (UsbSetupStepException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new UsbSetupStepException(
                    "Wireless Pairing Setup Failed",
                    $"Could not provision wireless pairing keys on \"{devName}\". Keep your iPhone unlocked on USB and click Retry.",
                    ex);
            }

            // Ensure iOS 17-26 Personalized DDI via Lockdown mobile_image_mounter if needed
            var ddiKind = DdiManager.SelectKindForIosVersion(productVer);
            UserspaceIpv6TunnelStack? stack = null;
            RsdHandshake rsd;
            try
            {
                if (ddiKind == DdiKind.Personalized)
                {
                    await EnsurePersonalizedDdiMountedOverUsbAsync(usbDeviceId, lockdown, pairRecord, ecid, onProgress, ct)
                        .ConfigureAwait(false);
                }

                // Start CoreDeviceProxy port for USB CDTunnel + RSD verification
                onProgress?.Invoke(82, "Opening CoreDevice USB tunnel...");
                var cdpEp = await lockdown.StartServiceAsync(CoreDeviceProxyServiceName, pairRecord.EscrowBag, ct).ConfigureAwait(false);
                Stream cdpStream = await OpenLockdownServiceStreamAsync(usbDeviceId, cdpEp, pairRecord, ct).ConfigureAwait(false);
                CdTunnel cdTunnel;
                try
                {
                    cdTunnel = await CdTunnel.HandshakeAsync(cdpStream, ct).ConfigureAwait(false);
                }
                catch
                {
                    try { await cdpStream.DisposeAsync().ConfigureAwait(false); } catch { }
                    throw;
                }
                try
                {
                    stack = new UserspaceIpv6TunnelStack(cdTunnel);
                }
                catch
                {
                    try { await cdTunnel.DisposeAsync().ConfigureAwait(false); } catch { }
                    throw;
                }

                onProgress?.Invoke(88, "Performing RemoteXPC RSD handshake...");
                await using var rsdStream = await stack.OpenTcpStreamAsync(cdTunnel.Info.ServerRsdPort, ct).ConfigureAwait(false);
                rsd = await RsdHandshake.PerformAsync(rsdStream, ct).ConfigureAwait(false);

                if (ddiKind == DdiKind.Cryptex)
                {
                    await EnsureCryptexDdiInstalledAsync(stack, rsd, onProgress, ct).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                if (stack is not null)
                {
                    await stack.DisposeAsync().ConfigureAwait(false);
                }
                if (ex is OperationCanceledException)
                {
                    throw;
                }
                throw new UsbSetupStepException(
                    "Developer Image / CoreDevice Setup Failed",
                    $"Failed to mount Developer Disk Image or open CoreDevice tunnel for \"{devName}\". Unlock your iPhone, verify Windows has internet access for DDI download, and click Retry.",
                    ex);
            }

            try
            {
                if (!string.IsNullOrWhiteSpace(bluetoothMac))
                {
                    _vault.UpdateBluetoothMac(udid, bluetoothMac);
                }

                if (requestPinSetupAsync is not null)
                {
                    var stored = _vault.LoadDevice(udid);
                    if (stored is null || (!stored.NoPin && string.IsNullOrEmpty(stored.Pin)))
                    {
                        SetPhase(ConnectionPhase.WaitingForPinSetup, "Enter iPhone passcode for Wi-Fi auto-unlock...");
                        var (pin, noPin) = await requestPinSetupAsync(udid, devName).WaitAsync(ct).ConfigureAwait(false);
                        _vault.SaveDevicePin(udid, pin, noPin);
                    }
                }

                // Probe for Wi-Fi IP over LAN mDNS or usbmuxd Network entry so wireless hint is warm before unplug
                string? wifiIp = await TryDetectWifiIpAsync(udid, ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(wifiIp))
                {
                    _vault.UpdateLastWifiEndpoint(udid, wifiIp, 0);
                }

                SetPhase(ConnectionPhase.ConnectedUsb, $"USB setup complete for {devName} (iOS {productVer}).");
                onProgress?.Invoke(92, "USB setup verified.");

                var info = new ConnectedDeviceInfo(udid, devName, productType, productVer, ecid, ConnectionTransportKind.Usb, wifiIp, devMode, bluetoothMac);
                return new IphoneSession(info, stack, rsd);
            }
            catch
            {
                await stack.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
    }

    private async Task<(Stream LockStream, LockdownClient Lockdown, PairingRecord EffectiveRecord)> OpenAuthenticatedLockdownAsync(
        uint usbDeviceId,
        string udid,
        string buid,
        PairingRecord pairRecord,
        bool canRepairCache,
        Action<int, string>? onProgress,
        CancellationToken ct)
    {
        Stream? lockStream = null;
        LockdownClient? lockdown = null;
        try
        {
            lockStream = await OpenUsbPortAsync(usbDeviceId, LockdownClient.LockdownPort, ct).ConfigureAwait(false);
            lockdown = new LockdownClient(lockStream);
            await lockdown.StartSessionAsync(pairRecord, ct).ConfigureAwait(false);
            return (lockStream, lockdown, pairRecord);
        }
        catch (Exception ex) when (canRepairCache && ex is LockdownException lx &&
                                   lx.ErrorKey is not null &&
                                   (lx.ErrorKey.Contains("Pair", StringComparison.OrdinalIgnoreCase) ||
                                    lx.ErrorKey.Contains("HostID", StringComparison.OrdinalIgnoreCase)) &&
                                   !lx.IsPairingDialogPending)
        {
            try { lockdown?.Dispose(); } catch { }
            if (lockStream is not null)
            {
                try { await lockStream.DisposeAsync().ConfigureAwait(false); } catch { }
            }

            // Cached pair record was invalidated on iPhone; clear cache and re-pair via Trust prompt.
            try
            {
                await using var mux = await UsbmuxClient.ConnectAsync(ct: ct).ConfigureAwait(false);
                try { await mux.DeletePairRecordAsync(udid, ct).ConfigureAwait(false); } catch { }
                PairingRecord fresh = await PairViaUsbLockdownAsync(usbDeviceId, udid, buid, onProgress, ct).ConfigureAwait(false);
                await mux.SavePairRecordAsync(udid, usbDeviceId, fresh.ToXmlBytes(), ct).ConfigureAwait(false);

                Stream freshStream = await OpenUsbPortAsync(usbDeviceId, LockdownClient.LockdownPort, ct).ConfigureAwait(false);
                var freshLockdown = new LockdownClient(freshStream);
                try
                {
                    await freshLockdown.StartSessionAsync(fresh, ct).ConfigureAwait(false);
                    return (freshStream, freshLockdown, fresh);
                }
                catch
                {
                    freshLockdown.Dispose();
                    await freshStream.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }
            catch (Exception repairEx) when (repairEx is not OperationCanceledException && repairEx is not UsbSetupStepException)
            {
                throw new UsbSetupStepException(
                    "Authorize PC on iPhone",
                    "Trust pairing with your iPhone failed or expired. Unlock your iPhone, tap 'Trust' on the screen, and click Retry.",
                    repairEx);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException && ex is not UsbSetupStepException)
        {
            try { lockdown?.Dispose(); } catch { }
            if (lockStream is not null)
            {
                try { await lockStream.DisposeAsync().ConfigureAwait(false); } catch { }
            }
            throw new UsbSetupStepException(
                "Authorize PC on iPhone",
                "Could not open Lockdown session over USB. Unlock your iPhone, tap 'Trust' if prompted, and click Retry.",
                ex);
        }
    }

    public Task<IphoneSession> ConnectWifiAsync(
        StoredDeviceRecord record,
        Action<int, string>? onProgress = null,
        CancellationToken ct = default) =>
        ConnectWifiAsync(record, new ConnectWirelessOptions(), onProgress, ct);

    public async Task<IphoneSession> ConnectWifiAsync(
        StoredDeviceRecord record,
        ConnectWirelessOptions options,
        Action<int, string>? onProgress = null,
        CancellationToken ct = default)
    {
        if (record.RemotePairingIdentity is not { AltIrk.Length: 16 } rpId)
        {
            throw new InvalidOperationException($"Device '{record.Udid}' lacks RemotePairing credentials. Plug via USB first.");
        }

        using var overallCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        overallCts.CancelAfter(TimeSpan.FromSeconds(22));
        CancellationToken attemptCt = overallCts.Token;

        string? tsIpStr = options.TailscaleEnabled
            ? (string.IsNullOrWhiteSpace(options.OverrideTailscaleIp) ? record.TailscaleIp : options.OverrideTailscaleIp.Trim())
            : null;
        IPAddress? tsIp = IPAddress.TryParse(tsIpStr, out var parsedTs) ? parsedTs : null;
        IPAddress? lanHintIp = IPAddress.TryParse(record.LastWifiIp, out var parsedLan) ? parsedLan : null;
        bool tryTailscaleFirst = tsIp is not null && (options.PreferTailscale || record.PreferTailscale || options.TailscaleOnly);

        SetPhase(ConnectionPhase.SearchingWifi, tryTailscaleFirst ? "Searching via Tailscale..." : "Searching via Wi-Fi Lokal...");

        MdnsDiscoveredEndpoint? target = null;
        bool usingTailscale = false;

        try
        {
            if (tryTailscaleFirst)
            {
                target = await ProbeTailscaleTargetAsync(tsIp!, record, rpId.AltIrk, onProgress, attemptCt).ConfigureAwait(false);
                if (target is not null)
                {
                    usingTailscale = true;
                }
            }

            if (target is null && !options.TailscaleOnly)
            {
                if (tryTailscaleFirst)
                {
                    SetPhase(ConnectionPhase.SearchingWifi, "Tailscale unreachable. Searching via Wi-Fi Lokal...");
                }
                target = await ProbeLanTargetAsync(lanHintIp, record, rpId.AltIrk, onProgress, attemptCt).ConfigureAwait(false);
            }

            if (target is null && !tryTailscaleFirst && options.TailscaleEnabled && tsIp is not null)
            {
                SetPhase(ConnectionPhase.SearchingWifi, "Wi-Fi Lokal unreachable. Searching via Tailscale...");
                target = await ProbeTailscaleTargetAsync(tsIp, record, rpId.AltIrk, onProgress, attemptCt).ConfigureAwait(false);
                if (target is not null)
                {
                    usingTailscale = true;
                }
            }

            if (target is null)
            {
                string hint = options.TailscaleOnly || (options.TailscaleEnabled && tsIp is not null)
                    ? "iPhone not found on Wi-Fi Lokal or Tailscale (ensure Wi-Fi/Tailscale is active and iPhone is awake)."
                    : "iPhone not found on Wi-Fi Lokal (check same Wi-Fi network or log in Tailscale for fallback).";
                throw new TimeoutException(hint);
            }

            try
            {
                return await EstablishWirelessSessionAsync(record, rpId, target, usingTailscale, onProgress, attemptCt)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (!usingTailscale && !options.TailscaleOnly && options.TailscaleEnabled && tsIp is not null && ex is IOException or SocketException or TimeoutException)
            {
                SetPhase(ConnectionPhase.SearchingWifi, "Wi-Fi Lokal handshake timed out. Falling back to Tailscale...");
                var tsTarget = await ProbeTailscaleTargetAsync(tsIp, record, rpId.AltIrk, onProgress, attemptCt).ConfigureAwait(false);
                if (tsTarget is null)
                {
                    throw;
                }
                return await EstablishWirelessSessionAsync(record, rpId, tsTarget, usingTailscale: true, onProgress, attemptCt)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && overallCts.IsCancellationRequested)
        {
            throw new TimeoutException("Connection timed out while searching or pairing with iPhone.");
        }
    }

    private async Task<IphoneSession> EstablishWirelessSessionAsync(
        StoredDeviceRecord record,
        RemotePairingIdentity rpId,
        MdnsDiscoveredEndpoint target,
        bool usingTailscale,
        Action<int, string>? onProgress,
        CancellationToken ct)
    {
        string transportLabel = usingTailscale ? "Tailscale" : "Wi-Fi Lokal";
        SetPhase(ConnectionPhase.ConnectingWifi, $"Pairing via {transportLabel} ({target.IpAddress})...");
        onProgress?.Invoke(45, $"Pairing via {transportLabel} ({target.IpAddress}:{target.Port})...");

        var controlTcp = CreateLowLatencyTcpClient();
        ushort tunnelPort;
        byte[] tunnelPsk;

        using (controlTcp)
        {
            using var ctrlConnectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            ctrlConnectCts.CancelAfter(TimeSpan.FromSeconds(4));
            await controlTcp.ConnectAsync(target.IpAddress, target.Port, ctrlConnectCts.Token).ConfigureAwait(false);
            using var rp = new RemotePairingClient(controlTcp.GetStream(), _hostName);
            await rp.AttemptPairVerifyAsync(ct).ConfigureAwait(false);

            if (!await rp.TryValidatePairingAsync(rpId, ct).ConfigureAwait(false))
            {
                throw new UnauthorizedAccessException("Wireless Pair-Verify rejected by iPhone. Re-connect via USB to refresh trust.");
            }

            tunnelPsk = rp.EncryptionKey;
            tunnelPort = await rp.CreateTcpTunnelListenerAsync(ct).ConfigureAwait(false);
        }

        onProgress?.Invoke(65, $"Opening {transportLabel} TLS-PSK CDTunnel on port {tunnelPort}...");
        var dataTcp = CreateLowLatencyTcpClient();
        UserspaceIpv6TunnelStack? stack = null;
        try
        {
            using (var dataConnectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                dataConnectCts.CancelAfter(TimeSpan.FromSeconds(4));
                await dataTcp.ConnectAsync(target.IpAddress, tunnelPort, dataConnectCts.Token).ConfigureAwait(false);
            }

            var tlsStream = await TlsPskStream.AuthenticateAsClientAsync(dataTcp.GetStream(), tunnelPsk, ct).ConfigureAwait(false);
            CdTunnel cdTunnel;
            try
            {
                cdTunnel = await CdTunnel.HandshakeAsync(tlsStream, ct).ConfigureAwait(false);
            }
            catch
            {
                try { await tlsStream.DisposeAsync().ConfigureAwait(false); } catch { }
                throw;
            }
            try
            {
                stack = new UserspaceIpv6TunnelStack(cdTunnel);
            }
            catch
            {
                try { await cdTunnel.DisposeAsync().ConfigureAwait(false); } catch { }
                throw;
            }

            onProgress?.Invoke(82, "Performing Wireless RemoteXPC RSD handshake...");
            await using var rsdStream = await stack.OpenTcpStreamAsync(cdTunnel.Info.ServerRsdPort, ct).ConfigureAwait(false);
            var rsd = await RsdHandshake.PerformAsync(rsdStream, ct).ConfigureAwait(false);

        if (usingTailscale)
        {
            _vault.UpdateTailscaleEndpoint(record.Udid, target.IpAddress.ToString());
        }
        else
        {
            _vault.UpdateLastWifiEndpoint(record.Udid, target.IpAddress.ToString(), target.Port);
        }

        var info = new ConnectedDeviceInfo(
            record.Udid,
            target.Name ?? record.DeviceName ?? "iPhone",
            target.Model ?? record.DeviceModel ?? "iPhone",
            string.Empty,
            0,
            usingTailscale ? ConnectionTransportKind.Tailscale : ConnectionTransportKind.Wifi,
            target.IpAddress.ToString(),
            DeveloperModeEnabled: true,
            BluetoothMac: record.BluetoothMac);

            SetPhase(ConnectionPhase.ConnectedWifi, $"Connected over {transportLabel} ({info.Name} @ {target.IpAddress}).");
            onProgress?.Invoke(100, $"Connected via {transportLabel}.");
            return new IphoneSession(info, stack, rsd);
        }
        catch
        {
            dataTcp.Dispose();
            if (stack is not null)
            {
                await stack.DisposeAsync().ConfigureAwait(false);
            }
            throw;
        }
    }

    private static async Task<MdnsDiscoveredEndpoint?> ProbeLanTargetAsync(
        IPAddress? lanHintIp,
        StoredDeviceRecord record,
        byte[] altIrk,
        Action<int, string>? onProgress,
        CancellationToken ct)
    {
        onProgress?.Invoke(15, "Searching via Wi-Fi Lokal (mDNS)...");
        var lanWinCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        bool hintOnSameSubnet = lanHintIp is not null && IsOnActiveLocalSubnet(lanHintIp);
        Task<MdnsDiscoveredEndpoint?> mdnsTask = RunMdnsLanProbeAsync(lanHintIp, altIrk, lanWinCts.Token);
        Task<MdnsDiscoveredEndpoint?> directHintTask = hintOnSameSubnet
            ? RunDirectLanHintProbeAsync(lanHintIp!, record, lanWinCts.Token)
            : Task.FromResult<MdnsDiscoveredEndpoint?>(null);

        try
        {
            var pending = new List<Task<MdnsDiscoveredEndpoint?>> { mdnsTask };
            if (hintOnSameSubnet)
            {
                pending.Add(directHintTask);
            }

            while (pending.Count > 0)
            {
                Task<MdnsDiscoveredEndpoint?> done = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(done);
                MdnsDiscoveredEndpoint? found = await done.ConfigureAwait(false);
                if (found is not null)
                {
                    return found;
                }
            }

            return null;
        }
        finally
        {
            lanWinCts.Cancel();
            _ = DisposeAfterTasksAsync(lanWinCts, mdnsTask, directHintTask);
        }
    }

    private static async Task DisposeAfterTasksAsync(CancellationTokenSource cts, params Task[] tasks)
    {
        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch
        {
        }
        cts.Dispose();
    }

    private static async Task<MdnsDiscoveredEndpoint?> RunMdnsLanProbeAsync(
        IPAddress? lanHintIp,
        byte[] altIrk,
        CancellationToken ct)
    {
        int[] windowMs = [900, 1200, 1500];
        for (int round = 0; round < windowMs.Length; round++)
        {
            if (ct.IsCancellationRequested) break;
            TimeSpan window = TimeSpan.FromMilliseconds(windowMs[round]);
            var eps = await MdnsDiscovery.DiscoverRemotePairingAsync(
                lanHintIp,
                altIrk,
                window,
                ct).ConfigureAwait(false);

            foreach (var ep in eps)
            {
                if (MdnsDiscovery.IsVirtualOrTailscaleIpv4(ep.IpAddress))
                {
                    continue;
                }
                using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                probeCts.CancelAfter(TimeSpan.FromMilliseconds(1400));
                if (await ProbeSingleTcpPortAsync(ep.IpAddress, ep.Port, probeCts.Token).ConfigureAwait(false) is not null)
                {
                    return ep;
                }
            }

            if (round + 1 < windowMs.Length)
            {
                try { await Task.Delay(250, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            }
        }
        return null;
    }

    private static async Task<MdnsDiscoveredEndpoint?> RunDirectLanHintProbeAsync(
        IPAddress lanHintIp,
        StoredDeviceRecord record,
        CancellationToken ct)
    {
        try
        {
            // Give iPhone Wi-Fi power-save up to ~2.2s and scan dynamic RemotePairing ports in case
            // the port rotated since last session.
            using var scanBudgetCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            scanBudgetCts.CancelAfter(TimeSpan.FromMilliseconds(2200));
            ushort? openPort = await ScanOpenRemotePairingPortAsync(lanHintIp, record.LastWifiPort, scanBudgetCts.Token)
                .ConfigureAwait(false);
            if (openPort is > 0)
            {
                return new MdnsDiscoveredEndpoint(
                    lanHintIp,
                    openPort.Value,
                    string.Empty,
                    string.Empty,
                    null,
                    null,
                    record.DeviceModel,
                    record.DeviceName);
            }
        }
        catch
        {
        }
        return null;
    }

    internal static bool IsOnActiveLocalSubnet(IPAddress targetIp)
    {
        if (targetIp.AddressFamily != AddressFamily.InterNetwork || MdnsDiscovery.IsVirtualOrTailscaleIpv4(targetIp))
        {
            return false;
        }

        try
        {
            uint targetVal = BinaryPrimitives.ReadUInt32BigEndian(targetIp.GetAddressBytes());
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is System.Net.NetworkInformation.NetworkInterfaceType.Loopback
                    or System.Net.NetworkInformation.NetworkInterfaceType.Tunnel) continue;
                if (MdnsDiscovery.IsVirtualOrTunnelAdapter(nic.Name, nic.Description)) continue;

                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (MdnsDiscovery.IsVirtualOrTailscaleIpv4(ua.Address)) continue;
                    if (ua.IPv4Mask is null) continue;

                    uint localVal = BinaryPrimitives.ReadUInt32BigEndian(ua.Address.GetAddressBytes());
                    uint maskVal = BinaryPrimitives.ReadUInt32BigEndian(ua.IPv4Mask.GetAddressBytes());
                    if ((localVal & maskVal) == (targetVal & maskVal))
                    {
                        return true;
                    }
                }
            }
        }
        catch
        {
        }
        return false;
    }

    private static async Task<MdnsDiscoveredEndpoint?> ProbeTailscaleTargetAsync(
        IPAddress tailscaleIp,
        StoredDeviceRecord record,
        byte[] altIrk,
        Action<int, string>? onProgress,
        CancellationToken ct)
    {
        onProgress?.Invoke(26, "Searching via Tailscale...");
        var eps = await MdnsDiscovery.DiscoverRemotePairingUnicastAsync(
            tailscaleIp,
            altIrk,
            TimeSpan.FromMilliseconds(1200),
            ct).ConfigureAwait(false);
        if (eps.Count > 0)
        {
            return eps[0];
        }

        // mDNS (:5353) does not cross Tailscale tailnets on iOS; scan the dynamic RemotePairing port range.
        onProgress?.Invoke(34, "Scanning Tailscale RemotePairing ports...");
        ushort? openPort = await ScanOpenRemotePairingPortAsync(tailscaleIp, record.LastWifiPort, ct)
            .ConfigureAwait(false);
        if (openPort is > 0)
        {
            return new MdnsDiscoveredEndpoint(
                tailscaleIp,
                openPort.Value,
                string.Empty,
                string.Empty,
                null,
                null,
                record.DeviceModel,
                record.DeviceName);
        }

        return null;
    }

    internal static async Task<ushort?> ScanOpenRemotePairingPortAsync(
        IPAddress targetIp,
        int? preferredPort,
        CancellationToken ct)
    {
        var candidates = new List<ushort>(24);
        if (preferredPort is > 0 and <= 65535)
        {
            candidates.Add((ushort)preferredPort.Value);
        }
        for (ushort p = 49152; p <= 49172; p++)
        {
            if (preferredPort != p)
            {
                candidates.Add(p);
            }
        }

        using var scanCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        scanCts.CancelAfter(TimeSpan.FromMilliseconds(2800));

        var probeTasks = candidates.Select(port => ProbeSingleTcpPortAsync(targetIp, port, scanCts.Token)).ToList();
        while (probeTasks.Count > 0)
        {
            Task<ushort?> finished = await Task.WhenAny(probeTasks).ConfigureAwait(false);
            probeTasks.Remove(finished);
            ushort? open = await finished.ConfigureAwait(false);
            if (open.HasValue)
            {
                scanCts.Cancel();
                return open.Value;
            }
        }

        return null;
    }

    private static async Task<ushort?> ProbeSingleTcpPortAsync(IPAddress ip, ushort port, CancellationToken ct)
    {
        using var tcp = new TcpClient(ip.AddressFamily) { NoDelay = true };
        try
        {
            await tcp.ConnectAsync(ip, port, ct).ConfigureAwait(false);
            return tcp.Connected ? port : null;
        }
        catch
        {
            return null;
        }
    }

    private async Task<PairingRecord> PairViaUsbLockdownAsync(
        uint usbDeviceId,
        string udid,
        string systemBuid,
        Action<int, string>? onProgress,
        CancellationToken ct)
    {
        SetPhase(ConnectionPhase.WaitingForTrust, "Tap 'Trust' on your iPhone to authorize this PC...");
        await using var stream = await OpenUsbPortAsync(usbDeviceId, LockdownClient.LockdownPort, ct).ConfigureAwait(false);
        using var lockdown = new LockdownClient(stream);
        string hostId = AppleCrypto.CreateUuidV3Dns(_hostName);
        return await lockdown.PairWithRetryAsync(hostId, systemBuid, udid, msg => onProgress?.Invoke(12, msg), ct)
            .ConfigureAwait(false);
    }

    private async Task<bool> EnsureDeveloperModeAsync(
        uint usbDeviceId,
        LockdownClient lockdown,
        PairingRecord pairRecord,
        Action<int, string>? onProgress,
        CancellationToken ct)
    {
        bool enabled = await lockdown.GetDeveloperModeStatusViaLockdownAsync(ct).ConfigureAwait(false);
        if (enabled) return true;

        try
        {
            var ep = await lockdown.StartServiceAsync(AmfiClient.LockdownServiceName, pairRecord.EscrowBag, ct).ConfigureAwait(false);
            Stream amfiStream = await OpenLockdownServiceStreamAsync(usbDeviceId, ep, pairRecord, ct).ConfigureAwait(false);
            await using (amfiStream)
            using (var amfi = new AmfiClient(amfiStream))
            {
                enabled = await amfi.GetDeveloperModeStatusAsync(ct).ConfigureAwait(false);
                if (!enabled)
                {
                    onProgress?.Invoke(22, "Enabling Developer Mode on iPhone...");
                    try { await amfi.RevealDeveloperModeOptionAsync(ct).ConfigureAwait(false); } catch { }
                    try { await amfi.EnableDeveloperModeAsync(ct).ConfigureAwait(false); } catch { }
                    try { await Task.Delay(250, ct).ConfigureAwait(false); } catch (OperationCanceledException) { throw; }
                    try { await amfi.AcceptDeveloperModeAsync(ct).ConfigureAwait(false); } catch { }
                    enabled = await amfi.GetDeveloperModeStatusAsync(ct).ConfigureAwait(false);
                    if (!enabled)
                    {
                        enabled = await lockdown.GetDeveloperModeStatusViaLockdownAsync(ct).ConfigureAwait(false);
                        onProgress?.Invoke(25, "Developer Mode is OFF on iPhone (Settings -> Privacy & Security -> Developer Mode).");
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
        }
        return enabled;
    }

    private async Task ProvisionRemotePairingOverUsbAsync(
        uint usbDeviceId,
        LockdownClient lockdown,
        LockdownServiceEndpoint rpEp,
        string udid,
        string devName,
        string devModel,
        string? bluetoothMac,
        PairingRecord lockdownRecord,
        bool forceFreshPair,
        Action<int, string>? onProgress,
        CancellationToken ct)
    {
        onProgress?.Invoke(35, "Provisioning wireless RemotePairing keys...");
        var stored = _vault.LoadDevice(udid);
        using var pairTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        pairTimeoutCts.CancelAfter(TimeSpan.FromSeconds(30));

        RemotePairingIdentity identity;
        PeerDeviceInfo? peer;

        if (!forceFreshPair && stored?.RemotePairingIdentity is { } existingId)
        {
            try
            {
                await using Stream verifyStream = await OpenLockdownServiceStreamAsync(usbDeviceId, rpEp, lockdownRecord, pairTimeoutCts.Token)
                    .ConfigureAwait(false);
                using var verifyClient = new RemotePairingClient(verifyStream, _hostName);
                (identity, peer) = await verifyClient.PairOrVerifyAsync(existingId, null, pairTimeoutCts.Token)
                    .ConfigureAwait(false);
                goto SaveIdentity;
            }
            catch (Exception ex) when (!pairTimeoutCts.IsCancellationRequested && ex is RemotePairingException or EndOfStreamException or IOException)
            {
                // Device closed or rejected stale key; reopen a clean Lockdown service instance for fresh Pair-Setup.
                rpEp = await lockdown.StartServiceAsync(RemotePairingLockdownServiceName, lockdownRecord.EscrowBag, pairTimeoutCts.Token)
                    .ConfigureAwait(false);
            }
        }

        await using (Stream setupStream = await OpenLockdownServiceStreamAsync(usbDeviceId, rpEp, lockdownRecord, pairTimeoutCts.Token).ConfigureAwait(false))
        using (var setupClient = new RemotePairingClient(setupStream, _hostName))
        {
            (identity, peer) = await setupClient.PairOrVerifyAsync(null, null, pairTimeoutCts.Token).ConfigureAwait(false);
        }

    SaveIdentity:
        var updated = (stored ?? new StoredDeviceRecord { Udid = udid }) with
        {
            DeviceName = peer?.Name ?? devName,
            DeviceModel = peer?.Model ?? devModel,
            BluetoothMac = string.IsNullOrWhiteSpace(bluetoothMac) ? stored?.BluetoothMac : bluetoothMac,
            RemotePairingIdentity = identity,
            LockdownPairRecordXml = lockdownRecord.ToXmlBytes()
        };
        _vault.SaveDevice(updated);
    }

    private async Task EnsurePersonalizedDdiMountedOverUsbAsync(
        uint usbDeviceId,
        LockdownClient lockdown,
        PairingRecord pairRecord,
        ulong ecid,
        Action<int, string>? onProgress,
        CancellationToken ct)
    {
        async Task<Stream> OpenMounterAsync(CancellationToken token)
        {
            var ep = await lockdown.StartServiceAsync(MobileImageMounterClient.LockdownServiceName, pairRecord.EscrowBag, token)
                .ConfigureAwait(false);
            return await OpenLockdownServiceStreamAsync(usbDeviceId, ep, pairRecord, token).ConfigureAwait(false);
        }

        await using var initialStream = await OpenMounterAsync(ct).ConfigureAwait(false);
        using var mounter = new MobileImageMounterClient(initialStream);
        if (await mounter.TryLookupImageAsync("Personalized", ct).ConfigureAwait(false) is not null)
        {
            onProgress?.Invoke(78, "Personalized DDI already mounted on iPhone.");
            return;
        }

        string ddiDir = await DdiManager.EnsureDdiDownloadedAsync(DdiKind.Personalized, onProgress, ct).ConfigureAwait(false);
        byte[] image = await File.ReadAllBytesAsync(Path.Combine(ddiDir, "Image.dmg"), ct).ConfigureAwait(false);
        byte[] trustcache = await File.ReadAllBytesAsync(Path.Combine(ddiDir, "Image.dmg.trustcache"), ct).ConfigureAwait(false);
        byte[] manifest = await File.ReadAllBytesAsync(Path.Combine(ddiDir, "BuildManifest.plist"), ct).ConfigureAwait(false);

        onProgress?.Invoke(75, "Mounting Personalized Developer Disk Image...");
        await mounter.MountPersonalizedAsync(OpenMounterAsync, image, trustcache, manifest, ecid, ct).ConfigureAwait(false);
    }

    private static async Task EnsureCryptexDdiInstalledAsync(
        UserspaceIpv6TunnelStack stack,
        RsdHandshake rsd,
        Action<int, string>? onProgress,
        CancellationToken ct)
    {
        if (!rsd.TryGetService(CryptexdClient.RsdServiceName, out var cryptexSvc) || cryptexSvc is null)
        {
            return;
        }

        Task<Stream> OpenCryptexStream(CancellationToken token) =>
            stack.OpenTcpStreamAsync(cryptexSvc.Port, token);

        if (await CryptexdClient.IsDdiInstalledAsync(OpenCryptexStream, ct).ConfigureAwait(false))
        {
            onProgress?.Invoke(94, "Cryptex1 Developer Disk Image already mounted.");
            return;
        }

        string ddiDir = await DdiManager.EnsureDdiDownloadedAsync(DdiKind.Cryptex, onProgress, ct).ConfigureAwait(false);
        await CryptexdClient.InstallDdiAsync(OpenCryptexStream, ddiDir, onProgress, ct).ConfigureAwait(false);
    }

    private async Task<string?> TryDetectWifiIpAsync(string udid, CancellationToken ct)
    {
        try
        {
            await using var mux = await UsbmuxClient.ConnectAsync(ct: ct).ConfigureAwait(false);
            var list = await mux.ListDevicesAsync(ct).ConfigureAwait(false);
            var netDev = list.FirstOrDefault(d =>
                string.Equals(d.Udid, udid, StringComparison.OrdinalIgnoreCase) &&
                d.ConnectionKind == UsbmuxConnectionKind.Network &&
                d.NetworkAddress is { AddressFamily: AddressFamily.InterNetwork });
            if (netDev?.NetworkAddress is { } v4)
            {
                return v4.ToString();
            }

            var rp = _vault.LoadDevice(udid)?.RemotePairingIdentity;
            if (rp?.AltIrk is { Length: 16 } irk)
            {
                var eps = await MdnsDiscovery.DiscoverRemotePairingAsync(null, irk, TimeSpan.FromMilliseconds(550), ct).ConfigureAwait(false);
                if (eps.Count > 0)
                {
                    _vault.UpdateLastWifiEndpoint(udid, eps[0].IpAddress.ToString(), eps[0].Port);
                    return eps[0].IpAddress.ToString();
                }
            }
        }
        catch
        {
        }
        return _vault.LoadDevice(udid)?.LastWifiIp;
    }

    private static async Task<Stream> OpenLockdownServiceStreamAsync(
        uint deviceId,
        LockdownServiceEndpoint ep,
        PairingRecord pairRecord,
        CancellationToken ct)
    {
        Stream stream = await OpenUsbPortAsync(deviceId, ep.Port, ct).ConfigureAwait(false);
        if (!ep.EnableServiceSsl)
        {
            return stream;
        }

        try
        {
            return await LockdownClient.UpgradeToTlsAsync(stream, pairRecord, ct).ConfigureAwait(false);
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<Stream> OpenUsbPortAsync(uint deviceId, ushort port, CancellationToken ct)
    {
        var mux = await UsbmuxClient.ConnectAsync(ct: ct).ConfigureAwait(false);
        try
        {
            return await mux.ConnectToPortAsync(deviceId, port, ct).ConfigureAwait(false);
        }
        catch
        {
            mux.Dispose();
            throw;
        }
    }

    private static TcpClient CreateLowLatencyTcpClient() => new() { NoDelay = true };

    private void SetPhase(ConnectionPhase phase, string message) =>
        PhaseChanged?.Invoke(phase, message);

    public void Dispose() { }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

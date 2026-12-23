using System.Buffers.Binary;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using IphoneFluent.AppleProtocol.Plist;

namespace IphoneFluent.AppleProtocol.Lockdown;

public sealed class LockdownException : Exception
{
    public string? ErrorKey { get; }

    public LockdownException(string message, string? errorKey = null) : base(message)
    {
        ErrorKey = errorKey;
    }

    public bool IsPairingDialogPending => string.Equals(ErrorKey, "PairingDialogResponsePending", StringComparison.Ordinal);
    public bool IsUserDeniedPairing => string.Equals(ErrorKey, "UserDeniedPairing", StringComparison.Ordinal);
    public bool IsPasswordProtected => string.Equals(ErrorKey, "PasswordProtected", StringComparison.Ordinal);
    public bool IsInvalidHostId => string.Equals(ErrorKey, "InvalidHostID", StringComparison.Ordinal);
    public bool IsInvalidConnection => string.Equals(ErrorKey, "InvalidConnection", StringComparison.Ordinal);
    public bool IsSessionInactive => string.Equals(ErrorKey, "SessionInactive", StringComparison.Ordinal);
    public bool IsMissingValue => string.Equals(ErrorKey, "MissingValue", StringComparison.Ordinal);
}

public sealed record LockdownServiceEndpoint(ushort Port, bool EnableServiceSsl);

// Client for Apple's lockdownd daemon (USB/Wi-Fi port 62078). Handles device pairing, StartSession TLS upgrade, Wi-Fi debug enablement, and service launches.
public sealed class LockdownClient : IAsyncDisposable, IDisposable
{
    public const ushort LockdownPort = 62078;
    private const int MaxPlistLength = 16 * 1024 * 1024;

    private Stream _stream;
    private string? _sessionId;

    public LockdownClient(Stream stream)
    {
        _stream = stream;
    }

    public Stream BaseStream => _stream;

    public async Task<PlistValue> SendAndReceiveAsync(PlistValue request, CancellationToken ct = default)
    {
        await SendPlistAsync(_stream, request, ct).ConfigureAwait(false);
        var response = await ReadPlistAsync(_stream, ct).ConfigureAwait(false);

        // Ported from pymobiledevice3 lockdown._verify_request_response: the reply must echo the
        // request name (a mismatch means the stream is out of sync or the device is in restore mode).
        string? sent = request.Get("Request")?.AsString();
        string? echoed = response.Get("Request")?.AsString();
        if (sent is not null && echoed is not null && !string.Equals(sent, echoed, StringComparison.Ordinal))
        {
            throw new LockdownException($"lockdownd replied to '{sent}' with '{echoed}'.");
        }

        if (response.Get("Error")?.AsString() is { } err)
        {
            throw new LockdownException($"lockdownd returned error: {err}", err);
        }
        return response;
    }

    public async Task<PlistValue?> TryGetValueAsync(string? key, string? domain = null, CancellationToken ct = default)
    {
        var req = new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["Label"] = PlistValue.String("iFluent"),
            ["Request"] = PlistValue.String("GetValue")
        };
        if (!string.IsNullOrEmpty(key)) req["Key"] = PlistValue.String(key);
        if (!string.IsNullOrEmpty(domain)) req["Domain"] = PlistValue.String(domain);

        // Upstream (pymobiledevice3 lockdown.LockdownClient.get_value) treats MissingValue as None.
        try
        {
            var res = await SendAndReceiveAsync(PlistValue.Dict(req), ct).ConfigureAwait(false);
            return res.Get("Value");
        }
        catch (LockdownException ex) when (string.Equals(ex.ErrorKey, "MissingValue", StringComparison.Ordinal))
        {
            return null;
        }
    }

    public async Task SetValueAsync(string key, PlistValue value, string? domain = null, CancellationToken ct = default)
    {
        var req = new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["Label"] = PlistValue.String("iFluent"),
            ["Request"] = PlistValue.String("SetValue"),
            ["Key"] = PlistValue.String(key),
            ["Value"] = value
        };
        if (!string.IsNullOrEmpty(domain)) req["Domain"] = PlistValue.String(domain);

        await SendAndReceiveAsync(PlistValue.Dict(req), ct).ConfigureAwait(false);
    }

    // Enables "Sync with this iPhone over Wi-Fi". Upstream (pymobiledevice3 lockdown_service_provider.set_enable_wifi_connections) writes EnableWifiConnections in the com.apple.mobile.wireless_lockdown domain.
    public Task EnableWifiConnectionsAsync(bool enabled = true, CancellationToken ct = default) =>
        SetValueAsync("EnableWifiConnections", PlistValue.Boolean(enabled), "com.apple.mobile.wireless_lockdown", ct);

    public async Task<bool> GetDeveloperModeStatusViaLockdownAsync(CancellationToken ct = default)
    {
        var val = await TryGetValueAsync("DeveloperModeStatus", "com.apple.security.mac.amfi", ct).ConfigureAwait(false);
        return val?.AsBool() == true;
    }

    public async Task<PairingRecord> PairOnceAsync(
        string hostId,
        string systemBuid,
        string? udid = null,
        CancellationToken ct = default)
    {
        var pubKeyVal = await TryGetValueAsync("DevicePublicKey", null, ct).ConfigureAwait(false)
            ?? throw new LockdownException("Missing DevicePublicKey in lockdownd GetValue.");
        byte[] devPubKey = pubKeyVal.AsData()
            ?? throw new LockdownException("DevicePublicKey is not binary data.");

        var wifiMacVal = await TryGetValueAsync("WiFiAddress", null, ct).ConfigureAwait(false);
        string wifiMac = wifiMacVal?.AsString() ?? string.Empty;

        var certs = CertificateGenerator.GenerateCertificates(devPubKey);

        var pairDict = new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["DevicePublicKey"] = PlistValue.Data(devPubKey),
            ["DeviceCertificate"] = PlistValue.Data(certs.DeviceCertificatePem),
            ["HostCertificate"] = PlistValue.Data(certs.HostCertificatePem),
            ["RootCertificate"] = PlistValue.Data(certs.HostCertificatePem),
            ["HostID"] = PlistValue.String(hostId),
            ["SystemBUID"] = PlistValue.String(systemBuid)
        };

        // Upstream (pymobiledevice3 lockdown.LockdownClient.pair): every request carries Label;
        // PairRecord contains DeviceCertificate/HostCertificate/RootCertificate/HostID/SystemBUID
        // (HostPrivateKey/RootPrivateKey are added to the saved record, not sent).
        var req = new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["Label"] = PlistValue.String("iFluent"),
            ["Request"] = PlistValue.String("Pair"),
            ["PairRecord"] = PlistValue.Dict(pairDict),
            ["ProtocolVersion"] = PlistValue.String("2"),
            ["PairingOptions"] = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
            {
                ["ExtendedPairingErrors"] = PlistValue.Boolean(true)
            })
        };

        var res = await SendAndReceiveAsync(PlistValue.Dict(req), ct).ConfigureAwait(false);
        byte[]? escrowBag = res.Get("EscrowBag")?.AsData();

        return new PairingRecord
        {
            DeviceCertificate = certs.DeviceCertificatePem,
            HostCertificate = certs.HostCertificatePem,
            RootCertificate = certs.RootCertificatePem,
            HostPrivateKey = certs.PrivateKeyPkcs8Pem,
            RootPrivateKey = certs.RootPrivateKeyPkcs8Pem,
            SystemBuid = systemBuid,
            HostId = hostId,
            EscrowBag = escrowBag,
            WifiMacAddress = wifiMac,
            Udid = udid
        };
    }

    public async Task<PairingRecord> PairWithRetryAsync(
        string hostId,
        string systemBuid,
        string? udid = null,
        Action<string>? statusCallback = null,
        CancellationToken ct = default)
    {
        for (int attempt = 0; attempt < 90; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await PairOnceAsync(hostId, systemBuid, udid, ct).ConfigureAwait(false);
            }
            catch (LockdownException ex) when (ex.IsPairingDialogPending || ex.IsPasswordProtected)
            {
                statusCallback?.Invoke(ex.IsPasswordProtected
                    ? "Unlock your iPhone with passcode and tap Trust."
                    : "Waiting for Trust confirmation on iPhone...");
                await Task.Delay(TimeSpan.FromSeconds(1.2), ct).ConfigureAwait(false);
            }
        }
        throw new LockdownException("Timed out waiting for iPhone Trust dialog confirmation.");
    }

    public async Task StartSessionAsync(PairingRecord record, CancellationToken ct = default)
    {
        var req = new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["Label"] = PlistValue.String("iFluent"),
            ["Request"] = PlistValue.String("StartSession"),
            ["HostID"] = PlistValue.String(record.HostId),
            ["SystemBUID"] = PlistValue.String(record.SystemBuid)
        };

        var res = await SendAndReceiveAsync(PlistValue.Dict(req), ct).ConfigureAwait(false);
        _sessionId = res.Get("SessionID")?.AsString();
        bool enableSsl = res.Get("EnableSessionSSL")?.AsBool() ?? false;
        if (enableSsl)
        {
            _stream = await UpgradeToTlsAsync(_stream, record, ct).ConfigureAwait(false);
        }
    }

    public async Task StopSessionAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(_sessionId)) return;
        var req = new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["Request"] = PlistValue.String("StopSession"),
            ["SessionID"] = PlistValue.String(_sessionId)
        };
        var res = await SendAndReceiveAsync(PlistValue.Dict(req), ct).ConfigureAwait(false);
        // Upstream (pymobiledevice3 stop_session) requires Result == Success.
        if (!string.Equals(res.Get("Result")?.AsString(), "Success", StringComparison.Ordinal))
        {
            throw new LockdownException("lockdownd did not confirm StopSession.");
        }
        _sessionId = null;
    }

    public async Task<LockdownServiceEndpoint> StartServiceAsync(
        string serviceName,
        byte[]? escrowBag = null,
        CancellationToken ct = default)
    {
        var req = new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["Label"] = PlistValue.String("iFluent"),
            ["Request"] = PlistValue.String("StartService"),
            ["Service"] = PlistValue.String(serviceName)
        };
        if (escrowBag is { Length: > 0 })
        {
            req["EscrowBag"] = PlistValue.Data(escrowBag);
        }

        var res = await SendAndReceiveAsync(PlistValue.Dict(req), ct).ConfigureAwait(false);
        ulong port = res.Get("Port")?.AsUInt64()
            ?? throw new LockdownException($"Missing Port in StartService({serviceName}) response.");
        bool useSsl = res.Get("EnableServiceSSL")?.AsBool() ?? false;
        return new LockdownServiceEndpoint((ushort)port, useSsl);
    }

    public static async Task<SslStream> UpgradeToTlsAsync(
        Stream inner,
        PairingRecord record,
        CancellationToken ct = default)
    {
        using var clientCert = CertificateGenerator.LoadSchannelClientCertificate(
            record.HostCertificate,
            record.HostPrivateKey);

        var certs = new X509Certificate2Collection { clientCert };
        var ssl = new SslStream(
            inner,
            leaveInnerStreamOpen: false,
            userCertificateValidationCallback: (_, _, _, _) => true);

        try
        {
            var opts = new SslClientAuthenticationOptions
            {
                TargetHost = "lockdownd",
                ClientCertificates = certs,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            };
            await ssl.AuthenticateAsClientAsync(opts, ct).ConfigureAwait(false);
            return ssl;
        }
        catch
        {
            await ssl.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal static async Task SendPlistAsync(Stream stream, PlistValue value, CancellationToken ct)
    {
        byte[] xml = PlistCodec.ToXmlBytes(value);
        byte[] lenPrefix = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lenPrefix, (uint)xml.Length);
        await stream.WriteAsync(lenPrefix, ct).ConfigureAwait(false);
        await stream.WriteAsync(xml, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    internal static async Task<PlistValue> ReadPlistAsync(Stream stream, CancellationToken ct)
    {
        byte[] lenPrefix = new byte[4];
        await stream.ReadExactlyAsync(lenPrefix, ct).ConfigureAwait(false);
        uint len = BinaryPrimitives.ReadUInt32BigEndian(lenPrefix);
        if (len == 0 || len > MaxPlistLength)
        {
            throw new LockdownException($"Invalid lockdownd plist length {len}.");
        }
        byte[] buf = new byte[len];
        await stream.ReadExactlyAsync(buf, ct).ConfigureAwait(false);
        return PlistCodec.Parse(buf);
    }

    public void Dispose()
    {
        _stream.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        await _stream.DisposeAsync().ConfigureAwait(false);
    }
}

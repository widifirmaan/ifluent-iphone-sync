using IphoneFluent.AppleProtocol.Plist;

namespace IphoneFluent.AppleProtocol.RemoteXpc;

public sealed record RsdServiceEntry(
    string Name,
    string Entitlement,
    ushort Port,
    bool UsesRemoteXpc,
    IReadOnlyList<string> Features,
    long? ServiceVersion);

public sealed class RsdHandshake
{
    public IReadOnlyDictionary<string, RsdServiceEntry> Services { get; }
    public string Uuid { get; }
    public long ProtocolVersion { get; }
    public IReadOnlyDictionary<string, PlistValue> Properties { get; }

    private RsdHandshake(
        Dictionary<string, RsdServiceEntry> services,
        string uuid,
        long protocolVersion,
        Dictionary<string, PlistValue> properties)
    {
        Services = services;
        Uuid = uuid;
        ProtocolVersion = protocolVersion;
        Properties = properties;
    }

    public static async Task<RsdHandshake> PerformAsync(Stream rsdStream, CancellationToken ct = default)
    {
        await using var xpc = new RemoteXpcClient(rsdStream);
        await xpc.DoHandshakeAsync(ct).ConfigureAwait(false);
        await xpc.SendDeviceHandshakeAsync(ct).ConfigureAwait(false);
        var reply = await xpc.ReceiveRootAsync(ct).ConfigureAwait(false);

        var servicesDict = reply.Get("Services")?.AsDict()
            ?? throw new InvalidDataException("Missing Services dictionary in RSD handshake response.");

        var services = new Dictionary<string, RsdServiceEntry>(StringComparer.Ordinal);
        foreach (var (name, val) in servicesDict)
        {
            var dict = val.AsDict();
            if (dict is null) continue;

            // Upstream get_service_port() does int(entry["Port"]): the peer info may carry it as a
            // string or an integer. Parse both forms.
            ushort port = 0;
            bool hasPort = false;
            if (dict.TryGetValue("Port", out var pv))
            {
                if (pv.AsString() is { } portStr)
                {
                    hasPort = ushort.TryParse(portStr, out port);
                }
                else if (pv.AsUInt64() is { } portNum && portNum is > 0 and <= ushort.MaxValue)
                {
                    port = (ushort)portNum;
                    hasPort = true;
                }
            }
            if (!hasPort)
            {
                continue;
            }

            string entitlement = dict.TryGetValue("Entitlement", out var ev) ? ev.AsString() ?? string.Empty : string.Empty;
            var props = dict.TryGetValue("Properties", out var prv) ? prv.AsDict() : null;

            bool usesXpc = props is not null && props.TryGetValue("UsesRemoteXPC", out var uv) && uv.AsBool() == true;
            long? svcVer = props is not null && props.TryGetValue("ServiceVersion", out var sv) ? sv.AsInt64() : null;
            var features = new List<string>();
            if (props is not null && props.TryGetValue("Features", out var fv) && fv.AsArray() is { } fArr)
            {
                foreach (var item in fArr)
                {
                    if (item.AsString() is { } fs)
                    {
                        features.Add(fs);
                    }
                }
            }

            services[name] = new RsdServiceEntry(name, entitlement, port, usesXpc, features, svcVer);
        }

        string uuid = reply.Get("UUID")?.AsString() ?? string.Empty;
        long protoVer = reply.Get("MessagingProtocolVersion")?.AsInt64() ?? 0;
        var rootProps = reply.Get("Properties")?.AsDict() ?? new Dictionary<string, PlistValue>(StringComparer.Ordinal);

        return new RsdHandshake(services, uuid, protoVer, rootProps);
    }

    // Ported from pymobiledevice3 remote/remote_service_discovery.py require_feature(): verify the service advertises a feature. A service with no Features list is never denied (absence of advertisement is not evidence of a missing capability).
    public void RequireFeature(string serviceName, string feature)
    {
        var entry = GetRequiredService(serviceName);
        if (entry.Features.Count > 0 && !entry.Features.Contains(feature, StringComparer.Ordinal))
        {
            throw new InvalidOperationException(
                $"RSD service '{serviceName}' does not advertise feature '{feature}'.");
        }
    }

    public RsdServiceEntry GetRequiredService(string serviceName)
    {
        if (!Services.TryGetValue(serviceName, out var entry))
        {
            throw new KeyNotFoundException($"RSD service '{serviceName}' is not advertised on this iPhone.");
        }
        return entry;
    }

    public bool TryGetService(string serviceName, out RsdServiceEntry? entry) =>
        Services.TryGetValue(serviceName, out entry);
}

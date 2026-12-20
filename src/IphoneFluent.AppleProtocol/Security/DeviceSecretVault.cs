using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace IphoneFluent.AppleProtocol.Security;

public sealed record RemotePairingIdentity(
    string Identifier,
    byte[] PublicKey,
    byte[] PrivateKey,
    byte[]? AltIrk,
    string? AccountId);

public sealed record StoredDeviceRecord
{
    public required string Udid { get; init; }
    public string? DeviceName { get; init; }
    public string? DeviceModel { get; init; }
    public string? LastWifiIp { get; init; }
    public int? LastWifiPort { get; init; }
    public string? TailscaleIp { get; init; }
    public string? BluetoothMac { get; init; }
    public bool PreferTailscale { get; init; }
    public bool NoPin { get; init; }
    public string? Pin { get; init; }
    public RemotePairingIdentity? RemotePairingIdentity { get; init; }
    public byte[]? LockdownPairRecordXml { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; init; }
}

/// <summary>
/// Persists per-iPhone unlock PINs, RemotePairing Ed25519 keys, and Wi-Fi endpoints
/// using Windows DPAPI (CurrentUser scope) so secrets are never stored in plaintext.
/// </summary>
public sealed class DeviceSecretVault
{
    private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("IphoneFluent.DeviceSecretVault.v1");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _devicesDirectory;
    private readonly object _sync = new();

    public DeviceSecretVault(string? baseDirectory = null)
    {
        string root = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IphoneFluent");
        _devicesDirectory = Path.Combine(root, "devices");
        Directory.CreateDirectory(_devicesDirectory);
    }

    public StoredDeviceRecord? LoadDevice(string udid)
    {
        if (string.IsNullOrWhiteSpace(udid)) return null;
        lock (_sync)
        {
            string path = GetDeviceFilePath(udid);
            if (!File.Exists(path)) return null;
            try
            {
                var raw = JsonSerializer.Deserialize<PersistedDeviceDto>(File.ReadAllText(path, Encoding.UTF8));
                return raw is null ? null : FromDto(raw);
            }
            catch
            {
                // Corrupted JSON or unreadable DPAPI payload: quarantine the file and treat it as missing.
                try
                {
                    string quarantine = path + ".corrupt";
                    File.Move(path, quarantine, overwrite: true);
                }
                catch
                {
                }
                return null;
            }
        }
    }

    public IReadOnlyList<StoredDeviceRecord> ListDevices()
    {
        string[] files;
        lock (_sync)
        {
            if (!Directory.Exists(_devicesDirectory)) return Array.Empty<StoredDeviceRecord>();
            files = Directory.GetFiles(_devicesDirectory, "*.vault.json");
        }

        // Parse outside the lock so a UI-thread LoadDevice never waits behind a full directory scan.
        var result = new List<StoredDeviceRecord>(files.Length);
        foreach (string file in files)
        {
            try
            {
                var raw = JsonSerializer.Deserialize<PersistedDeviceDto>(File.ReadAllText(file, Encoding.UTF8));
                if (raw is not null)
                {
                    result.Add(FromDto(raw));
                }
            }
            catch
            {
                // Skip corrupted entries rather than failing enumeration of remaining devices.
            }
        }
        return result.OrderByDescending(d => d.UpdatedAtUtc).ToList();
    }

    public void SaveDevice(StoredDeviceRecord record)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(record.Udid);
        lock (_sync)
        {
            Directory.CreateDirectory(_devicesDirectory);
            var dto = ToDto(record with { UpdatedAtUtc = DateTimeOffset.UtcNow });
            string path = GetDeviceFilePath(record.Udid);
            string tempPath = path + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(dto, JsonOptions), Encoding.UTF8);
            File.Move(tempPath, path, overwrite: true);
        }
    }

    public void SaveDevicePin(string udid, string? pin, bool noPin)
    {
        lock (_sync)
        {
            var existing = LoadDevice(udid) ?? new StoredDeviceRecord { Udid = udid };
            SaveDevice(existing with
            {
                Pin = noPin ? null : pin,
                NoPin = noPin
            });
        }
    }

    public void UpdateLastWifiEndpoint(string udid, string ipAddress, int port)
    {
        lock (_sync)
        {
            var existing = LoadDevice(udid) ?? new StoredDeviceRecord { Udid = udid };
            SaveDevice(existing with
            {
                LastWifiIp = ipAddress,
                LastWifiPort = port
            });
        }
    }

    public void UpdateTailscaleEndpoint(string udid, string? tailscaleIp, bool? preferTailscale = null)
    {
        lock (_sync)
        {
            var existing = LoadDevice(udid) ?? new StoredDeviceRecord { Udid = udid };
            SaveDevice(existing with
            {
                TailscaleIp = string.IsNullOrWhiteSpace(tailscaleIp) ? null : tailscaleIp.Trim(),
                PreferTailscale = preferTailscale ?? existing.PreferTailscale
            });
        }
    }

    public void UpdateBluetoothMac(string udid, string? bluetoothMac)
    {
        if (string.IsNullOrWhiteSpace(bluetoothMac))
        {
            return;
        }
        string normalized = bluetoothMac.Trim();
        lock (_sync)
        {
            var existing = LoadDevice(udid) ?? new StoredDeviceRecord { Udid = udid };
            if (string.Equals(existing.BluetoothMac, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            SaveDevice(existing with { BluetoothMac = normalized });
        }
    }

    public bool DeleteDevice(string udid)
    {
        lock (_sync)
        {
            string path = GetDeviceFilePath(udid);
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
    }

    public int ClearAllDevices()
    {
        lock (_sync)
        {
            if (!Directory.Exists(_devicesDirectory)) return 0;
            int removed = 0;
            foreach (string file in Directory.EnumerateFiles(_devicesDirectory, "*.vault.json*"))
            {
                try
                {
                    File.Delete(file);
                    if (file.EndsWith(".vault.json", StringComparison.OrdinalIgnoreCase))
                    {
                        removed++;
                    }
                }
                catch
                {
                }
            }
            return removed;
        }
    }

    private string GetDeviceFilePath(string udid)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(udid.Length);
        foreach (char c in udid)
        {
            sb.Append(invalid.Contains(c) ? '_' : c);
        }
        return Path.Combine(_devicesDirectory, sb + ".vault.json");
    }

    private static PersistedDeviceDto ToDto(StoredDeviceRecord record) => new()
    {
        Udid = record.Udid,
        DeviceName = record.DeviceName,
        DeviceModel = record.DeviceModel,
        LastWifiIp = record.LastWifiIp,
        LastWifiPort = record.LastWifiPort,
        TailscaleIp = record.TailscaleIp,
        BluetoothMac = record.BluetoothMac,
        PreferTailscale = record.PreferTailscale,
        NoPin = record.NoPin,
        ProtectedPinBase64 = string.IsNullOrEmpty(record.Pin)
            ? null
            : ProtectString(record.Pin),
        RemotePairing = record.RemotePairingIdentity is null
            ? null
            : new PersistedRpDto
            {
                Identifier = record.RemotePairingIdentity.Identifier,
                PublicKeyBase64 = Convert.ToBase64String(record.RemotePairingIdentity.PublicKey),
                ProtectedPrivateKeyBase64 = ProtectBytes(record.RemotePairingIdentity.PrivateKey),
                ProtectedAltIrkBase64 = record.RemotePairingIdentity.AltIrk is null
                    ? null
                    : ProtectBytes(record.RemotePairingIdentity.AltIrk),
                AccountId = record.RemotePairingIdentity.AccountId
            },
        ProtectedLockdownRecordBase64 = record.LockdownPairRecordXml is null
            ? null
            : ProtectBytes(record.LockdownPairRecordXml),
        UpdatedAtUtc = record.UpdatedAtUtc
    };

    private static StoredDeviceRecord FromDto(PersistedDeviceDto dto) => new()
    {
        Udid = dto.Udid,
        DeviceName = dto.DeviceName,
        DeviceModel = dto.DeviceModel,
        LastWifiIp = dto.LastWifiIp,
        LastWifiPort = dto.LastWifiPort,
        TailscaleIp = dto.TailscaleIp,
        BluetoothMac = dto.BluetoothMac,
        PreferTailscale = dto.PreferTailscale,
        NoPin = dto.NoPin,
        Pin = string.IsNullOrEmpty(dto.ProtectedPinBase64)
            ? null
            : TryUnprotectString(dto.ProtectedPinBase64),
        RemotePairingIdentity = dto.RemotePairing is null || !TryFromRpDto(dto.RemotePairing, out var rp)
            ? null
            : rp,
        LockdownPairRecordXml = string.IsNullOrEmpty(dto.ProtectedLockdownRecordBase64)
            ? null
            : TryUnprotectBytes(dto.ProtectedLockdownRecordBase64),
        UpdatedAtUtc = dto.UpdatedAtUtc
    };

    private static bool TryFromRpDto(PersistedRpDto dto, out RemotePairingIdentity identity)
    {
        identity = null!;
        try
        {
            identity = new RemotePairingIdentity(
                dto.Identifier,
                Convert.FromBase64String(dto.PublicKeyBase64),
                UnprotectBytes(dto.ProtectedPrivateKeyBase64),
                !string.IsNullOrEmpty(dto.ProtectedAltIrkBase64)
                    ? UnprotectBytes(dto.ProtectedAltIrkBase64)
                    : (string.IsNullOrEmpty(dto.AltIrkBase64)
                        ? null
                        : Convert.FromBase64String(dto.AltIrkBase64)),
                dto.AccountId);
            return true;
        }
        catch
        {
            return false;
        }
    }

    // A single bad secret (DPAPI under another profile, corrupted PIN) must not quarantine the
    // whole device file and wipe the pairing identity; degrade just that field to null.
    private static string? TryUnprotectString(string protectedBase64)
    {
        try { return UnprotectString(protectedBase64); }
        catch { return null; }
    }

    private static byte[]? TryUnprotectBytes(string protectedBase64)
    {
        try { return UnprotectBytes(protectedBase64); }
        catch { return null; }
    }

    private static string ProtectString(string plain) =>
        ProtectBytes(Encoding.UTF8.GetBytes(plain));

    private static string UnprotectString(string protectedBase64) =>
        Encoding.UTF8.GetString(UnprotectBytes(protectedBase64));

    private static string ProtectBytes(byte[] plain)
    {
        byte[] cipher = ProtectedData.Protect(plain, DpapiEntropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(cipher);
    }

    private static byte[] UnprotectBytes(string protectedBase64)
    {
        byte[] cipher = Convert.FromBase64String(protectedBase64);
        return ProtectedData.Unprotect(cipher, DpapiEntropy, DataProtectionScope.CurrentUser);
    }

    private sealed class PersistedDeviceDto
    {
        public string Udid { get; set; } = string.Empty;
        public string? DeviceName { get; set; }
        public string? DeviceModel { get; set; }
        public string? LastWifiIp { get; set; }
        public int? LastWifiPort { get; set; }
        public string? TailscaleIp { get; set; }
        public string? BluetoothMac { get; set; }
        public bool PreferTailscale { get; set; }
        public bool NoPin { get; set; }
        public string? ProtectedPinBase64 { get; set; }
        public PersistedRpDto? RemotePairing { get; set; }
        public string? ProtectedLockdownRecordBase64 { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; }
    }

    private sealed class PersistedRpDto
    {
        public string Identifier { get; set; } = string.Empty;
        public string PublicKeyBase64 { get; set; } = string.Empty;
        public string ProtectedPrivateKeyBase64 { get; set; } = string.Empty;
        public string? AltIrkBase64 { get; set; }
        public string? ProtectedAltIrkBase64 { get; set; }
        public string? AccountId { get; set; }
    }
}

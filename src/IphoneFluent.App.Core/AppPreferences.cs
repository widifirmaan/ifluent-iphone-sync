using System.Text;
using System.Text.Json;

namespace IphoneFluent.App.Services;

public sealed record AppPreferencesData
{
    public bool TailscaleEnabled { get; init; }
    public bool PreferTailscaleOverLan { get; init; }
    public string? DefaultTailscaleIp { get; init; }
    public bool AutoForwardAudioOnConnect { get; init; } = true;
    public bool AutoMuteIphoneSpeakerOnForward { get; init; } = true;
    public bool AutoDimScreenOnConnect { get; init; } = false;
    public bool AutoLockScreenOnStop { get; init; } = true;
    public bool ForwardNotificationsToWindows { get; init; } = true;
    public int PcAudioVolumePercent { get; init; } = 100;
}

/// <summary>
/// Persists optional user settings (including Tailscale integration flags)
/// locally in %LOCALAPPDATA%\IphoneFluent\settings.json.
/// </summary>
public sealed class AppPreferencesStore : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private const int SaveDebounceMs = 250;
    private readonly string _settingsPath;
    private readonly object _sync = new();
    private readonly Timer _saveTimer;
    private AppPreferencesData _current;
    private bool _dirty;
    private bool _disposed;

    public AppPreferencesStore(string? baseDirectory = null)
    {
        string root = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IphoneFluent");
        Directory.CreateDirectory(root);
        _settingsPath = Path.Combine(root, "settings.json");
        _saveTimer = new Timer(_ => SaveIfDirty(), null, Timeout.Infinite, Timeout.Infinite);
        _current = LoadInternal();
    }

    public AppPreferencesData Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public void Update(Func<AppPreferencesData, AppPreferencesData> transform)
    {
        lock (_sync)
        {
            _current = transform(_current);
            _dirty = true;
        }
        try
        {
            _saveTimer.Change(SaveDebounceMs, Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public AppPreferencesData ResetToDefaults()
    {
        AppPreferencesData defaults;
        lock (_sync)
        {
            _current = new AppPreferencesData();
            _dirty = true;
            defaults = _current;
            SaveCurrentLockedSafe();
        }
        return defaults;
    }

    /// <summary>Writes any pending change immediately.</summary>
    public void Flush()
    {
        lock (_sync)
        {
            SaveCurrentLockedSafe();
        }
    }

    private void SaveIfDirty()
    {
        lock (_sync)
        {
            if (!_dirty)
            {
                return;
            }
            SaveCurrentLockedSafe();
        }
    }

    private void SaveCurrentLocked()
    {
        string tmp = _settingsPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_current, JsonOptions), Encoding.UTF8);
        File.Move(tmp, _settingsPath, overwrite: true);
    }

    private void SaveCurrentLockedSafe()
    {
        try
        {
            SaveCurrentLocked();
            _dirty = false;
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        try { _saveTimer.Dispose(); } catch { }
        lock (_sync)
        {
            if (_dirty)
            {
                SaveCurrentLockedSafe();
            }
        }
    }

    private AppPreferencesData LoadInternal()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                return JsonSerializer.Deserialize<AppPreferencesData>(
                    File.ReadAllText(_settingsPath, Encoding.UTF8)) ?? new AppPreferencesData();
            }
        }
        catch
        {
        }
        return new AppPreferencesData();
    }
}

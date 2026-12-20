using System.Text;
using System.Text.Json;

namespace IphoneFluent.App.Services;

public sealed record AppPreferencesData
{
    public bool TailscaleEnabled { get; init; }
    public bool PreferTailscaleOverLan { get; init; }
    public string? DefaultTailscaleIp { get; init; }
    public bool AutoForwardAudioOnConnect { get; init; } = true;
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
    private readonly object _ioSync = new();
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
            if (_disposed)
            {
                return;
            }
            _current = transform(_current);
            _dirty = true;
            try
            {
                _saveTimer.Change(SaveDebounceMs, Timeout.Infinite);
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public AppPreferencesData ResetToDefaults()
    {
        AppPreferencesData defaults = new();
        AppPreferencesData snapshot;
        bool saved;
        lock (_ioSync)
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return defaults;
                }
                _current = defaults;
                _dirty = true;
            }
            // Preserve a concurrent Update that landed after the reset was staged.
            lock (_sync) snapshot = _current;
            saved = SaveSnapshotLocked(snapshot);
        }
        lock (_sync)
        {
            if (saved && ReferenceEquals(snapshot, _current))
            {
                _dirty = false;
            }
            else if (!saved)
            {
                try { _saveTimer.Change(2000, Timeout.Infinite); } catch (ObjectDisposedException) { }
            }
        }
        return defaults;
    }

    /// <summary>Writes any pending change immediately.</summary>
    public void Flush()
    {
        AppPreferencesData snapshot;
        bool saved;
        lock (_ioSync)
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }
                snapshot = _current;
            }
            saved = SaveSnapshotLocked(snapshot);
        }
        if (saved)
        {
            lock (_sync)
            {
                if (ReferenceEquals(snapshot, _current))
                {
                    _dirty = false;
                }
            }
        }
    }

    private void SaveIfDirty()
    {
        AppPreferencesData snapshot;
        bool saved;
        lock (_ioSync)
        {
            lock (_sync)
            {
                if (!_dirty)
                {
                    return;
                }
                snapshot = _current;
            }
            // Serialize + write outside _sync: UI thread reads Current under _sync, and holding
            // _ioSync across snapshot+write stops an older write from overwriting a newer file.
            saved = SaveSnapshotLocked(snapshot);
        }
        if (saved)
        {
            lock (_sync)
            {
                if (ReferenceEquals(snapshot, _current))
                {
                    _dirty = false;
                }
            }
        }
        else
        {
            // Disk failure: keep dirty and retry after the debounce window.
            try { _saveTimer.Change(2000, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }
    }

    private bool SaveSnapshot(AppPreferencesData data)
    {
        lock (_ioSync)
        {
            return SaveSnapshotLocked(data);
        }
    }

    private bool SaveSnapshotLocked(AppPreferencesData data)
    {
        try
        {
            string tmp = _settingsPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(data, JsonOptions), Encoding.UTF8);
            File.Move(tmp, _settingsPath, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        AppPreferencesData snapshot;
        bool dirty;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            try { _saveTimer.Dispose(); } catch { }
            snapshot = _current;
            dirty = _dirty;
            _dirty = false;
        }
        if (dirty)
        {
            SaveSnapshot(snapshot);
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

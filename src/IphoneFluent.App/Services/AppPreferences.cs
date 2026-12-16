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
    public bool AutoDimScreenOnConnect { get; init; } = true;
    public bool AutoLockScreenOnStop { get; init; } = true;
    public bool ForwardNotificationsToWindows { get; init; } = true;
    public int PcAudioVolumePercent { get; init; } = 100;
}

/// <summary>
/// Persists optional user settings (including Tailscale integration flags)
/// locally in %LOCALAPPDATA%\IphoneFluent\settings.json.
/// </summary>
public sealed class AppPreferencesStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _settingsPath;
    private readonly object _sync = new();
    private AppPreferencesData _current;

    public AppPreferencesStore(string? baseDirectory = null)
    {
        string root = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IphoneFluent");
        Directory.CreateDirectory(root);
        _settingsPath = Path.Combine(root, "settings.json");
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
            SaveCurrentLocked();
        }
    }

    public AppPreferencesData ResetToDefaults()
    {
        lock (_sync)
        {
            _current = new AppPreferencesData();
            SaveCurrentLocked();
            return _current;
        }
    }

    private void SaveCurrentLocked()
    {
        string tmp = _settingsPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_current, JsonOptions), Encoding.UTF8);
        File.Move(tmp, _settingsPath, overwrite: true);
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

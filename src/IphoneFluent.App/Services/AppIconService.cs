using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace IphoneFluent.App.Services;

/// <summary>
/// Resolves the real store artwork for an iOS bundle id via Apple's iTunes lookup API.
/// ANCS only sends a bundle identifier, never an icon image, so the artwork URL is
/// looked up once per bundle id, downloaded, cached on disk under
/// %LOCALAPPDATA%\IphoneFluent\appicons, and shared by every history row of that app.
/// System apps (com.apple.*) have no store listing and stay on the generic fallback.
/// </summary>
public sealed class AppIconService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    // Bundle ids tried without a store entry in this session, so we do not retry every row.
    private static readonly ConcurrentDictionary<string, byte> NoIcon = new(StringComparer.OrdinalIgnoreCase);
    // Bundle ids with a fetch already running, so concurrent rows share one download.
    private static readonly ConcurrentDictionary<string, byte> InFlight = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _cacheDir;

    public AppIconService(string? baseDirectory = null)
    {
        string root = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IphoneFluent");
        _cacheDir = Path.Combine(root, "appicons");
        Directory.CreateDirectory(_cacheDir);
    }

    /// <summary>Disk path of the cached PNG for a bundle id, or null. Never fetches.</summary>
    public string? GetCachedIconPath(string bundleId)
    {
        string? path = CachePath(bundleId);
        return path is not null && File.Exists(path) ? path : null;
    }

    /// <summary>True when this bundle id was already checked and has no store artwork.</summary>
    public bool HasNoIcon(string bundleId) =>
        !string.IsNullOrWhiteSpace(bundleId) && NoIcon.ContainsKey(bundleId.Trim());

    /// <summary>
    /// Fire-and-forget lookup for one bundle id. On success the PNG is written to the
    /// cache and <paramref name="onReady"/> is called with the file path. On failure the
    /// bundle id is remembered for this session and the caller keeps its fallback icon.
    /// </summary>
    public void EnsureIconAsync(string bundleId, Action<string>? onReady)
    {
        if (string.IsNullOrWhiteSpace(bundleId))
        {
            return;
        }
        string id = bundleId.Trim();
        if (GetCachedIconPath(id) is { } cached)
        {
            onReady?.Invoke(cached);
            return;
        }
        if (NoIcon.ContainsKey(id) || !InFlight.TryAdd(id, 0))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                string? url = await LookupArtworkUrlAsync(id).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(url))
                {
                    NoIcon.TryAdd(id, 0);
                    return;
                }
                byte[] png = await Http.GetByteArrayAsync(url).ConfigureAwait(false);
                if (png.Length is 0 or > 2 * 1024 * 1024)
                {
                    NoIcon.TryAdd(id, 0);
                    return;
                }
                string path = CachePath(id)!;
                string tmp = path + ".tmp";
                await File.WriteAllBytesAsync(tmp, png).ConfigureAwait(false);
                File.Move(tmp, path, overwrite: true);
                onReady?.Invoke(path);
            }
            catch
            {
                NoIcon.TryAdd(id, 0);
            }
            finally
            {
                InFlight.TryRemove(id, out _);
            }
        });
    }

    /// <summary>Creates a BitmapImage from a cached icon file.</summary>
    public static ImageSource? LoadImage(string path)
    {
        try
        {
            var img = new BitmapImage(new Uri(path));
            img.DecodePixelWidth = 96;
            return img;
        }
        catch
        {
            return null;
        }
    }

    private async Task<string?> LookupArtworkUrlAsync(string bundleId)
    {
        // Country stays unset: Apple returns the listing for the store region of the IP.
        string request = "https://itunes.apple.com/lookup?bundleId=" + Uri.EscapeDataString(bundleId);
        using var req = new HttpRequestMessage(HttpMethod.Get, request);
        req.Headers.TryAddWithoutValidation("User-Agent", "IphoneFluent/1.0");
        using HttpResponseMessage resp = await Http.SendAsync(req).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return null;
        }
        string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("results", out var results)
            || results.ValueKind != JsonValueKind.Array
            || results.GetArrayLength() == 0)
        {
            return null;
        }
        var first = results[0];
        if (first.TryGetProperty("artworkUrl100", out var art)
            && art.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(art.GetString()))
        {
            return art.GetString();
        }
        return null;
    }

    private string? CachePath(string bundleId)
    {
        if (string.IsNullOrWhiteSpace(bundleId))
        {
            return null;
        }
        string safe = string.Concat(bundleId.Trim().Select(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' ? c : '_'));
        return Path.Combine(_cacheDir, safe + ".png");
    }
}

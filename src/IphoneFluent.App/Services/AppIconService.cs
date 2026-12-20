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
    // Bundle ids with a fetch already running, so concurrent rows share one download and fan out callbacks.
    private static readonly ConcurrentDictionary<string, List<Action<string>>> InFlight = new(StringComparer.OrdinalIgnoreCase);
    // Bundle ids whose last fetch failed transiently; retried only after a cooldown.
    private static readonly ConcurrentDictionary<string, long> FailedUntilTickMs = new(StringComparer.OrdinalIgnoreCase);
    private const long RetryCooldownMs = 5 * 60_000;

    private readonly string _cacheDir;

    private const int MaxCachedIcons = 400;

    public AppIconService(string? baseDirectory = null)
    {
        string root = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IphoneFluent");
        _cacheDir = Path.Combine(root, "appicons");
        Directory.CreateDirectory(_cacheDir);
        PruneCache();
    }

    /// <summary>
    /// Keeps the icon cache bounded: one PNG per installed app is small, but uninstalled apps
    /// and store churn accumulate files forever otherwise.
    /// </summary>
    private void PruneCache()
    {
        try
        {
            var files = new DirectoryInfo(_cacheDir).GetFiles("*.png");
            if (files.Length <= MaxCachedIcons)
            {
                return;
            }
            foreach (var file in files.OrderBy(f => f.LastWriteTimeUtc).Take(files.Length - MaxCachedIcons))
            {
                try { file.Delete(); } catch { }
            }
        }
        catch
        {
        }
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
        if (NoIcon.ContainsKey(id))
        {
            return;
        }
        if (FailedUntilTickMs.TryGetValue(id, out long until) && Environment.TickCount64 < until)
        {
            return;
        }

        List<Action<string>>? ownedCallbacks = null;
        var callbacks = InFlight.GetOrAdd(id, _ =>
        {
            ownedCallbacks = new List<Action<string>>();
            return ownedCallbacks;
        });
        if (onReady is not null)
        {
            lock (callbacks)
            {
                callbacks.Add(onReady);
            }
        }
        // Re-check cache after registering in case the in-flight fetch just finished and removed itself.
        if (GetCachedIconPath(id) is { } justCached)
        {
            InFlight.TryRemove(new KeyValuePair<string, List<Action<string>>>(id, callbacks));
            bool shouldInvoke = false;
            if (onReady is not null)
            {
                lock (callbacks)
                {
                    shouldInvoke = callbacks.Remove(onReady);
                }
            }
            if (shouldInvoke)
            {
                onReady!(justCached);
            }
            return;
        }
        if (NoIcon.ContainsKey(id) ||
            (FailedUntilTickMs.TryGetValue(id, out long retryAt) && Environment.TickCount64 < retryAt))
        {
            InFlight.TryRemove(new KeyValuePair<string, List<Action<string>>>(id, callbacks));
            if (onReady is not null)
            {
                lock (callbacks)
                {
                    callbacks.Remove(onReady);
                }
            }
            return;
        }
        if (ownedCallbacks is null)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            string? readyPath = null;
            try
            {
                string? url = await LookupArtworkUrlAsync(id).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(url))
                {
                    // A real "no store listing" answer is final for the session.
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
                FailedUntilTickMs.TryRemove(id, out _);
                readyPath = path;
            }
            catch
            {
                // Transient network/disk failure: retry after a cooldown instead of pinning the
                // fallback icon for the whole session, but do not hammer the API per row.
                FailedUntilTickMs[id] = Environment.TickCount64 + RetryCooldownMs;
            }
            finally
            {
                InFlight.TryRemove(new KeyValuePair<string, List<Action<string>>>(id, ownedCallbacks));
                if (readyPath is not null)
                {
                    Action<string>[] toNotify;
                    lock (ownedCallbacks)
                    {
                        toNotify = ownedCallbacks.ToArray();
                        ownedCallbacks.Clear();
                    }
                    foreach (var cb in toNotify)
                    {
                        try { cb(readyPath); } catch { }
                    }
                }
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
            // 429/5xx are transient service issues: throw so EnsureIconAsync applies the retry
            // cooldown instead of pinning the fallback icon for the whole session.
            if ((int)resp.StatusCode >= 500 || (int)resp.StatusCode == 429)
            {
                throw new HttpRequestException($"iTunes lookup failed with {(int)resp.StatusCode}");
            }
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

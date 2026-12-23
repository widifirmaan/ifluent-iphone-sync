using System.Net.Http;
using IphoneFluent.AppleProtocol.Plist;

namespace IphoneFluent.AppleProtocol.Ddi;

public enum DdiKind
{
    Personalized,
    Cryptex
}

// Locates, validates, and atomically downloads Personalized (iOS 17-26) or Cryptex1 (iOS 27+) Developer Disk Image bundles into %LOCALAPPDATA%\IphoneFluent\ddi\.
public static class DdiManager
{
    // Ported from pymobiledevice3 services/mobile_image_mounter.py (commit 64bbc80):
    // the DDI is pinned to a build tag, not main; the cached BuildManifest must carry that
    // ProductBuildVersion or the assets are re-downloaded.
    public const string LatestDdiBuildId = "27C47";
    public const string DdiRepositoryRef = "ddi-" + LatestDdiBuildId;
    public const string DefaultBaseUrl = "https://raw.githubusercontent.com/doronz88/DeveloperDiskImage/" + DdiRepositoryRef;

    private static readonly HttpClient DownloadHttp = new()
    {
        Timeout = TimeSpan.FromMinutes(3)
    };

    private static readonly SemaphoreSlim DownloadLock = new(1, 1);

    public static DdiKind? SelectKindForIosVersion(string? productVersion)
    {
        if (string.IsNullOrWhiteSpace(productVersion)) return null;
        string majorStr = productVersion.Split('.', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        if (!int.TryParse(majorStr, out int major) || major < 17) return null;
        return major >= 27 ? DdiKind.Cryptex : DdiKind.Personalized;
    }

    public static string GetFolderName(DdiKind kind) => kind switch
    {
        DdiKind.Personalized => "Xcode_iOS_DDI_Personalized",
        DdiKind.Cryptex => "Xcode_iOS_DDI_Cryptex",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public static string[] GetRequiredFiles(DdiKind kind) => kind switch
    {
        DdiKind.Personalized => ["BuildManifest.plist", "Image.dmg", "Image.dmg.trustcache"],
        DdiKind.Cryptex => ["BuildManifest.plist", "Image.dmg", "Image.dmg.trustcache", "Image.dmg.cryptex_info", "Image.dmg.root_hash"],
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public static IEnumerable<string> GetCandidateCacheDirectories(DdiKind kind)
    {
        string folder = GetFolderName(kind);
        // Only trust DDI assets stored under this app's own directory. Third-party
        // tool caches (pymobiledevice3, other apps) are intentionally not used.
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
        {
            yield return Path.Combine(localAppData, "IphoneFluent", "ddi", folder);
        }
    }

    public static string GetPrimaryCacheDirectory(DdiKind kind) =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IphoneFluent",
            "ddi",
            GetFolderName(kind));

    public static bool IsValidDdiDirectory(DdiKind kind, string directory)
    {
        if (!Directory.Exists(directory)) return false;
        foreach (string file in GetRequiredFiles(kind))
        {
            string full = Path.Combine(directory, file);
            if (!File.Exists(full)) return false;
            if (new FileInfo(full).Length == 0) return false;
        }
        try
        {
            byte[] manifestBytes = File.ReadAllBytes(Path.Combine(directory, "BuildManifest.plist"));
            var manifest = PlistCodec.Parse(manifestBytes);
            if (manifest.AsDict() is null)
            {
                return false;
            }
            // Upstream fetch_personalized_ddi: re-download when the cached build id does not
            // match LATEST_DDI_BUILD_ID (missing ProductBuildVersion also counts as a mismatch).
            string? build = manifest.Get("ProductBuildVersion")?.AsString();
            return string.Equals(build, LatestDdiBuildId, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static async Task<string> EnsureDdiDownloadedAsync(
        DdiKind kind,
        Action<int, string>? onProgress = null,
        CancellationToken ct = default)
    {
        await DownloadLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await EnsureDdiDownloadedCoreAsync(kind, onProgress, ct).ConfigureAwait(false);
        }
        finally
        {
            DownloadLock.Release();
        }
    }

    private static async Task<string> EnsureDdiDownloadedCoreAsync(
        DdiKind kind,
        Action<int, string>? onProgress,
        CancellationToken ct)
    {
        foreach (string dir in GetCandidateCacheDirectories(kind))
        {
            if (IsValidDdiDirectory(kind, dir))
            {
                onProgress?.Invoke(70, $"Cached {GetFolderName(kind)} found locally.");
                return dir;
            }
        }

        string targetDir = GetPrimaryCacheDirectory(kind);
        Directory.CreateDirectory(targetDir);

        string[] files = GetRequiredFiles(kind);
        string folder = GetFolderName(kind);
        for (int i = 0; i < files.Length; i++)
        {
            string file = files[i];
            string dest = Path.Combine(targetDir, file);
            if (IsValidDdiFile(file, dest))
            {
                continue;
            }

            string url = $"{DefaultBaseUrl}/PersonalizedImages/{folder}/{file}";
            int pct = 10 + (i * 55) / files.Length;
            onProgress?.Invoke(pct, $"Downloading DDI asset {file} ({i + 1}/{files.Length})...");

            string part = dest + ".part";
            try
            {
                using var resp = await DownloadHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                await using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    await src.CopyToAsync(dst, ct).ConfigureAwait(false);
                }
                if (!IsValidDdiFile(file, part))
                {
                    throw new InvalidDataException($"Downloaded DDI asset '{file}' failed integrity validation.");
                }
                File.Move(part, dest, overwrite: true);
            }
            catch
            {
                if (File.Exists(part))
                {
                    try { File.Delete(part); } catch { }
                }
                throw;
            }
        }

        if (!IsValidDdiDirectory(kind, targetDir))
        {
            throw new InvalidDataException($"Downloaded DDI directory '{targetDir}' failed validation.");
        }

        onProgress?.Invoke(70, $"{GetFolderName(kind)} ready to mount.");
        return targetDir;
    }

    private static bool IsValidDdiFile(string fileName, string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0)
            {
                return false;
            }
            if (string.Equals(fileName, "BuildManifest.plist", StringComparison.OrdinalIgnoreCase))
            {
                return PlistCodec.Parse(File.ReadAllBytes(path)).AsDict() is not null;
            }
            if (fileName.EndsWith(".plist", StringComparison.OrdinalIgnoreCase))
            {
                return PlistCodec.Parse(File.ReadAllBytes(path)) is not null;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }
}

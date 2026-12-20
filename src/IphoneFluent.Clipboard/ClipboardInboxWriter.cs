using System.Text;
using IphoneFluent.AppleProtocol.Services;

namespace IphoneFluent.Clipboard;

/// <summary>
/// Atomically stages iPhone-copied files into %LOCALAPPDATA%\IphoneFluent\clipboard_inbox\
/// using temporary .part files so Windows Explorer never sees a half-written file.
/// </summary>
public sealed class ClipboardInboxWriter
{
    public const int MaxFileSizeBytes = 96 * 1024 * 1024;
    public const long MaxInboxTotalBytes = 512L * 1024 * 1024;
    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private readonly long _maxTotalBytes;
    public string InboxDirectory { get; }

    public ClipboardInboxWriter(string? baseDirectory = null, long maxTotalBytes = MaxInboxTotalBytes)
    {
        _maxTotalBytes = Math.Max(0, maxTotalBytes);
        string root = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IphoneFluent");
        InboxDirectory = Path.Combine(root, "clipboard_inbox");
        Directory.CreateDirectory(InboxDirectory);
    }

    public async Task<string> WriteAtomicAsync(
        byte[] payload,
        string uti,
        string? rawFilename,
        CancellationToken ct = default)
    {
        if (payload.Length == 0)
        {
            throw new InvalidOperationException("Received empty clipboard file payload from iPhone.");
        }
        if (payload.Length > MaxFileSizeBytes)
        {
            throw new InvalidOperationException($"Clipboard file ({payload.Length} bytes) exceeds 96 MB limit.");
        }

        Directory.CreateDirectory(InboxDirectory);
        EnsureFreeSpace(InboxDirectory, payload.Length);

        string defaultExt = PasteboardUtis.ExtensionForUti(uti);
        if (string.Equals(defaultExt, ".bin", StringComparison.OrdinalIgnoreCase) &&
            PasteboardUtis.DetectExtensionFromMagicBytes(payload) is { } sniffed)
        {
            defaultExt = sniffed;
        }
        string safeName = BuildFinalFilename(rawFilename, defaultExt);
        string partPath = AllocatePartPath(safeName);
        string finalPath = partPath[..^PartSuffix.Length];

        try
        {
            await using (var fs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 262144, useAsync: true))
            {
                await fs.WriteAsync(payload, ct).ConfigureAwait(false);
                await fs.FlushAsync(ct).ConfigureAwait(false);
            }
            try
            {
                File.Move(partPath, finalPath, overwrite: false);
            }
            catch (IOException)
            {
                // Another writer claimed the final name (or the move raced): move the staged
                // payload to a unique name instead of deleting it.
                bool moved = false;
                string stem = Path.GetFileNameWithoutExtension(safeName);
                string ext = Path.GetExtension(safeName);
                for (int i = 1; i < 1000 && !moved; i++)
                {
                    string candidate = Path.Combine(InboxDirectory, $"{stem}-{i}{ext}");
                    if (File.Exists(candidate)) continue;
                    try
                    {
                        File.Move(partPath, candidate, overwrite: false);
                        partPath = candidate;
                        finalPath = candidate;
                        moved = true;
                    }
                    catch (IOException)
                    {
                    }
                }
                if (!moved)
                {
                    string unique = Path.Combine(InboxDirectory, $"{stem}-{Guid.NewGuid():N}{ext}");
                    File.Move(partPath, unique, overwrite: false);
                    partPath = unique;
                    finalPath = unique;
                }
            }
            EnforceQuotaKeepingFile(finalPath);
            return finalPath;
        }
        catch
        {
            if (File.Exists(partPath))
            {
                try { File.Delete(partPath); } catch { }
            }
            throw;
        }
    }

    public static string SanitizeFilename(string? rawName, string defaultExt)
    {
        string decoded = Uri.UnescapeDataString(rawName ?? string.Empty);
        string leaf = decoded.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty;
        leaf = leaf.Trim().Trim('.');

        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(leaf.Length);
        foreach (char c in leaf)
        {
            sb.Append(char.IsControl(c) || invalid.Contains(c) ? '_' : c);
        }

        string cleaned = sb.ToString();
        // Windows reserves device names before the first dot (e.g. CON.tar.gz), not just the final stem.
        int firstDot = cleaned.IndexOf('.');
        string deviceBase = firstDot >= 0 ? cleaned[..firstDot] : cleaned;
        if (!string.IsNullOrEmpty(deviceBase) && ReservedWindowsNames.Contains(deviceBase))
        {
            cleaned = "_" + cleaned;
        }

        if (cleaned.Length > 120)
        {
            string ext = Path.GetExtension(cleaned);
            if (ext.Length > 16) ext = ext[..16];
            string basePart = Path.GetFileNameWithoutExtension(cleaned);
            if (basePart.Length > 96) basePart = basePart[..96];
            cleaned = basePart + ext;
        }

        return string.IsNullOrWhiteSpace(cleaned) ? $"iPhone-item{defaultExt}" : cleaned;
    }

    public void ClearInbox()
    {
        if (!Directory.Exists(InboxDirectory)) return;
        foreach (string file in Directory.EnumerateFiles(InboxDirectory))
        {
            try
            {
                File.Delete(file);
            }
            catch
            {
            }
        }
    }

    public void PruneOlderThan(TimeSpan maxAge)
    {
        if (!Directory.Exists(InboxDirectory)) return;
        DateTimeOffset cutoff = DateTimeOffset.UtcNow - maxAge;
        foreach (string file in Directory.EnumerateFiles(InboxDirectory))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff.UtcDateTime)
                {
                    File.Delete(file);
                }
            }
            catch
            {
            }
        }
    }

    private static string BuildFinalFilename(string? rawName, string defaultExt)
    {
        string sanitized = SanitizeFilename(rawName, defaultExt);
        string ext = Path.GetExtension(sanitized);
        if (string.IsNullOrEmpty(ext) && !sanitized.EndsWith(defaultExt, StringComparison.OrdinalIgnoreCase))
        {
            return sanitized + defaultExt;
        }
        return sanitized;
    }

    private const string PartSuffix = ".part";

    // Reserves the staging file atomically with FileMode.CreateNew, so two concurrent
    // writes can never pick the same destination name.
    private string AllocatePartPath(string fileName)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int i = 0; i < 1000; i++)
        {
            string candidate = i == 0 ? fileName : $"{stem}-{i}{ext}";
            if (File.Exists(Path.Combine(InboxDirectory, candidate)))
            {
                continue;
            }
            string part = Path.Combine(InboxDirectory, candidate + PartSuffix);
            try
            {
                using (new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
                return part;
            }
            catch (IOException) when (File.Exists(part))
            {
            }
        }
        string unique = Path.Combine(InboxDirectory, $"{stem}-{Guid.NewGuid():N}{ext}{PartSuffix}");
        using (new FileStream(unique, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        return unique;
    }

    private void EnforceQuotaKeepingFile(string newestFilePath)
    {
        if (_maxTotalBytes <= 0 || !Directory.Exists(InboxDirectory))
        {
            return;
        }

        try
        {
            var files = new DirectoryInfo(InboxDirectory)
                .EnumerateFiles()
                .Where(f => !f.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                .Select(f => new { f.FullName, f.Length, f.LastWriteTimeUtc })
                .OrderBy(f => f.LastWriteTimeUtc)
                .ToList();

            long total = files.Sum(f => f.Length);
            if (total <= _maxTotalBytes)
            {
                return;
            }

            foreach (var f in files)
            {
                if (total <= _maxTotalBytes) break;
                if (string.Equals(f.FullName, newestFilePath, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    File.Delete(f.FullName);
                    total -= f.Length;
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }

    private static void EnsureFreeSpace(string dir, long neededBytes)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(dir));
            if (string.IsNullOrEmpty(root)) return;
            var drive = new DriveInfo(root);
            if (drive.IsReady && drive.AvailableFreeSpace < neededBytes + 1024 * 1024)
            {
                throw new IOException("Insufficient disk space in clipboard inbox drive.");
            }
        }
        catch (IOException)
        {
            throw;
        }
        catch
        {
        }
    }
}

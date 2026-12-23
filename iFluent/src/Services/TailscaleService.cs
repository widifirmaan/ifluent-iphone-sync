using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace iFluent.Services;

public sealed record TailscalePeerInfo(
    string HostName,
    string Os,
    string Ipv4,
    bool Online,
    bool IsIos)
{
    public string DisplayLabel =>
        $"{HostName} ({Os}) • {Ipv4} • {(Online ? "Online" : "Offline")}";
}

public sealed record TailscaleStatusSnapshot(
    bool IsInstalled,
    string? CliPath,
    string BackendState,
    bool IsLoggedIn,
    string? AccountLabel,
    string? TailnetName,
    string? SelfIpv4,
    IReadOnlyList<TailscalePeerInfo> Peers,
    string SummaryText);

/// <summary>
/// Optional Windows Tailscale integration (account login/logout via official Tailscale CLI,
/// backend status polling, and iOS peer discovery from tailscale status --json).
/// </summary>
public sealed class TailscaleService
{
    public const string WindowsDownloadUrl = "https://tailscale.com/download/windows";
    public const string LatestStableMsiUrl = "https://pkgs.tailscale.com/stable/tailscale-setup-latest-amd64.msi";
    private const int ErrorCancelledWin32 = 1223;

    public static string? FindTailscaleCliPath()
    {
        string[] candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Tailscale", "tailscale.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tailscale", "tailscale.exe")
        ];

        foreach (string path in candidates)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                return path;
            }
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string full = Path.Combine(dir.Trim(), "tailscale.exe");
                if (File.Exists(full))
                {
                    return full;
                }
            }
        }

        return null;
    }

    public async Task<TailscaleStatusSnapshot> RefreshStatusAsync(CancellationToken ct = default)
    {
        string? cli = FindTailscaleCliPath();
        if (cli is null)
        {
            return new TailscaleStatusSnapshot(
                IsInstalled: false,
                CliPath: null,
                BackendState: "NotInstalled",
                IsLoggedIn: false,
                AccountLabel: null,
                TailnetName: null,
                SelfIpv4: null,
                Peers: Array.Empty<TailscalePeerInfo>(),
                SummaryText: "Tailscale is not installed on this PC (optional).");
        }

        var (exitCode, stdout, stderr) = await RunCliAsync(cli, "status --json", TimeSpan.FromSeconds(5), ct)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(stdout))
        {
            string err = string.IsNullOrWhiteSpace(stderr) ? $"exit {exitCode}" : stderr.Trim();
            return new TailscaleStatusSnapshot(
                IsInstalled: true,
                CliPath: cli,
                BackendState: "Unavailable",
                IsLoggedIn: false,
                AccountLabel: null,
                TailnetName: null,
                SelfIpv4: null,
                Peers: Array.Empty<TailscalePeerInfo>(),
                SummaryText: $"Tailscale service unavailable: {err}");
        }

        try
        {
            using var doc = JsonDocument.Parse(stdout);
            var root = doc.RootElement;

            string state = root.TryGetProperty("BackendState", out var bs) ? (bs.GetString() ?? "Unknown") : "Unknown";
            string? tailnet = root.TryGetProperty("CurrentTailnet", out var tn) &&
                              tn.ValueKind == JsonValueKind.Object &&
                              tn.TryGetProperty("Name", out var tnName)
                ? tnName.GetString()
                : null;

            string? selfIpv4 = null;
            string? accountLabel = null;
            long selfUserId = 0;

            if (root.TryGetProperty("Self", out var selfEl) && selfEl.ValueKind == JsonValueKind.Object)
            {
                if (selfEl.TryGetProperty("TailscaleIPs", out var ips) && ips.ValueKind == JsonValueKind.Array)
                {
                    selfIpv4 = FirstIpv4(ips);
                }
                if (selfEl.TryGetProperty("UserID", out var uidEl) && uidEl.ValueKind == JsonValueKind.Number)
                {
                    uidEl.TryGetInt64(out selfUserId);
                }
            }

            if (selfUserId != 0 &&
                root.TryGetProperty("User", out var userMap) &&
                userMap.ValueKind == JsonValueKind.Object &&
                userMap.TryGetProperty(selfUserId.ToString(), out var userObj) &&
                userObj.ValueKind == JsonValueKind.Object)
            {
                accountLabel =
                    (userObj.TryGetProperty("LoginName", out var ln) ? ln.GetString() : null) ??
                    (userObj.TryGetProperty("DisplayName", out var dn) ? dn.GetString() : null);
            }

            var peers = new List<TailscalePeerInfo>();
            if (root.TryGetProperty("Peer", out var peersObj) && peersObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in peersObj.EnumerateObject())
                {
                    var p = prop.Value;
                    string host = p.TryGetProperty("HostName", out var hn) ? (hn.GetString() ?? "Peer") : "Peer";
                    string os = p.TryGetProperty("OS", out var osEl) ? (osEl.GetString() ?? string.Empty) : string.Empty;
                    bool online = p.TryGetProperty("Online", out var onEl) && onEl.ValueKind == JsonValueKind.True;
                    string? ip4 = p.TryGetProperty("TailscaleIPs", out var pIps) && pIps.ValueKind == JsonValueKind.Array
                        ? FirstIpv4(pIps)
                        : null;

                    if (string.IsNullOrEmpty(ip4))
                    {
                        continue;
                    }

                    bool isIos = os.Contains("iOS", StringComparison.OrdinalIgnoreCase) ||
                                 host.Contains("iphone", StringComparison.OrdinalIgnoreCase) ||
                                 host.Contains("ipad", StringComparison.OrdinalIgnoreCase);

                    peers.Add(new TailscalePeerInfo(host, os, ip4, online, isIos));
                }
            }

            peers = peers
                .OrderByDescending(p => p.IsIos)
                .ThenByDescending(p => p.Online)
                .ThenBy(p => p.HostName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            bool loggedIn = string.Equals(state, "Running", StringComparison.OrdinalIgnoreCase);

            string summary = loggedIn
                ? $"Connected ({accountLabel ?? tailnet ?? "Signed in"}) • PC IP: {selfIpv4 ?? "none"}"
                : $"Not signed in ({state}). Click 'Login Account' to authenticate Tailscale.";

            return new TailscaleStatusSnapshot(
                IsInstalled: true,
                CliPath: cli,
                BackendState: state,
                IsLoggedIn: loggedIn,
                AccountLabel: accountLabel,
                TailnetName: tailnet,
                SelfIpv4: selfIpv4,
                Peers: peers,
                SummaryText: summary);
        }
        catch (Exception ex)
        {
            return new TailscaleStatusSnapshot(
                IsInstalled: true,
                CliPath: cli,
                BackendState: "ParseError",
                IsLoggedIn: false,
                AccountLabel: null,
                TailnetName: null,
                SelfIpv4: null,
                Peers: Array.Empty<TailscalePeerInfo>(),
                SummaryText: $"Failed to parse Tailscale status: {ex.Message}");
        }
    }

    /// <summary>
    /// Ensures Tailscale is installed on Windows (trying winget first, then official MSI download),
    /// waits for the background Tailscale service to become ready, and performs interactive login.
    /// </summary>
    public async Task<TailscaleStatusSnapshot> LoginAsync(
        bool forceReauth,
        Action<string>? onStatusLine = null,
        CancellationToken ct = default)
    {
        string cli = await EnsureInstalledAsync(onStatusLine, ct).ConfigureAwait(false);

        // If user just finished installing, don't forceReauth if it isn't signed in yet.
        var preStatus = await RefreshStatusAsync(ct).ConfigureAwait(false);
        bool shouldForceReauth = forceReauth && preStatus.IsLoggedIn;

        onStatusLine?.Invoke("Waiting for Tailscale browser authentication...");
        string args = shouldForceReauth
            ? "up --force-reauth --json --timeout 120s"
            : "up --json --timeout 120s";

        var psi = new ProcessStartInfo(cli, args)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start Tailscale CLI.");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(125));

        bool browserLaunched = false;
        var outTask = Task.Run(async () =>
        {
            while (!timeoutCts.IsCancellationRequested)
            {
                string? line = await proc.StandardOutput.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                string? authUrl = TryExtractAuthUrl(line);
                if (!string.IsNullOrEmpty(authUrl) && !browserLaunched)
                {
                    browserLaunched = true;
                    onStatusLine?.Invoke("Opening Tailscale login page in your browser...");
                    try
                    {
                        using var browserProc = Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true });
                    }
                    catch
                    {
                    }
                }
            }
        }, timeoutCts.Token);

        var errTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);

        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            await outTask.ConfigureAwait(false);
            _ = await errTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await KillAndDrainAsync(proc, outTask, errTask).ConfigureAwait(false);
            throw;
        }

        return await RefreshStatusAsync(ct).ConfigureAwait(false);
    }

    public async Task<TailscaleStatusSnapshot> LogoutAsync(CancellationToken ct = default)
    {
        string? cli = FindTailscaleCliPath();
        if (cli is not null)
        {
            await RunCliAsync(cli, "logout", TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        }
        return await RefreshStatusAsync(ct).ConfigureAwait(false);
    }

    public async Task<string> EnsureInstalledAsync(
        Action<string>? onStatusLine = null,
        CancellationToken ct = default)
    {
        if (FindTailscaleCliPath() is { } existingCli)
        {
            return existingCli;
        }

        // 1. Try built-in Windows Package Manager (winget) silently if available.
        if (FindExecutableOnPath("winget.exe") is { } wingetPath)
        {
            onStatusLine?.Invoke("Tailscale not found. Installing via Windows Package Manager (winget)...");
            var (exit, _, _) = await RunCliAsync(
                wingetPath,
                "install --id Tailscale.Tailscale --exact --accept-package-agreements --accept-source-agreements --silent",
                TimeSpan.FromMinutes(4),
                ct).ConfigureAwait(false);

            if (exit == 0 && await WaitForTailscaleReadyAsync(onStatusLine, ct).ConfigureAwait(false) is { } installedByWinget)
            {
                return installedByWinget;
            }
        }

        // 2. Fallback to downloading & running official Tailscale Windows x64 MSI installer.
        string msiPath = Path.Combine(AppData.SubDirectory("temp"), $"tailscale-setup-{Guid.NewGuid():N}.msi");
        try
        {
            onStatusLine?.Invoke("Downloading official Tailscale Windows installer...");
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) })
            await using (var src = await http.GetStreamAsync(LatestStableMsiUrl, ct).ConfigureAwait(false))
            await using (var dst = File.Create(msiPath))
            {
                await src.CopyToAsync(dst, ct).ConfigureAwait(false);
            }

            if (!VerifyInstallerSignature(msiPath))
            {
                throw new InvalidOperationException("Downloaded Tailscale installer failed Authenticode signature verification.");
            }

            onStatusLine?.Invoke("Running Tailscale installer (approve Windows UAC prompt if asked)...");
            var psi = new ProcessStartInfo("msiexec.exe", $"/i \"{msiPath}\" /passive /norestart")
            {
                UseShellExecute = true,
                Verb = "runas"
            };

            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to launch Windows MSI installer.");
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            if (proc.ExitCode != 0)
            {
                throw new InvalidOperationException($"Tailscale MSI installer exited with code {proc.ExitCode}.");
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelledWin32)
        {
            throw new OperationCanceledException("Tailscale installation UAC prompt was cancelled by user.", ex, ct);
        }
        finally
        {
            try { if (File.Exists(msiPath)) File.Delete(msiPath); } catch { }
        }

        return await WaitForTailscaleReadyAsync(onStatusLine, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Tailscale finished installing, but tailscale.exe or its service did not respond in time.");
    }

    private async Task<string?> WaitForTailscaleReadyAsync(Action<string>? onStatusLine, CancellationToken ct)
    {
        onStatusLine?.Invoke("Waiting for Tailscale background service to start...");
        for (int attempt = 0; attempt < 30; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            string? cli = FindTailscaleCliPath();
            if (cli is not null)
            {
                var (_, stdout, _) = await RunCliAsync(cli, "status --json", TimeSpan.FromSeconds(3), ct)
                    .ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(stdout) && stdout.TrimStart().StartsWith('{'))
                {
                    return cli;
                }
            }
            await Task.Delay(500, ct).ConfigureAwait(false);
        }
        return null;
    }

    /// <summary>
    /// Verifies that a downloaded installer carries a valid Authenticode signature
    /// and is signed by Tailscale before it is executed with elevation.
    /// </summary>
    internal static bool VerifyInstallerSignature(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return false;
        }

        try
        {
            using var cert = X509Certificate2.CreateFromSignedFile(filePath);
            string subject = cert.Subject ?? string.Empty;
            if (!subject.Contains("Tailscale", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        catch
        {
            return false;
        }

        return WinVerifyTrustFile(filePath);
    }

    private static bool WinVerifyTrustFile(string filePath)
    {
        Guid action = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
        var fileInfo = new WinTrustFileInfo(filePath);
        int fileInfoSize = Marshal.SizeOf<WinTrustFileInfo>();
        nint pFile = Marshal.AllocHGlobal(fileInfoSize);
        try
        {
            Marshal.StructureToPtr(fileInfo, pFile, false);
            var data = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                dwUIChoice = 2, // WTD_UI_NONE
                fdwRevocationChecks = 0, // WTD_REVOKE_NONE
                dwUnionChoice = 1, // WTD_CHOICE_FILE
                pFile = pFile,
                dwStateAction = 1, // WTD_STATEACTION_VERIFY
                dwProvFlags = 0x00001000, // WTD_CACHE_ONLY_URL_RETRIEVAL
                dwUIContext = 0
            };
            int hr = WinVerifyTrust(nint.Zero, ref action, ref data);
            data.dwStateAction = 2; // WTD_STATEACTION_CLOSE
            _ = WinVerifyTrust(nint.Zero, ref action, ref data);
            return hr == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            try { Marshal.DestroyStructure<WinTrustFileInfo>(pFile); } catch { }
            Marshal.FreeHGlobal(pFile);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        public string pcwszFilePath;
        public nint hFile;
        public nint pgKnownSubject;

        public WinTrustFileInfo(string path)
        {
            cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>();
            pcwszFilePath = path;
            hFile = nint.Zero;
            pgKnownSubject = nint.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint cbStruct;
        public nint pPolicyCallbackData;
        public nint pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public nint pFile;
        public uint dwStateAction;
        public nint hWVTStateData;
        public nint pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public nint pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int WinVerifyTrust(nint hwnd, ref Guid pgActionID, ref WinTrustData pWVTData);

    private static string? FindExecutableOnPath(string exeName)
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathEnv))
        {
            return null;
        }

        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string full = Path.Combine(dir.Trim(), exeName);
            if (File.Exists(full))
            {
                return full;
            }
        }
        return null;
    }

    private static string? TryExtractAuthUrl(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("AuthURL", out var urlEl))
            {
                string? url = urlEl.GetString();
                if (!string.IsNullOrWhiteSpace(url) &&
                    Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                    (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
                {
                    return url;
                }
            }
        }
        catch
        {
            int idx = line.IndexOf("https://login.tailscale.com/", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                string candidate = line[idx..].Split([' ', '\r', '\n', '"'], 2)[0];
                if (Uri.TryCreate(candidate, UriKind.Absolute, out _))
                {
                    return candidate;
                }
            }
        }
        return null;
    }

    private static string? FirstIpv4(JsonElement ipArray)
    {
        foreach (var el in ipArray.EnumerateArray())
        {
            string? s = el.GetString();
            if (IPAddress.TryParse(s, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
            {
                return s;
            }
        }
        return null;
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunCliAsync(
        string exe,
        string args,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var proc = Process.Start(psi);
        if (proc is null)
        {
            return (-1, string.Empty, "Process failed to start");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        Task<string> outTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        Task<string> errTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return (proc.ExitCode, await outTask.ConfigureAwait(false), await errTask.ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await KillAndDrainAsync(proc, outTask, errTask).ConfigureAwait(false);
            throw;
        }
        catch (OperationCanceledException)
        {
            await KillAndDrainAsync(proc, [outTask, errTask]).ConfigureAwait(false);
            return (-1, string.Empty, "Timed out");
        }
    }

    private static async Task KillAndDrainAsync(Process proc, params Task[] readers)
    {
        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        foreach (Task reader in readers)
        {
            try { await reader.ConfigureAwait(false); } catch { }
        }
    }
}

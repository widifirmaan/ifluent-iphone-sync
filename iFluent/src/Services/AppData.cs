using System;

namespace iFluent.Services;

// Single portable data root: <folder of iFluent.exe>\iFluentData.
// Every file the app writes (vault, settings, logs, clipboard inbox, icons, DDI cache, screenshots) lives here;
// nothing is written under %LOCALAPPDATA%, %APPDATA%, %TEMP% or Documents.
public static class AppData
{
    public const string FolderName = "iFluentData";

    public static string Root { get; } = ResolveRoot();

    private static string ResolveRoot()
    {
        string root = Path.Combine(AppContext.BaseDirectory, FolderName);
        try
        {
            Directory.CreateDirectory(root);
            LinkLegacyLocalAppData(root);
        }
        catch
        {
        }
        return root;
    }

    // Lib components (AppIconService, DdiManager) default to %LOCALAPPDATA%\IphoneFluent.
    // Create a directory junction there pointing into the portable iFluentData folder so no data
    // is stored under the user profile.
    private static void LinkLegacyLocalAppData(string portableRoot)
    {
        try
        {
            string legacy = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "IphoneFluent");
            if (Directory.Exists(legacy) || File.Exists(legacy))
            {
                return;
            }
            string? parent = Path.GetDirectoryName(legacy);
            if (parent is not null) Directory.CreateDirectory(parent);
            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{legacy}\" \"{portableRoot}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = System.Diagnostics.Process.Start(psi);
            proc?.WaitForExit(3000);
        }
        catch
        {
        }
    }

    public static string SubDirectory(string name)
    {
        string path = Path.Combine(Root, name);
        try
        {
            Directory.CreateDirectory(path);
        }
        catch
        {
        }
        return path;
    }

    public static string FilePath(string fileName) => Path.Combine(Root, fileName);
}

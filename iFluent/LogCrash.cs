using System.Runtime.InteropServices;
using System.Text;
using iFluent.Services;
using Microsoft.UI.Xaml;

namespace iFluent;


public partial class App
{
    private static void LogCrash(string kind, Exception ex)
    {
        try
        {
            string dir = AppController.LocalAppDataRoot;
            Directory.CreateDirectory(dir);
            string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {kind}: {ex}{Environment.NewLine}";
            File.AppendAllText(Path.Combine(dir, "crash.log"), line, Encoding.UTF8);
        }
        catch
        {
        }
    }
}

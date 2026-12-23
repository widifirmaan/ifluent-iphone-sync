using System.Runtime.InteropServices;
using System.Text;
using iFluent.Services;
using Microsoft.UI.Xaml;

namespace iFluent;


public partial class App
{
    private static void OnConsoleCancelKeyPress(object? sender, ConsoleCancelEventArgs e) =>
        ShutdownActiveControllerOnExit();
}

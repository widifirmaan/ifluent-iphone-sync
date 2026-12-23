using System.Runtime.InteropServices;
using System.Text;
using iFluent.Services;
using Microsoft.UI.Xaml;

namespace iFluent;


public partial class App
{
    private void OnProcessExit(object? sender, EventArgs e)
    {
        ShutdownActiveControllerOnExit();
        DisposeInstanceGuard();
    }
}

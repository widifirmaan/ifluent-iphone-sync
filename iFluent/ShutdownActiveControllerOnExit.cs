using System.Runtime.InteropServices;
using System.Text;
using iFluent.Services;
using Microsoft.UI.Xaml;

namespace iFluent;


public partial class App
{
    private static void ShutdownActiveControllerOnExit()
    {
        var controller = Volatile.Read(ref s_controller);
        controller?.ShutdownSynchronouslyOnExit(2200);
    }
}

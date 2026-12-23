using System.Runtime.InteropServices;
using System.Text;
using iFluent.Services;
using Microsoft.UI.Xaml;

namespace iFluent;


public partial class App
{
    private static bool OnConsoleCtrlEvent(uint ctrlType)
    {
        ShutdownActiveControllerOnExit();
        return false;
    }
}

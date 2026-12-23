using System.Runtime.InteropServices;
using System.Text;
using iFluent.Services;
using Microsoft.UI.Xaml;

namespace iFluent;


public partial class App
{
    private static void OnXamlUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        LogCrash("XAML UnhandledException", e.Exception ?? new Exception(e.Message));
        if (e.Exception is not null)
        {
            e.Handled = true;
            return;
        }
        ShutdownActiveControllerOnExit();
    }
}

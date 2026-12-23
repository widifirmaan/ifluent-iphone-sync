using System.Runtime.InteropServices;
using System.Text;
using iFluent.Services;
using Microsoft.UI.Xaml;

namespace iFluent;


public partial class App
{
    internal static void RegisterController(AppController controller) =>
        Volatile.Write(ref s_controller, controller);
}

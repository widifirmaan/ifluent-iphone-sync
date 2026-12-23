using System.Runtime.InteropServices;
using System.Text;
using iFluent.Services;
using Microsoft.UI.Xaml;

namespace iFluent;


public partial class App
{
    private void DisposeInstanceGuard()
    {
        try { _instanceGuard?.Dispose(); } catch { }
        _instanceGuard = null;
    }
}

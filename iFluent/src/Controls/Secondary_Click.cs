using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace iFluent.Controls;

/// <summary>
/// Single reusable centered modal card used by every in-window overlay
/// (connection status, clipboard transfer, alerts, locked privacy notice).
/// </summary>
public sealed partial class CenterModal
{
    private void Secondary_Click(object sender, RoutedEventArgs e) => SecondaryClicked?.Invoke(this, e);
}

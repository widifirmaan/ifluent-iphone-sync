using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace IphoneFluent.App.Controls;

/// <summary>
/// Single reusable centered modal card used by every in-window overlay
/// (connection status, clipboard transfer, alerts, locked privacy notice).
/// </summary>
public sealed partial class CenterModal : UserControl
{
    public event RoutedEventHandler? PrimaryClicked;
    public event RoutedEventHandler? SecondaryClicked;

    public CenterModal()
    {
        InitializeComponent();
    }

    public string Glyph
    {
        get => GlyphIcon.Glyph;
        set
        {
            GlyphIcon.Glyph = value;
            GlyphIcon.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    public Brush GlyphBrush
    {
        get => GlyphIcon.Foreground;
        set => GlyphIcon.Foreground = value;
    }

    public Brush ScrimBrush
    {
        get => Scrim.Background;
        set => Scrim.Background = value;
    }

    public string Title
    {
        get => TitleText.Text;
        set
        {
            TitleText.Text = value;
            TitleText.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    public string Message
    {
        get => MessageText.Text;
        set
        {
            MessageText.Text = value;
            MessageText.Visibility = string.IsNullOrWhiteSpace(value) ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    public bool ShowPercent
    {
        get => ProgressRow.Visibility == Visibility.Visible;
        set => ProgressRow.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public double ProgressValue
    {
        get => ProgressBar.Value;
        set
        {
            ProgressBar.Value = value;
            PercentText.Text = $"{value:F0}%";
        }
    }

    public bool ShowBusyBar
    {
        get => BusyBar.Visibility == Visibility.Visible;
        set => BusyBar.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public bool IsBusyIndeterminate
    {
        get => BusyBar.IsIndeterminate;
        set => BusyBar.IsIndeterminate = value;
    }

    public double BusyValue
    {
        get => BusyBar.Value;
        set => BusyBar.Value = value;
    }

    public bool ShowPrimary
    {
        get => PrimaryButton.Visibility == Visibility.Visible;
        set
        {
            PrimaryButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            UpdateButtonRow();
        }
    }

    public string PrimaryText
    {
        get => PrimaryButton.Content?.ToString() ?? string.Empty;
        set => PrimaryButton.Content = value;
    }

    public bool ShowSecondary
    {
        get => SecondaryButton.Visibility == Visibility.Visible;
        set
        {
            SecondaryButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            UpdateButtonRow();
        }
    }

    public string SecondaryText
    {
        get => SecondaryButton.Content?.ToString() ?? string.Empty;
        set => SecondaryButton.Content = value;
    }

    private void UpdateButtonRow() =>
        ButtonRow.Visibility = ShowPrimary || ShowSecondary ? Visibility.Visible : Visibility.Collapsed;

    private void Primary_Click(object sender, RoutedEventArgs e) => PrimaryClicked?.Invoke(this, e);

    private void Secondary_Click(object sender, RoutedEventArgs e) => SecondaryClicked?.Invoke(this, e);
}

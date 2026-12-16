using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace IphoneFluent.App.Dialogs;

public readonly record struct PinPromptResult(bool Saved, string? Pin, bool NoPin);

/// <summary>
/// Fluent ContentDialog prompting for the iPhone passcode right after USB pairing
/// (or when updating PIN settings), encrypted locally via Windows DPAPI.
/// </summary>
public static class PinPromptDialog
{
    public static async Task<PinPromptResult> ShowAsync(
        XamlRoot xamlRoot,
        string deviceName,
        string udid,
        string? existingPin = null,
        bool existingNoPin = false,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var intro = new TextBlock
        {
            Text = $"Enter the passcode for \"{deviceName}\" so iPhone Fluent can automatically wake and unlock it when reconnecting over Wi-Fi.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        };

        var pinBox = new PasswordBox
        {
            Header = "iPhone Passcode PIN",
            PlaceholderText = "4-digit, 6-digit, or custom passcode",
            Password = existingPin ?? string.Empty,
            MaxLength = 32,
            PasswordRevealMode = PasswordRevealMode.Peek,
            IsEnabled = !existingNoPin
        };

        var noPinCheck = new CheckBox
        {
            Content = "This iPhone has no passcode (disable Wi-Fi auto-unlock)",
            IsChecked = existingNoPin,
            Margin = new Thickness(0, 6, 0, 4)
        };

        var validationText = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.IndianRed),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0)
        };

        var securityNote = new TextBlock
        {
            Text = $"Stored encrypted per-device ({ShortUdid(udid)}) using Windows DPAPI (CurrentUser). Limited to 1 auto-unlock attempt per Wi-Fi session to prevent iOS lockouts.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.72,
            FontSize = 12,
            Margin = new Thickness(0, 6, 0, 0)
        };

        noPinCheck.Checked += (_, _) =>
        {
            pinBox.IsEnabled = false;
            validationText.Visibility = Visibility.Collapsed;
        };
        noPinCheck.Unchecked += (_, _) =>
        {
            pinBox.IsEnabled = true;
            pinBox.Focus(FocusState.Programmatic);
        };

        var panel = new StackPanel { Spacing = 6, Width = 380 };
        panel.Children.Add(intro);
        panel.Children.Add(pinBox);
        panel.Children.Add(noPinCheck);
        panel.Children.Add(validationText);
        panel.Children.Add(securityNote);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Configure Wi-Fi Auto-Unlock PIN",
            Content = panel,
            PrimaryButtonText = "Save PIN",
            SecondaryButtonText = "Skip for now",
            DefaultButton = ContentDialogButton.Primary
        };

        dialog.Closing += (_, args) =>
        {
            if (args.Result != ContentDialogResult.Primary)
            {
                return;
            }

            bool noPin = noPinCheck.IsChecked == true;
            if (!noPin && string.IsNullOrWhiteSpace(pinBox.Password))
            {
                validationText.Text = "Enter a passcode PIN, or check \"This iPhone has no passcode\".";
                validationText.Visibility = Visibility.Visible;
                args.Cancel = true;
            }
        };

        using var reg = ct.Register(() =>
        {
            dialog.DispatcherQueue?.TryEnqueue(() =>
            {
                try { dialog.Hide(); } catch { }
            });
        });

        ContentDialogResult res = await dialog.ShowAsync();
        ct.ThrowIfCancellationRequested();
        if (res == ContentDialogResult.Primary)
        {
            bool noPin = noPinCheck.IsChecked == true;
            string? pin = noPin ? null : pinBox.Password.Trim();
            return new PinPromptResult(true, pin, noPin);
        }

        return new PinPromptResult(false, existingPin, existingNoPin);
    }

    private static string ShortUdid(string udid) =>
        udid.Length <= 12 ? udid : $"{udid[..6]}...{udid[^4..]}";
}

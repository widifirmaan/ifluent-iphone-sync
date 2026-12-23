using iFluent.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace iFluent.Pages.Onboarding;

// Modal dialogs shown during USB onboarding: reset confirmation, passcode prompt, Tailscale setup and action/retry.
public static partial class OnboardingDialogs
{
    // Proses ini meminta passcode iPhone untuk auto-unlock Wi-Fi; PIN disimpan terenkripsi DPAPI oleh caller.
    // Jika user memilih Skip, state PIN lama dipertahankan (tidak dianggap NoPin).
    public static async Task<PinPromptResult> ShowPinPromptAsync(
        XamlRoot xamlRoot,
        string deviceName,
        string udid,
        string? existingPin = null,
        bool existingNoPin = false,
        CancellationToken ct = default)
    {
        Trace.Step("src/Pages/Onboarding/ShowPinPromptAsync.cs:19", "enter method");
        ct.ThrowIfCancellationRequested();
        var intro = new TextBlock
        {
            IsTextSelectionEnabled = true,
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
            IsTextSelectionEnabled = true,
            Visibility = Visibility.Collapsed,
            Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.IndianRed),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0)
        };

        var securityNote = new TextBlock
        {
            IsTextSelectionEnabled = true,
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
            Trace.Step("src/Pages/Onboarding/ShowPinPromptAsync.cs:92", "check if");
            if (args.Result != ContentDialogResult.Primary) return;
            bool noPin = noPinCheck.IsChecked == true;
            if (!noPin && string.IsNullOrWhiteSpace(pinBox.Password))
            {
                Trace.Step("src/Pages/Onboarding/ShowPinPromptAsync.cs:95", "enter if");
                validationText.Text = "Enter a passcode PIN, or check \"This iPhone has no passcode\".";
                validationText.Visibility = Visibility.Visible;
                args.Cancel = true;
            }
        };

        ContentDialogResult res = await ShowWithCancelAsync(dialog, ct);
        if (res == ContentDialogResult.Primary)
        {
            Trace.Step("src/Pages/Onboarding/ShowPinPromptAsync.cs:104", "enter if");
            bool noPin = noPinCheck.IsChecked == true;
            string? pin = noPin ? null : pinBox.Password.Trim();
            return new PinPromptResult(true, pin, noPin);
        }

        return new PinPromptResult(false, existingPin, existingNoPin);
    }
}

using iFluent.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace iFluent.Pages.Onboarding;

// Modal dialogs shown during USB onboarding: reset confirmation, passcode prompt, Tailscale setup and action/retry.
public static partial class OnboardingDialogs
{
    // Proses ini menampilkan instruksi aksi manual (Trust/Developer Mode/Bluetooth) dengan tombol Retry/Cancel.
    public static async Task<bool> ShowSetupActionRetryAsync(
        XamlRoot xamlRoot, string actionTitle, string instructions, CancellationToken ct = default)
    {
        Trace.Step("src/Pages/Onboarding/ShowSetupActionRetryAsync.cs:13", "enter method");
        ct.ThrowIfCancellationRequested();
        var body = new TextBlock
        {
            IsTextSelectionEnabled = true,
            Text = instructions,
            TextWrapping = TextWrapping.Wrap,
            Width = 390
        };

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = string.IsNullOrWhiteSpace(actionTitle) ? "Action Required for Setup" : actionTitle,
            Content = body,
            PrimaryButtonText = "Retry",
            SecondaryButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        return await ShowWithCancelAsync(dialog, ct) == ContentDialogResult.Primary;
    }
}

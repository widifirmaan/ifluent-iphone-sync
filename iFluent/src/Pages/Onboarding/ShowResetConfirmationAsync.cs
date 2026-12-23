using iFluent.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace iFluent.Pages.Onboarding;

// Modal dialogs shown during USB onboarding: reset confirmation, passcode prompt, Tailscale setup and action/retry.
public static partial class OnboardingDialogs
{
    // Proses ini menampilkan modal "iPhone terdeteksi via USB" saat kabel dicolok.
    // Tombol Yes baru aktif setelah iPhone menekan Trust (trustTask selesai true);
    // jika user menekan No, alur setup dibatalkan.
    public static async Task<bool> ShowResetConfirmationAsync(
        XamlRoot xamlRoot, string udid, Task<bool> trustTask, CancellationToken ct = default)
    {
        Trace.Step("src/Pages/Onboarding/ShowResetConfirmationAsync.cs:12", "enter method");
        ct.ThrowIfCancellationRequested();
        var text = new TextBlock
        {
            IsTextSelectionEnabled = true,
            Text = $"iOS detected ({ShortUdid(udid)}). Please click 'Trust' on your device.\n\n" +
                   "Do you want to reset and set up this iPhone now?",
            TextWrapping = TextWrapping.Wrap,
            Width = 390
        };

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "iPhone Detected via USB",
            Content = text,
            PrimaryButtonText = "Yes, Reset & Setup",
            SecondaryButtonText = "No",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false
        };

        // Enable "Yes" only after the user taps Trust on the iPhone.
        _ = trustTask.ContinueWith(t =>
        {
            bool trusted = t.Status == TaskStatus.RanToCompletion && t.Result;
            if (!trusted) return;
            dialog.DispatcherQueue?.TryEnqueue(() =>
            {
                try { dialog.IsPrimaryButtonEnabled = true; } catch { }
            });
        }, TaskScheduler.Default);

        return await ShowWithCancelAsync(dialog, ct) == ContentDialogResult.Primary;
    }
}

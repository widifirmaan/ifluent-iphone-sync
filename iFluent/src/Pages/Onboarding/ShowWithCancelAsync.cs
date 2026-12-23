using Microsoft.UI.Xaml.Controls;

namespace iFluent.Pages.Onboarding;

public static partial class OnboardingDialogs
{
    // Proses ini menampilkan ContentDialog dan menutupnya otomatis bila CancellationToken dibatalkan.
    private static async Task<ContentDialogResult> ShowWithCancelAsync(ContentDialog dialog, CancellationToken ct)
    {
        Trace.Step("src/Pages/Onboarding/ShowWithCancelAsync.cs:9", "enter method");
        using var reg = ct.Register(() =>
        {
            dialog.DispatcherQueue?.TryEnqueue(() =>
            {
                try { dialog.Hide(); } catch { }
            });
        });

        ContentDialogResult res = await dialog.ShowAsync();
        ct.ThrowIfCancellationRequested();
        return res;
    }
}

using IphoneFluent.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace IphoneFluent.App.Dialogs;

public readonly record struct TailscaleSetupResult(
    bool Saved,
    bool Enabled,
    bool PreferOverLan,
    string? SelectedIp);

/// <summary>
/// Fluent ContentDialogs used during the USB plug-in reset, onboarding,
/// Tailscale toggle, and failure-action/retry flow.
/// </summary>
public static class UsbOnboardingDialogs
{
    public static async Task<bool> ShowResetConfirmationAsync(
        XamlRoot xamlRoot,
        string udid,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var text = new TextBlock
        {
            Text = $"A USB iPhone ({ShortUdid(udid)}) was detected.\n\n" +
                   "This app will reset all saved device data, notification history, Bluetooth pairing, " +
                   "clipboard preview/inbox, auto-unlock PIN, and app preferences to defaults before setting up this iPhone cleanly.\n\n" +
                   "Do you want to reset and set up this iPhone now?",
            TextWrapping = TextWrapping.Wrap,
            Width = 390
        };

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Reset & Setup iPhone via USB?",
            Content = text,
            PrimaryButtonText = "Yes, Reset & Setup",
            SecondaryButtonText = "No",
            DefaultButton = ContentDialogButton.Primary
        };

        return await ShowDialogWithCancelAsync(dialog, ct) == ContentDialogResult.Primary;
    }

    public static async Task<TailscaleSetupResult> ShowTailscaleSetupAsync(
        XamlRoot xamlRoot,
        TailscaleStatusSnapshot snap,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var accountNote = new TextBlock
        {
            Text = $"Windows is signed in to Tailscale ({snap.AccountLabel ?? snap.SelfIpv4 ?? "Connected"}).",
            TextWrapping = TextWrapping.Wrap
        };

        var enableToggle = new ToggleSwitch
        {
            Header = "Tailscale Remote Connection",
            OnContent = "Enabled (fallback when outside local Wi-Fi)",
            OffContent = "Disabled (local Wi-Fi only)",
            IsOn = false
        };

        var preferToggle = new ToggleSwitch
        {
            Header = "Prefer Tailscale over Wi-Fi Lokal",
            OnContent = "Try Tailscale first",
            OffContent = "Try local Wi-Fi first",
            IsOn = false,
            IsEnabled = false
        };

        ComboBox? peerCombo = null;
        TextBox? ipBox = null;

        if (snap.Peers.Count > 0)
        {
            peerCombo = new ComboBox
            {
                Header = "iPhone Tailscale Peer (optional)",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ItemsSource = snap.Peers,
                DisplayMemberPath = nameof(TailscalePeerInfo.DisplayLabel),
                IsEnabled = false
            };
            TailscalePeerInfo? defaultPeer =
                snap.Peers.FirstOrDefault(p => p.IsIos && p.Online) ??
                snap.Peers.FirstOrDefault(p => p.IsIos);
            if (defaultPeer is not null)
            {
                peerCombo.SelectedItem = defaultPeer;
            }
        }
        else
        {
            ipBox = new TextBox
            {
                Header = "iPhone Tailscale IP (optional)",
                PlaceholderText = "100.x.y.z (auto-detected if online on Tailnet)",
                IsEnabled = false
            };
        }

        enableToggle.Toggled += (_, _) =>
        {
            bool on = enableToggle.IsOn;
            preferToggle.IsEnabled = on;
            if (!on) preferToggle.IsOn = false;
            if (peerCombo is not null) peerCombo.IsEnabled = on;
            if (ipBox is not null) ipBox.IsEnabled = on;
        };

        var panel = new StackPanel { Spacing = 10, Width = 390 };
        panel.Children.Add(accountNote);
        panel.Children.Add(enableToggle);
        panel.Children.Add(preferToggle);
        if (peerCombo is not null) panel.Children.Add(peerCombo);
        if (ipBox is not null) panel.Children.Add(ipBox);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Configure Tailscale Remote Access",
            Content = panel,
            PrimaryButtonText = "Continue",
            DefaultButton = ContentDialogButton.Primary
        };

        ContentDialogResult result = await ShowDialogWithCancelAsync(dialog, ct);
        string? selectedIp = peerCombo?.SelectedItem is TailscalePeerInfo selectedPeer
            ? selectedPeer.Ipv4
            : ipBox?.Text?.Trim();

        return new TailscaleSetupResult(
            // Closing the dialog without pressing Continue must not report the settings as saved,
            // otherwise the caller persists Tailscale config the user never confirmed.
            Saved: result == ContentDialogResult.Primary,
            Enabled: enableToggle.IsOn,
            PreferOverLan: enableToggle.IsOn && preferToggle.IsOn,
            SelectedIp: string.IsNullOrWhiteSpace(selectedIp) ? null : selectedIp);
    }

    public static async Task<bool> ShowSetupActionRetryAsync(
        XamlRoot xamlRoot,
        string actionTitle,
        string instructions,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var body = new TextBlock
        {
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

        return await ShowDialogWithCancelAsync(dialog, ct) == ContentDialogResult.Primary;
    }

    private static async Task<ContentDialogResult> ShowDialogWithCancelAsync(ContentDialog dialog, CancellationToken ct)
    {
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

    private static string ShortUdid(string udid) =>
        udid.Length <= 12 ? udid : $"{udid[..6]}...{udid[^4..]}";
}

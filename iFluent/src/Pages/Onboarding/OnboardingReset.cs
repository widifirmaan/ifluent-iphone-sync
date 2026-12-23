using iFluent.Services;
using IphoneFluent.Clipboard;

namespace iFluent.Pages.Onboarding;

// Resets every piece of per-install state before a fresh USB setup: vault, notifications, preferences, clipboard cache, logs.
public static class OnboardingReset
{
    // Proses ini mereset seluruh state aplikasi sebelum setup baru.
    // Vault device dihapus, notifikasi Windows dibersihkan, preferensi kembali default, riwayat notifikasi + pairing Bluetooth lama dilepas,
    // inbox clipboard dikosongkan, dan log dibersihkan.
    public static async Task ResetAllAsync(AppController app, CancellationToken ct)
    {
        Trace.Step("src/Pages/Onboarding/OnboardingReset.cs:13", "enter method");
        var priorTargets = app.Vault.ListDevices()
            .Select(r => (r.BluetoothMac, r.DeviceName))
            .ToList();

        app.Vault.ClearAllDevices();
        app.ClearDeliveredWindowsNotifications();
        app.ResetPreferencesToDefaults();

        var inbox = new ClipboardInboxWriter(AppData.Root);
        inbox.ClearInbox();

        Trace.Step("src/Pages/Onboarding/OnboardingReset.cs:25", "before await");
        await app.Notifications.ResetAndUnpairTargetsAsync(
            priorTargets,
            clearHistory: true,
            statusMessage: "App data reset. Preparing iPhone USB setup...",
            ct: ct).ConfigureAwait(false);

        app.Logs.Clear();
        app.RefreshSavedDevices();
        app.Log("[Setup] Reset saved devices, PINs, notifications, Bluetooth, clipboard cache, and preferences to defaults.");
        app.RaiseStateChanged();
    }
}

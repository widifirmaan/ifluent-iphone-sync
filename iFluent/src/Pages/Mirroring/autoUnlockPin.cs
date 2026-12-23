using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// HID auto-unlock: wakes the iPhone and types the saved passcode once per Wi-Fi session.
// The PIN is read from the DPAPI vault and never leaves this process in plaintext.
public sealed class AutoUnlockPin
{
    private readonly Action<string> _log;

    public AutoUnlockPin(Action<string> log)
    {
        Trace.Step("src/Pages/Mirroring/autoUnlockPin.cs:13", "enter method");
        _log = log;
    }

    // Proses ini menjalankan auto-unlock dengan PIN tersimpan setelah sesi Wi-Fi tersambung.
    // Jika device punya PIN (bukan NoPin), HID mencoba wake + swipe + ketik PIN satu kali;
    // jika gagal, error dicatat dan sesi tetap jalan (user bisa unlock manual dari tombol Lock).
    public async Task<bool> TryRunAsync(
        HidController hid,
        StoredDevicePin pin,
        CancellationToken ct)
    {
        Trace.Step("src/Pages/Mirroring/autoUnlockPin.cs:24", "enter method");
        if (pin.NoPin || string.IsNullOrWhiteSpace(pin.Pin))
        {
            Trace.Step("src/Pages/Mirroring/autoUnlockPin.cs:26", "enter if");
            return false;
        }

        try
        {
            Trace.Step("src/Pages/Mirroring/autoUnlockPin.cs:31", "enter try");
            bool ok = await hid.TryAutoUnlockWithPinAsync(pin.Pin, pin.NoPin, ct, _log).ConfigureAwait(false);
            _log(ok ? "[AutoUnlock] Executed 1-shot PIN unlock sequence." : "[AutoUnlock] PIN unlock did not complete.");
            return ok;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Trace.Step("src/Pages/Mirroring/autoUnlockPin.cs:37", "enter catch");
            throw;
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Mirroring/autoUnlockPin.cs:41", "enter catch");
            _log($"[AutoUnlock] Failed: {ex.Message}");
            return false;
        }
    }

    public readonly record struct StoredDevicePin(string? Pin, bool NoPin);
}

namespace iFluent.Pages.Mirroring;

// Locks the iPhone screen before the app exits from the tray.
public sealed partial class MirroringController
{
    // Proses ini mengunci layar iPhone lewat HID sebelum aplikasi ditutup dari tray.
    // Jika HID tidak tersedia atau iPhone sudah terkunci, tidak ada yang dilakukan.
    public async Task LockBeforeExitAsync()
    {
        Trace.Step("src/Pages/Mirroring/LockBeforeExitAsync.cs:10", "enter method");
        if (Volatile.Read(ref _hid) is not { } hid)
        {
            return;
        }
        try
        {
            using var lockCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1800));
            if (await hid.LockScreenAsync(respectDebounce: false, force: true, postLockSettleMs: 140, ct: lockCts.Token).ConfigureAwait(false))
            {
                _app.Log("[HID] Locked iPhone screen before exit.");
            }
        }
        catch (Exception ex)
        {
            _app.Log($"[HID] Lock before exit failed: {ex.Message}");
        }
    }
}

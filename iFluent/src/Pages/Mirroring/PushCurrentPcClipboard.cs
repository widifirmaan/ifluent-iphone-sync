namespace iFluent.Pages.Mirroring;

// Manually pushes whatever is on the PC clipboard to the iPhone pasteboard.
public sealed partial class MirroringController
{
    // Proses ini membaca clipboard PC saat ini lalu mengirimnya ke pasteboard iPhone.
    // Jika clipboard server belum aktif (belum tersambung), tidak ada yang dilakukan.
    public Task PushCurrentPcClipboardAsync(CancellationToken ct = default) =>
        Volatile.Read(ref _clipboard) is { } clipboard
            ? clipboard.PushCurrentPcClipboardAsync(ct)
            : Task.CompletedTask;
}

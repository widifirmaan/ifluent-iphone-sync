namespace iFluent.Pages.Mirroring;

// Re-copies one history entry to both the PC clipboard and the iPhone pasteboard.
public sealed partial class MirroringController
{
    public Task ReCopyClipboardEntryAsync(ClipboardHistoryEntry entry, CancellationToken ct = default) =>
        Volatile.Read(ref _clipboard) is { } clipboard
            ? clipboard.ReCopyEntryToBothAsync(entry, ct)
            : Task.CompletedTask;

    public Task ResetClipboardStateAsync() =>
        Volatile.Read(ref _clipboard) is { } clipboard
            ? clipboard.ResetStateAsync()
            : Task.CompletedTask;
}

using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;

// Reset of clipboard sync state used by USB onboarding: clears echo guard, own-change tracking,
// history and the inbox folder without stopping the server object permanently.
public sealed partial class ClipboardServer
{
    // Proses ini membersihkan seluruh state sinkronisasi clipboard: guard echo, daftar perubahan milik sendiri,
    // fingerprint konten PC terbaru, riwayat, dan folder inbox.
    // Jika server sedang berjalan, listener iPhone tetap hidup; state awal di-reset sehingga snapshot berikutnya dianggap baru.
    public Task ResetStateAsync()
    {
        Trace.Step("src/ClipboardServerResetState.cs:14", "enter method");
        lock (_stateLock)
        {
            Trace.Step("src/ClipboardServerResetState.cs:16", "enter lock");
            _lastChange = null;
            _ownChanges.Clear();
            _recentHostContent.Clear();
        }
        _loopGuard.Reset();
        _inbox.ClearInbox();
        lock (History)
        {
            Trace.Step("src/ClipboardServerResetState.cs:24", "enter lock");
            History.Clear();
        }
        return Task.CompletedTask;
    }
}

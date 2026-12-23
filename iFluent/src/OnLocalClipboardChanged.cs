using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    private void OnLocalClipboardChanged()
    {
        Trace.Step("src/OnLocalClipboardChanged.cs:12", "enter method");
        Trace.Step("src/OnLocalClipboardChanged.cs:13", "check if");
        if (!_started || _disposed) return;
        long gen = Interlocked.Increment(ref _localChangeGeneration);
        _ = Task.Run(async () =>
        {
            try
            {
                Trace.Step("src/OnLocalClipboardChanged.cs:18", "enter try");
                Trace.Step("src/OnLocalClipboardChanged.cs:19", "before await");
                await Task.Delay(55, _cts.Token).ConfigureAwait(false);
                Trace.Step("src/OnLocalClipboardChanged.cs:20", "check if");
                if (gen != Volatile.Read(ref _localChangeGeneration)) return;
                var captured = await _pcBridge.CaptureCurrentAsync().ConfigureAwait(false);
                Trace.Step("src/OnLocalClipboardChanged.cs:22", "check if");
                if (captured is null || gen != Volatile.Read(ref _localChangeGeneration)) return;
                Trace.Step("src/OnLocalClipboardChanged.cs:23", "before await");
                await PushPcPayloadAsync(captured, _cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Trace.Step("src/OnLocalClipboardChanged.cs:27", "enter catch");
                SyncWarning?.Invoke($"PC->iPhone clipboard sync skipped: {ex.Message}");
            }
        });
    }
}

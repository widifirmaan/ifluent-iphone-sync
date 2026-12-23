using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    private Action<long, long>? CreateThrottledProgressReporter(ClipboardTransferDirection direction, string fileName, long totalBytes)
    {
        Trace.Step("src/CreateThrottledProgressReporter.cs:12", "enter method");
        Trace.Step("src/CreateThrottledProgressReporter.cs:13", "check if");
        if (totalBytes < ProgressOverlayThresholdBytes) return null;
        long lastEmitTick = 0;
        long lastBytes = -1;
        string cleanName = string.IsNullOrWhiteSpace(fileName) ? "clipboard-item" : Path.GetFileName(fileName);
        return (done, total) =>
        {
            long safeTotal = total > 0 ? total : totalBytes;
            long clampedDone = Math.Clamp(done, 0, safeTotal);
            long nowTick = Environment.TickCount64;
            bool isEdge = clampedDone == 0 || clampedDone >= safeTotal;
            Trace.Step("src/CreateThrottledProgressReporter.cs:23", "check if");
            if (!isEdge && (nowTick - Interlocked.Read(ref lastEmitTick)) < 50 && (clampedDone - Interlocked.Read(ref lastBytes)) < 128 * 1024) return;
            Interlocked.Exchange(ref lastEmitTick, nowTick);
            Interlocked.Exchange(ref lastBytes, clampedDone);
            TransferProgressChanged?.Invoke(new ClipboardTransferProgress(true, direction, cleanName, clampedDone, safeTotal));
        };
    }
}

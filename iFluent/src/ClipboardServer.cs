using System.Collections.ObjectModel;
using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public sealed partial class ClipboardServer : IAsyncDisposable
{
    public const long ProgressOverlayThresholdBytes = 1024 * 1024;
    private const long InlineThresholdBytes = 256 * 1024;
    private const int MaxHistoryItems = 50;
    private const int MaxHistoryPayloadBytesPerItem = 256 * 1024;
    private const long MaxHistoryTotalPayloadBytes = 4L * 1024 * 1024;
    private const int OwnChangesKept = 16;
    private static readonly TimeSpan EchoWindow = TimeSpan.FromSeconds(3);
    private const string PasteboardChangedNotification = "com.apple.pasteboard.notify.changed";

    private readonly IphoneSession _session;
    private readonly WindowsClipboardBridge _pcBridge;
    private readonly ClipboardInboxWriter _inbox;
    private readonly LoopGuard _loopGuard = new(TimeSpan.FromSeconds(5));
    private readonly SemaphoreSlim _setLock = new(1, 1);
    private readonly SemaphoreSlim _checkLock = new(1, 1);
    private readonly object _stateLock = new();
    private readonly CancellationTokenSource _cts;

    // Upstream pasteboard_service._change_id: (nonce, changeCount) identifies one pasteboard state.
    private PasteboardChangeId? _lastChange;
    private readonly List<PasteboardChangeId> _ownChanges = new();
    private readonly Dictionary<string, DateTimeOffset> _recentHostContent = new(StringComparer.Ordinal);
    private long _localChangeGeneration;
    private bool _started;
    private bool _disposed;

    public ClipboardServer(IphoneSession session, WindowsClipboardBridge pcBridge, ClipboardInboxWriter? inbox = null)
    {
        Trace.Step("src/ClipboardServer.cs:39", "enter method");
        _session = session;
        _pcBridge = pcBridge;
        _inbox = inbox ?? new ClipboardInboxWriter(AppData.Root);
        _cts = new CancellationTokenSource();
        _pcBridge.LocalClipboardChanged += OnLocalClipboardChanged;
    }

    public ObservableCollection<ClipboardHistoryEntry> History { get; } = new();
    public event Action<ClipboardHistoryEntry>? ItemSynced;
    public event Action<string>? SyncWarning;
    public event Action<ClipboardTransferProgress>? TransferProgressChanged;

    public bool IsRunning => _started && !_disposed;

    // ------------------------------------------------------------------
    // iPhone -> PC: notification proxy + promiseSecondary PULL
    // ------------------------------------------------------------------

    private readonly record struct IphoneContent(ClipboardContentKind Kind, byte[] Bytes, string Uti, string? FileName);

    // ------------------------------------------------------------------
    // PC -> iPhone
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // Helpers shared with the old engine
    // ------------------------------------------------------------------

    private static string FormatSize(int bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        _ => $"{bytes / (1024.0 * 1024.0):F2} MB"
    };
}

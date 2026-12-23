using System.Collections.ObjectModel;
using Microsoft.UI.Dispatching;

namespace iFluent.Services;

// Shared diagnostic log: writes every line to the rotating session log file and keeps the newest 80 lines for the Settings page.
public sealed class AppLog : IAsyncDisposable
{
    private const int MaxLines = 80;

    private readonly DispatcherQueue _ui;
    private readonly SessionLogWriter _writer;

    public AppLog(DispatcherQueue ui, string path)
    {
        _ui = ui;
        _writer = new SessionLogWriter(path);
    }

    public ObservableCollection<string> Lines { get; } = new();

    public void StartSession() =>
        _writer.StartSession($"--- Session started {DateTime.Now:yyyy-MM-dd HH:mm:ss} ---");

    public void Write(string line)
    {
        string formatted = $"{DateTime.Now:HH:mm:ss} {line}";
        _writer.Enqueue(formatted);
        UiThread.Post(_ui, () =>
        {
            Lines.Insert(0, formatted);
            while (Lines.Count > MaxLines)
            {
                Lines.RemoveAt(Lines.Count - 1);
            }
        });
    }

    public void Clear() => UiThread.Post(_ui, () => Lines.Clear());

    public void Flush() => _writer.Flush();

    public async ValueTask DisposeAsync()
    {
        try { await _writer.DisposeAsync().ConfigureAwait(false); } catch { }
    }
}

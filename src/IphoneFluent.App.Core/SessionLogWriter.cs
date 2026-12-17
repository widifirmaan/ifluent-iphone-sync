using System.Text;
using System.Threading.Channels;

namespace IphoneFluent.App.Services;

/// <summary>
/// Asynchronous, bounded session log writer with size-based rotation.
/// Log calls never touch the disk on the caller thread.
/// </summary>
public sealed class SessionLogWriter : IAsyncDisposable
{
    public const long DefaultMaxBytes = 2L * 1024 * 1024;
    public const int DefaultMaxBackups = 2;
    private const int QueueCapacity = 4096;

    private readonly string _path;
    private readonly long _maxBytes;
    private readonly int _maxBackups;
    private readonly object _sync = new();
    private readonly Channel<string> _channel;
    private readonly Task _worker;
    private int _pendingCount;

    public SessionLogWriter(string path, long maxBytes = DefaultMaxBytes, int maxBackups = DefaultMaxBackups)
    {
        _path = path;
        _maxBytes = Math.Max(4096, maxBytes);
        _maxBackups = Math.Max(0, maxBackups);
        _channel = Channel.CreateBounded<string>(new BoundedChannelOptions(QueueCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });
        _worker = Task.Run(RunAsync);
    }

    public string FilePath => _path;

    /// <summary>Starts a new session file. Safe to call before the first log line.</summary>
    public void StartSession(string headerLine)
    {
        lock (_sync)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.WriteAllText(_path, headerLine + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
            }
        }
    }

    public void Enqueue(string line)
    {
        Interlocked.Increment(ref _pendingCount);
        if (!_channel.Writer.TryWrite(line))
        {
            Interlocked.Decrement(ref _pendingCount);
        }
    }

    /// <summary>Waits until all queued lines have been written, or the timeout expires.</summary>
    public void Flush(int timeoutMs = 500)
    {
        long deadline = Environment.TickCount64 + Math.Max(0, timeoutMs);
        while (Volatile.Read(ref _pendingCount) > 0 && Environment.TickCount64 < deadline)
        {
            Thread.Sleep(10);
        }
    }

    private async Task RunAsync()
    {
        try
        {
            while (await _channel.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (_channel.Reader.TryRead(out string? line))
                {
                    AppendLine(line);
                    Interlocked.Decrement(ref _pendingCount);
                }
            }
        }
        catch
        {
        }
    }

    private void AppendLine(string line)
    {
        lock (_sync)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var info = new FileInfo(_path);
                if (info.Exists && info.Length > _maxBytes)
                {
                    Rotate();
                }
                File.AppendAllText(_path, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
            }
        }
    }

    private void Rotate()
    {
        try
        {
            if (_maxBackups > 0)
            {
                string oldest = $"{_path}.{_maxBackups}";
                if (File.Exists(oldest))
                {
                    File.Delete(oldest);
                }
                for (int i = _maxBackups - 1; i >= 1; i--)
                {
                    string from = $"{_path}.{i}";
                    if (File.Exists(from))
                    {
                        File.Move(from, $"{_path}.{i + 1}", overwrite: true);
                    }
                }
                if (File.Exists(_path))
                {
                    File.Move(_path, $"{_path}.1", overwrite: true);
                }
            }
            else if (File.Exists(_path))
            {
                File.Delete(_path);
            }
        }
        catch
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        _channel.Writer.TryComplete();
        try
        {
            await _worker.WaitAsync(TimeSpan.FromMilliseconds(600)).ConfigureAwait(false);
        }
        catch
        {
        }
    }
}

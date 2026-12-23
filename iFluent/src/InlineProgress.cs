namespace iFluent;

// Synchronous IProgress<T>: the callback runs immediately on the reporting thread (no captured
// SynchronizationContext), so status text always updates even when the flow runs on a thread-pool task.
public sealed class InlineProgress<T> : IProgress<T>
{
    private readonly Action<T> _handler;

    public InlineProgress(Action<T> handler) => _handler = handler;

    public void Report(T value) => _handler(value);
}

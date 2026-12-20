namespace IphoneFluent.App.Services;

/// <summary>
/// Named mutex + activation event so only one app instance owns shared files
/// (vault, preferences, session log, clipboard inbox). A second instance signals
/// the first instance to come to the foreground and exits.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private readonly Mutex _mutex;
    private EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _registration;
    private bool _disposed;

    public bool IsPrimary { get; }

    public SingleInstanceGuard(string name = @"Local\IphoneFluent.Controller.SingleInstance")
    {
        // Create the activation event before the mutex: a secondary instance can only discover
        // it lost the race by opening the mutex, so the event must already exist by then.
        try
        {
            _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Activate");
        }
        catch
        {
        }
        _mutex = new Mutex(initiallyOwned: true, name, out bool createdNew);
        IsPrimary = createdNew;
    }

    /// <summary>Called by a secondary instance to ask the primary instance to activate.</summary>
    public static void SignalPrimary(string name = @"Local\IphoneFluent.Controller.SingleInstance")
    {
        try
        {
            using var ev = EventWaitHandle.OpenExisting(name + ".Activate");
            ev.Set();
        }
        catch
        {
        }
    }

    /// <summary>Starts listening for activation signals from secondary instances.</summary>
    public void ListenForActivation(Action onActivate, string name = @"Local\IphoneFluent.Controller.SingleInstance")
    {
        if (!IsPrimary || _disposed || _activateEvent is null)
        {
            return;
        }
        _registration = ThreadPool.RegisterWaitForSingleObject(
            _activateEvent,
            (_, _) =>
            {
                try { onActivate(); } catch { }
            },
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        try { _registration?.Unregister(null); } catch { }
        try { _activateEvent?.Dispose(); } catch { }
        // The mutex is abandoned when the process exits, which releases it just as reliably as
        // ReleaseMutex; calling that here throws because Dispose usually runs on a non-owner thread.
        try { _mutex.Dispose(); } catch { }
    }
}

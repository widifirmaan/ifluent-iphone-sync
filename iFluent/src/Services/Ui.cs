using Microsoft.UI.Dispatching;

namespace iFluent.Services;

// Small helpers to marshal work onto the WinUI UI thread.
public static class UiThread
{
    public static void Post(DispatcherQueue queue, Action action)
    {
        if (queue.HasThreadAccess)
        {
            action();
            return;
        }
        queue.TryEnqueue(() => action());
    }

    public static Task PostAsync(DispatcherQueue queue, Func<Task> action)
    {
        if (queue.HasThreadAccess)
        {
            return action();
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!queue.TryEnqueue(async () =>
        {
            try
            {
                await action().ConfigureAwait(false);
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }))
        {
            tcs.TrySetCanceled();
        }
        return tcs.Task;
    }
}

// Severity used by the shell InfoBar / modal alert.
public enum BannerKind
{
    Info,
    Success,
    Warning,
    Error
}

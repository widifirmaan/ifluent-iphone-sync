using System.Diagnostics;

namespace iFluent;

// Central trace sink for the instrumented non-lib code. Every Step call is forwarded to the
// active AppLog (session.log + Settings -> Session Log) together with the thread id.
public static class Trace
{
    private static Action<string>? s_sink;

    public static void SetSink(Action<string>? sink) => Volatile.Write(ref s_sink, sink);

    public static void Step(string location, string message)
    {
        var sink = Volatile.Read(ref s_sink);
        if (sink is null)
        {
            Debug.WriteLine($"[TRACE] {location}: {message}");
            return;
        }
        try
        {
            sink($"[TRACE] {location}: {message} (t{Environment.CurrentManagedThreadId})");
        }
        catch
        {
        }
    }
}

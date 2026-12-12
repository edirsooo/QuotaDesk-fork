using AIUsageMonitor;
using Avalonia.Threading;

namespace QuotaDesk.Desktop;

/// <summary>
/// Reading and writing that the screen must not wait for (a home folder on a network volume can take seconds). One
/// thing at a time, in the order asked, on a thread of the pool; the answer comes back on the screen's thread. The app
/// waits a little for what is still on its way when it leaves, so the last change made is not lost.
/// </summary>
internal sealed class SlowWork
{
    /// <summary>The app's own line: settings.json and the start with the system, as changed by the user's clicks.</summary>
    public static SlowWork Shared { get; } = new();

    private readonly object _gate = new();
    private Task _last = Task.CompletedTask;

    /// <param name="failed">The answer when <paramref name="work"/> throws (the exception goes to error.log).</param>
    public void Run<T>(string where, Func<T> work, T failed, Action<T> done)
    {
        lock (_gate)
            _last = _last.ContinueWith(_ =>
            {
                T answer;
                try { answer = work(); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write(where, ex); answer = failed; }
                Dispatcher.UIThread.Post(() => Modules.RunGuarded(where, () => done(answer)));
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Waits for what was asked up to now; false when it did not end in time.</summary>
    public bool Finish(TimeSpan limit)
    {
        Task last;
        lock (_gate) last = _last;
        return last.Wait(limit);
    }
}

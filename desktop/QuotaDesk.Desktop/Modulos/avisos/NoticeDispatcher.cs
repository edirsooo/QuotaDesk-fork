using AIUsageMonitor;

namespace QuotaDesk.Desktop.Modulos.Avisos;

/// <summary>
/// Dispatches notifications off the UI thread, one at a time, with a bounded queue and duplicate coalescing so child
/// processes never pile up. When native delivery returns false, triggers the fallback callback.
/// </summary>
internal sealed class NoticeDispatcher : IDisposable
{
    private readonly object _gate = new();
    private readonly Queue<NoticeMessage> _queue = new();
    private readonly Dictionary<(string Title, string Text), long> _recent = new();
    private readonly Func<NoticeMessage, CancellationToken, Task<bool>> _nativeSend;
    private readonly Action<NoticeMessage>? _fallback;
    private readonly CancellationTokenSource _stop = new();
    private readonly int _maxPending;
    private readonly long _duplicateWindowMs;

    private bool _running;
    private bool _disposed;
    private int _inFlight;
    private int _peakInFlight;
    private int _dropped;
    private Task _worker = Task.CompletedTask;

    public NoticeDispatcher(
        Func<NoticeMessage, CancellationToken, Task<bool>> nativeSend,
        Action<NoticeMessage>? fallback,
        int maxPending = 6,
        TimeSpan? duplicateWindow = null)
    {
        _nativeSend = nativeSend;
        _fallback = fallback;
        _maxPending = Math.Max(1, maxPending);
        _duplicateWindowMs = (long)Math.Max(0, (duplicateWindow ?? TimeSpan.FromSeconds(5)).TotalMilliseconds);
    }

    internal int PeakInFlight => Volatile.Read(ref _peakInFlight);
    internal int DroppedCount => Volatile.Read(ref _dropped);

    /// <summary>Queues a notification off the caller's thread. Returns false only if this dispatcher is already stopped.</summary>
    public bool Enqueue(NoticeMessage message)
    {
        var key = (message.Title, message.Text);
        var nowMs = Environment.TickCount64;
        lock (_gate)
        {
            if (_disposed) return false;
            if (_duplicateWindowMs > 0)
            {
                if (_recent.TryGetValue(key, out var seenAt) && nowMs - seenAt < _duplicateWindowMs) return true;
                foreach (var stale in _recent.Where(p => nowMs - p.Value >= _duplicateWindowMs).Select(p => p.Key).ToArray())
                    _recent.Remove(stale);
                _recent[key] = nowMs;
            }
            while (_queue.Count >= _maxPending)
            {
                _queue.Dequeue();
                Interlocked.Increment(ref _dropped);
            }
            _queue.Enqueue(message);
            if (!_running)
            {
                _running = true;
                _worker = Task.Run(DrainAsync);
            }
            return true;
        }
    }

    internal async Task WaitForIdleAsync(TimeSpan timeout)
    {
        Task current;
        lock (_gate) current = _worker;
        try { await current.WaitAsync(timeout).ConfigureAwait(false); }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { }
    }

    private async Task DrainAsync()
    {
        while (true)
        {
            NoticeMessage next;
            lock (_gate)
            {
                if (_disposed || _queue.Count == 0)
                {
                    _running = false;
                    return;
                }
                next = _queue.Dequeue();
            }

            var current = Interlocked.Increment(ref _inFlight);
            UpdatePeak(current);
            var delivered = false;
            try
            {
                delivered = await _nativeSend(next, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                delivered = true; // Shutting down: do not raise a fallback popup.
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ErrorLog.Write("Aviso nativo", ex);
                delivered = false;
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }

            if (!delivered && !_stop.IsCancellationRequested)
            {
                try { _fallback?.Invoke(next); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write("Aviso próprio", ex); }
            }
        }
    }

    private void UpdatePeak(int value)
    {
        int observed;
        while (value > (observed = Volatile.Read(ref _peakInFlight)))
            if (Interlocked.CompareExchange(ref _peakInFlight, value, observed) == observed) break;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _queue.Clear();
        }
        try { _stop.Cancel(); } catch (ObjectDisposedException) { }
        _stop.Dispose();
    }
}

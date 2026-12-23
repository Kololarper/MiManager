namespace XiControl.Extensions;

/// <summary>
/// Single-writer asynchronous coalescer: ensures at most one worker runs at a time, drops stale
/// intermediate values during bursts, and guarantees the final value applied matches the latest
/// value enqueued.
/// </summary>
public sealed class CoalescedAsyncWriter<T> : IDisposable
{
    private readonly Func<T, CancellationToken, Task> _writeAsync;
    private readonly object _gate = new();
    private CancellationTokenSource _cts = new();
    private Task? _drainTask;
    private T? _pendingValue;
    private bool _hasPending;
    private bool _running;
    private bool _disposed;

    public CoalescedAsyncWriter(Action<T> writeSync, string? tag = null)
        : this((v, _) => { writeSync(v); return Task.CompletedTask; }, tag)
    {
    }

    public CoalescedAsyncWriter(Func<T, CancellationToken, Task> writeAsync, string? tag = null)
    {
        _writeAsync = writeAsync;
        _tag = tag ?? nameof(CoalescedAsyncWriter<T>);
    }

    private readonly string _tag;

    public void Enqueue(T value)
    {
        CancellationToken token;
        lock (_gate)
        {
            if (_disposed) return;
            _pendingValue = value;
            _hasPending = true;
            if (_running) return;
            _running = true;
            token = _cts.Token;
            _drainTask = Task.Run(() => DrainAsync(token));
        }
    }

    private async Task DrainAsync(CancellationToken ct)
    {
        while (true)
        {
            T next;
            lock (_gate)
            {
                if (_disposed || !_hasPending || ct.IsCancellationRequested)
                {
                    _running = false;
                    return;
                }
                next = _pendingValue!;
                _pendingValue = default;
                _hasPending = false;
            }

            try
            {
                await _writeAsync(next, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Ex(_tag, ex);
            }
        }

        lock (_gate)
        {
            _running = false;
        }
    }

    public void Dispose()
    {
        CancellationTokenSource cts;
        Task? drain;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _hasPending = false;
            _pendingValue = default;
            cts = _cts;
            drain = _drainTask;
        }
        try { cts.Cancel(); } catch { /* ignore */ }

        // Only dispose cts once the active drain finishes so linked tokens never throw ObjectDisposedException.
        if (drain is null || drain.IsCompleted)
        {
            cts.Dispose();
            return;
        }

        try
        {
            if (drain.Wait(TimeSpan.FromMilliseconds(250)))
                cts.Dispose();
        }
        catch { /* ignore */ }
    }
}

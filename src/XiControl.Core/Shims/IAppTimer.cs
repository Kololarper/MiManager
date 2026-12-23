namespace XiControl.SystemIntegration;

/// <summary>
/// Central UI-thread marshaler used by WinForms-free shims (UiTimer, SystemEventsSource, XiControlHost).
/// WinUI 3 registers its DispatcherQueue on startup; falls back to SynchronizationContext.Current or inline execution in tests.
/// </summary>
public static class UiDispatcher
{
    private static Action<Action>? _post;

    public static void Attach(Action<Action> post) => _post = post;

    public static void AttachCurrentContext()
    {
        var ctx = SynchronizationContext.Current;
        if (ctx is not null)
            _post = action => ctx.Post(_ => SafeInvoke(action), null);
    }

    public static void Post(Action action)
    {
        if (_post is { } post)
        {
            post(() => SafeInvoke(action));
            return;
        }
        if (SynchronizationContext.Current is { } ctx)
        {
            ctx.Post(_ => SafeInvoke(action), null);
            return;
        }
        SafeInvoke(action);
    }

    private static void SafeInvoke(Action action)
    {
        try { action(); }
        catch (Exception ex) { Log.Ex("UiDispatcher", ex); }
    }
}

public interface IAppTimer : IDisposable
{
    int Interval { get; set; }
    event Action? Tick;
    void Start();
    void Stop();
}

public sealed class WorkerTimer : IAppTimer
{
    private readonly Timer _t;
    private volatile bool _running;
    private int _inFlight;

    public event Action? Tick;

    public WorkerTimer() => _t = new Timer(_ => Fire());

    private void Fire()
    {
        if (!_running || Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0)
            return;
        try
        {
            if (_running) Tick?.Invoke();
        }
        catch (Exception ex) { Log.Ex("WorkerTimer.Tick", ex); }
        finally { Interlocked.Exchange(ref _inFlight, 0); }
    }

    public int Interval { get; set; } = 100;
    public void Start()
    {
        _running = true;
        _t.Change(Interval, Interval);
    }
    public void Stop()
    {
        _running = false;
        _t.Change(Timeout.Infinite, Timeout.Infinite);
    }
    public void Dispose()
    {
        _running = false;
        _t.Dispose();
    }
}

/// <summary>
/// WinForms-free drop-in replacement for upstream UiTimer: uses a thread-pool timer whose ticks
/// are marshaled onto the registered UI thread via <see cref="UiDispatcher"/> without allowing
/// slow UI ticks to pile up in the dispatcher queue.
/// </summary>
public sealed class UiTimer : IAppTimer
{
    private readonly Timer _t;
    private volatile bool _running;
    private int _pending;

    public event Action? Tick;

    public UiTimer() => _t = new Timer(_ => OnTimer());

    private void OnTimer()
    {
        if (!_running || Interlocked.CompareExchange(ref _pending, 1, 0) != 0)
            return;

        try
        {
            UiDispatcher.Post(() =>
            {
                try
                {
                    if (!_running) return;
                    try { Tick?.Invoke(); }
                    catch (Exception ex) { Log.Ex("UiTimer.Tick", ex); }
                }
                finally
                {
                    Interlocked.Exchange(ref _pending, 0);
                }
            });
        }
        catch
        {
            Interlocked.Exchange(ref _pending, 0);
            throw;
        }
    }

    public int Interval { get; set; } = 100;

    public void Start()
    {
        _running = true;
        _t.Change(Interval, Interval);
    }

    public void Stop()
    {
        _running = false;
        _t.Change(Timeout.Infinite, Timeout.Infinite);
    }

    public void Dispose()
    {
        _running = false;
        _t.Dispose();
    }
}

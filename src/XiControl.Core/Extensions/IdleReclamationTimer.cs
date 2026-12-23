namespace XiControl.Extensions;

/// <summary>
/// Thread-safe, generation-guarded one-shot timer used to reclaim idle hidden UI surfaces
/// (e.g., closing the hidden <c>SettingsWindow</c> XAML tree after 60 seconds in tray).
/// </summary>
public sealed class IdleReclamationTimer : IDisposable
{
    private readonly TimeSpan _idleDelay;
    private readonly Action _onReclaimDue;
    private readonly object _gate = new();

    private Timer? _timer;
    private long _generation;
    private bool _armed;
    private bool _disposed;

    public bool IsArmed
    {
        get { lock (_gate) return _armed; }
    }

    public IdleReclamationTimer(TimeSpan idleDelay, Action onReclaimDue)
    {
        if (idleDelay <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(idleDelay), "Idle delay must be positive.");
        _idleDelay = idleDelay;
        _onReclaimDue = onReclaimDue ?? throw new ArgumentNullException(nameof(onReclaimDue));
    }

    public void Arm()
    {
        Timer? oldTimer;
        lock (_gate)
        {
            if (_disposed) return;
            long gen = ++_generation;
            _armed = true;
            oldTimer = _timer;
            _timer = new Timer(OnTimerTick, gen, _idleDelay, Timeout.InfiniteTimeSpan);
        }
        oldTimer?.Dispose();
    }

    public void Cancel()
    {
        Timer? oldTimer;
        lock (_gate)
        {
            ++_generation;
            _armed = false;
            oldTimer = _timer;
            _timer = null;
        }
        oldTimer?.Dispose();
    }

    private void OnTimerTick(object? state)
    {
        long gen = state is long g ? g : -1;
        Timer? doneTimer;
        lock (_gate)
        {
            if (_disposed || !_armed || _generation != gen)
                return;

            _armed = false;
            doneTimer = _timer;
            _timer = null;
        }

        doneTimer?.Dispose();
        try
        {
            _onReclaimDue();
        }
        catch (Exception ex)
        {
            Log.Ex("IdleReclamationTimer.Callback", ex);
        }
    }

    public void Dispose()
    {
        Timer? oldTimer;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            ++_generation;
            _armed = false;
            oldTimer = _timer;
            _timer = null;
        }
        oldTimer?.Dispose();
    }
}

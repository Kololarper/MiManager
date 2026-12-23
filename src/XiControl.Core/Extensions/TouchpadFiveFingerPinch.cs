using XiControl.SystemIntegration;

namespace XiControl.Extensions;

/// <summary>
/// Pure, deterministic recognizer for a Precision Touchpad five-finger pinch gesture without requiring any physical press.
/// Supports both single-packet and split/hybrid HID contact reports (stitching contacts within 45 ms)
/// as well as light-touch 5→4 fingertip merging mid-pinch.
/// </summary>
internal sealed class FiveFingerPinchDetector
{
    private const double MinInitialSpread = 0.105;
    private const double PinchRatioThreshold = 0.76;
    private const double MinSpreadDelta = 0.04;
    private const long ContactExpiryMs = 45;
    private const long CooldownMs = 900;

    private readonly Dictionary<int, (double X, double Y, long TickMs)> _active = new(8);
    private readonly List<int> _stale = new(8);
    private bool _seenFiveFingers;
    private double _peakSpread;
    private bool _triggered;
    private long _lastTriggerTick;

    public bool Update(IReadOnlyList<TouchContact> contacts, long nowTickMs)
    {
        if (contacts.Count == 0)
        {
            Reset();
            return false;
        }

        // Note: TouchContact.Pressure is deliberately ignored — pure capacitive touch coordinates only.
        for (int i = 0; i < contacts.Count; i++)
        {
            var c = contacts[i];
            _active[c.Id] = (c.X, c.Y, nowTickMs);
        }

        // Prune contacts no longer reported across recent multi-packet frames (reuse scratch list to avoid per-frame allocations)
        if (_active.Count > contacts.Count)
        {
            _stale.Clear();
            foreach (var kv in _active)
            {
                if (nowTickMs - kv.Value.TickMs > ContactExpiryMs)
                    _stale.Add(kv.Key);
            }
            for (int i = 0; i < _stale.Count; i++)
                _active.Remove(_stale[i]);
        }

        if (_active.Count <= 2)
        {
            _seenFiveFingers = false;
            _peakSpread = 0;
            _triggered = false;
            return false;
        }

        if (_active.Count >= 5)
            _seenFiveFingers = true;

        if (!_seenFiveFingers || _triggered || _active.Count < 4)
            return false;

        double spread = ComputeMeanSpread(_active);
        if (_peakSpread <= 0)
        {
            if (spread >= MinInitialSpread)
                _peakSpread = spread;
            return false;
        }

        if (spread > _peakSpread)
            _peakSpread = spread;

        if (_peakSpread >= MinInitialSpread &&
            spread <= _peakSpread * PinchRatioThreshold &&
            (_peakSpread - spread) >= MinSpreadDelta)
        {
            if (nowTickMs - _lastTriggerTick < CooldownMs)
                return false;

            _triggered = true;
            _lastTriggerTick = nowTickMs;
            return true;
        }

        return false;
    }

    private void Reset()
    {
        _active.Clear();
        _seenFiveFingers = false;
        _peakSpread = 0;
        _triggered = false;
    }

    private static double ComputeMeanSpread(Dictionary<int, (double X, double Y, long TickMs)> active)
    {
        int count = active.Count;
        if (count == 0) return 0;

        double cx = 0, cy = 0;
        foreach (var c in active.Values)
        {
            cx += c.X;
            cy += c.Y;
        }
        cx /= count;
        cy /= count;

        double totalDist = 0;
        foreach (var c in active.Values)
        {
            double dx = c.X - cx;
            double dy = c.Y - cy;
            totalDist += Math.Sqrt(dx * dx + dy * dy);
        }
        return totalDist / count;
    }

    internal static double ComputeMeanSpread(IEnumerable<(double X, double Y, long TickMs)> contacts)
    {
        double cx = 0, cy = 0;
        int count = 0;
        foreach (var c in contacts)
        {
            cx += c.X;
            cy += c.Y;
            count++;
        }
        if (count == 0) return 0;
        cx /= count;
        cy /= count;

        double totalDist = 0;
        foreach (var c in contacts)
        {
            double dx = c.X - cx;
            double dy = c.Y - cy;
            totalDist += Math.Sqrt(dx * dx + dy * dy);
        }
        return totalDist / count;
    }
}

/// <summary>
/// Background Precision Touchpad listener via shared <see cref="TouchpadInput"/> (<c>RIDEV_INPUTSINK</c>)
/// triggering <see cref="Pinched"/> when a 5-finger pinch is detected (no physical press needed).
/// </summary>
internal sealed class TouchpadPinchWatcher : IDisposable
{
    private readonly Func<bool> _isEnabled;
    private readonly TouchpadInput _input;
    private readonly FiveFingerPinchDetector _detector = new();
    private readonly object _lock = new();
    private bool _attached;

    public event Action? Pinched;

    public TouchpadPinchWatcher(ForkConfig forkCfg, TouchpadInput input)
        : this(() => forkCfg.FiveFingerPinchScreenshot, input)
    {
    }

    internal TouchpadPinchWatcher(Func<bool> isEnabled, TouchpadInput input)
    {
        _isEnabled = isEnabled ?? throw new ArgumentNullException(nameof(isEnabled));
        _input = input;
    }

    public void Start() => Apply();

    public void Apply()
    {
        if (_isEnabled()) Attach();
        else Detach();
    }

    private void OnFrame(IReadOnlyList<TouchContact> contacts)
    {
        bool fired;
        lock (_lock)
            fired = _detector.Update(contacts, Environment.TickCount64);
        if (fired)
            Pinched?.Invoke();
    }

    private void Attach()
    {
        lock (_lock)
        {
            if (_attached) return;
            _attached = true;
        }
        _input.Frame += OnFrame;
        _input.Acquire(pressure: false);
    }

    private void Detach()
    {
        lock (_lock)
        {
            if (!_attached) return;
            _attached = false;
        }
        _input.Frame -= OnFrame;
        _input.Release(pressure: false);
    }

    public void Dispose() => Detach();
}

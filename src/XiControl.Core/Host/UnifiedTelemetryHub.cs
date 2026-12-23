using Microsoft.Win32;
using XiControl.Config;
using XiControl.SystemIntegration;
using XiControl.Wmi;

namespace XiControl.Host;

[Flags]
public enum TelemetryFields
{
    None = 0,
    BatteryPower = 1 << 0,
    PowerCpuFallback = 1 << 1,
    AdapterWatts = 1 << 2,
    Cpu = 1 << 3,
    Gpu = 1 << 4,
    Npu = 1 << 5,
    Ram = 1 << 6,
    Temp = 1 << 7,

    QuickPanelStats = BatteryPower | Cpu | Ram | Temp,
    HomeDashboard = BatteryPower | AdapterWatts | Cpu | Ram | Temp,
    MonitorAll = BatteryPower | AdapterWatts | Cpu | Gpu | Npu | Ram | Temp,
}

public readonly record struct TelemetrySnapshot
{
    public long SampleTickMs { get; init; }
    public TelemetryFields SampledFields { get; init; }

    public float BatteryWatts { get; init; }
    public float EffectivePowerWatts { get; init; }
    public bool PowerFromCpuPackage { get; init; }
    public int AdapterWatts { get; init; }

    public float CpuPercent { get; init; }

    public bool GpuAvailable { get; init; }
    public float GpuPercent { get; init; }
    public float GpuWatts { get; init; }
    public float GpuMhz { get; init; }

    public bool NpuPresent { get; init; }
    public float NpuPercent { get; init; }

    public float RamPercent { get; init; }
    public float RamUsedGb { get; init; }
    public float RamTotalGb { get; init; }

    public bool TempPresent { get; init; }
    public float TempCelsius { get; init; }
    public TempSource TempSource { get; init; }

    public static TelemetrySnapshot Empty => new()
    {
        BatteryWatts = float.NaN,
        EffectivePowerWatts = float.NaN,
        CpuPercent = float.NaN,
        GpuPercent = float.NaN,
        GpuWatts = float.NaN,
        GpuMhz = float.NaN,
        NpuPercent = float.NaN,
        RamPercent = float.NaN,
        RamUsedGb = float.NaN,
        RamTotalGb = float.NaN,
        TempCelsius = float.NaN,
    };
}

public interface ITelemetrySensorBackend : IDisposable
{
    bool IsNpuPresent { get; }
    void ResetDeltaBaselines();
    (float BatteryWatts, bool Alive, bool RateUnknown) ReadBatteryPower();
    float ReadCpuPackagePower();
    int ReadAdapterWatts();
    bool TryReadCpu(out float percent);
    (bool Available, bool HasSample, float LoadPct, float Watts, float Mhz) ReadGpu();
    bool TryReadNpu(out float percent);
    (bool Ok, float Percent, float UsedGb, float TotalGb) ReadRam();
    (float Celsius, bool Present, TempSource Source) ReadTemp();
}

internal sealed class SystemTelemetrySensorBackend : ITelemetrySensorBackend
{
    private readonly AppConfig _cfg;
    private readonly IMifsClient _mifs;

    private PowerDraw? _powerDraw;
    private EnergyMeterPower? _energyMeter;
    private CpuLoad? _cpuLoad;
    private GpuTelemetry? _gpuTel;
    private TemperatureSource? _tempSrc;
    private NpuLoad? _npuLoad;
    private bool? _npuPresent;
    private bool _disposed;

    public SystemTelemetrySensorBackend(AppConfig cfg, IMifsClient mifs)
    {
        _cfg = cfg;
        _mifs = mifs;
    }

    public bool IsNpuPresent => _npuPresent ??= NpuLoad.Present;

    public void ResetDeltaBaselines()
    {
        _cpuLoad?.Reset();
        _gpuTel?.Reset();
        _npuLoad?.Reset();
    }

    public (float BatteryWatts, bool Alive, bool RateUnknown) ReadBatteryPower()
    {
        if (_disposed) return (float.NaN, false, false);
        _powerDraw ??= new PowerDraw();
        bool alive = _powerDraw.TryReadWatts(out float watts);
        return (watts, alive, _powerDraw.RateUnknown);
    }

    public float ReadCpuPackagePower()
    {
        if (_disposed) return float.NaN;
        _energyMeter ??= new EnergyMeterPower();
        return _energyMeter.ReadWatts();
    }

    public int ReadAdapterWatts()
    {
        if (_disposed) return 0;
        try
        {
            return PowerLine.IsOnline() ? _mifs.GetAdapterWatts() : 0;
        }
        catch
        {
            return 0;
        }
    }

    public bool TryReadCpu(out float percent)
    {
        percent = float.NaN;
        if (_disposed) return false;
        _cpuLoad ??= new CpuLoad();
        return _cpuLoad.TryRead(out percent);
    }

    public (bool Available, bool HasSample, float LoadPct, float Watts, float Mhz) ReadGpu()
    {
        if (_disposed) return (false, false, float.NaN, float.NaN, float.NaN);
        _gpuTel ??= new GpuTelemetry();
        bool ok = _gpuTel.TryRead(out float load, out float watts, out float mhz);
        return (_gpuTel.Available, ok, load, watts, mhz);
    }

    public bool TryReadNpu(out float percent)
    {
        percent = float.NaN;
        if (_disposed || !IsNpuPresent) return false;
        _npuLoad ??= new NpuLoad();
        return _npuLoad.TryRead(out percent);
    }

    public (bool Ok, float Percent, float UsedGb, float TotalGb) ReadRam()
    {
        if (_disposed) return (false, float.NaN, float.NaN, float.NaN);
        bool ok = MemoryLoad.TryRead(out float pct, out float used, out float total);
        return (ok, pct, used, total);
    }

    public (float Celsius, bool Present, TempSource Source) ReadTemp()
    {
        if (_disposed) return (float.NaN, false, TempSource.None);
        _tempSrc ??= new TemperatureSource(_cfg.ForceAcpiTemperature, () => _cfg.TemperatureDomain);
        float c = _tempSrc.ReadC();
        return (c, !float.IsNaN(c) || _tempSrc.Present, _tempSrc.Source);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _powerDraw?.Dispose();
        _energyMeter?.Dispose();
        _gpuTel?.Dispose();
        _tempSrc?.Dispose();
        _npuLoad?.Dispose();
    }
}

/// <summary>
/// Single demand-driven, ref-counted, field-mask-gated telemetry hub for Mi Manager.
/// <list type="bullet">
/// <item>Owns at most one shared instance of each hardware/OS sensor across HomePage, QuickPanel, MonitorWindow, and Win32TrayMetricIcon.</item>
/// <item>Drops completely to <c>0 Hz</c> whenever all subscribers close/unsubscribe, when the Windows session locks, or during system sleep.</item>
/// <item>Queries only the union of <see cref="TelemetryFields"/> required by due subscribers on each tick.</item>
/// </list>
/// </summary>
public sealed class UnifiedTelemetryHub : IDisposable
{
    private const int MinIntervalMs = 250;
    private const int WarmUpDelayMs = 250;
    private const long FreshOnDemandWindowMs = 1200;

    private sealed class Subscription : IDisposable
    {
        private readonly UnifiedTelemetryHub _owner;
        private int _disposed;

        public long Id { get; }
        public string Name { get; }
        public TelemetryFields Fields { get; set; }
        public int IntervalMs { get; set; }
        public long NextDueTickMs { get; set; }
        public bool NeedsWarmUpDelta { get; set; }
        public Action<TelemetrySnapshot> Callback { get; }

        public Subscription(
            UnifiedTelemetryHub owner,
            long id,
            string name,
            TelemetryFields fields,
            int intervalMs,
            long nextDueTickMs,
            Action<TelemetrySnapshot> callback)
        {
            _owner = owner;
            Id = id;
            Name = name;
            Fields = fields;
            IntervalMs = intervalMs;
            NextDueTickMs = nextDueTickMs;
            Callback = callback;
        }

        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                _owner.Unsubscribe(Id);
        }
    }

    private readonly ITelemetrySensorBackend _sensors;
    private readonly IPowerEvents? _powerEvents;
    private readonly Func<long> _clock;
    private readonly bool _autoScheduleTimer;
    private readonly bool _listenSystemSessionSwitch;
    private readonly object _stateLock = new();
    private readonly object _sampleLock = new();
    private readonly Dictionary<long, Subscription> _subs = new();
    private readonly Timer? _timer;

    private long _nextSubId;
    private bool _sessionLocked;
    private bool _systemSuspended;
    private bool _wasIdle = true;
    private bool _pendingBaselineReset;
    private int _tickRunning;
    private bool _rescheduleRequested;
    private TelemetrySnapshot _latest = TelemetrySnapshot.Empty;
    private bool _disposed;

    public TelemetrySnapshot LatestSnapshot
    {
        get { lock (_stateLock) return _latest; }
    }

    public int SubscriberCount
    {
        get { lock (_stateLock) return _subs.Count; }
    }

    public TelemetryFields ActiveFieldsMask
    {
        get
        {
            lock (_stateLock)
            {
                if (_disposed || _sessionLocked || _systemSuspended || _subs.Count == 0)
                    return TelemetryFields.None;
                TelemetryFields union = TelemetryFields.None;
                foreach (var s in _subs.Values)
                    union |= s.Fields;
                return union;
            }
        }
    }

    public bool IsPolling
    {
        get
        {
            lock (_stateLock)
            {
                return !_disposed && !_sessionLocked && !_systemSuspended && _subs.Count > 0;
            }
        }
    }

    public UnifiedTelemetryHub(
        AppConfig cfg,
        IMifsClient mifs,
        IPowerEvents? powerEvents = null)
        : this(
            new SystemTelemetrySensorBackend(cfg, mifs),
            powerEvents,
            clock: null,
            autoScheduleTimer: true,
            listenSystemSessionSwitch: true)
    {
    }

    internal UnifiedTelemetryHub(
        ITelemetrySensorBackend sensors,
        IPowerEvents? powerEvents = null,
        Func<long>? clock = null,
        bool autoScheduleTimer = true,
        bool listenSystemSessionSwitch = false)
    {
        _sensors = sensors ?? throw new ArgumentNullException(nameof(sensors));
        _powerEvents = powerEvents;
        _clock = clock ?? (static () => Environment.TickCount64);
        _autoScheduleTimer = autoScheduleTimer;
        _listenSystemSessionSwitch = listenSystemSessionSwitch;

        if (_autoScheduleTimer)
            _timer = new Timer(_ => RunDueTick(), null, Timeout.Infinite, Timeout.Infinite);

        if (_powerEvents is not null)
            _powerEvents.PowerModeChanged += OnPowerModeChanged;

        if (_listenSystemSessionSwitch)
            SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    /// <summary>
    /// Subscribes a UI or tray consumer to demand-driven telemetry updates.
    /// Disposing the returned handle immediately decrements the hub's ref-count (dropping to 0 Hz when last subscriber leaves).
    /// </summary>
    public IDisposable Subscribe(
        string consumerName,
        TelemetryFields fields,
        int intervalMs,
        Action<TelemetrySnapshot> onSnapshot)
    {
        ArgumentNullException.ThrowIfNull(onSnapshot);
        int clampedInterval = Math.Clamp(intervalMs, MinIntervalMs, 60_000);
        long now = _clock();

        Subscription sub;
        bool triggerNow;
        lock (_stateLock)
        {
            if (_disposed || fields == TelemetryFields.None)
                return NoopDisposable.Instance;

            long id = ++_nextSubId;
            sub = new Subscription(this, id, consumerName, fields, clampedInterval, now, onSnapshot);
            _subs[id] = sub;
            triggerNow = !_sessionLocked && !_systemSuspended;
            if (triggerNow && _wasIdle)
            {
                _wasIdle = false;
                _pendingBaselineReset = true;
            }
        }

        if (triggerNow)
        {
            if (_autoScheduleTimer)
                ScheduleTimer(0);
        }

        return sub;
    }

    /// <summary>
    /// Reads an on-demand snapshot for <paramref name="fields"/>. Reuses the latest cached sample if all requested
    /// fields were sampled within <c>1200 ms</c>, avoiding duplicate WMI/IOCTL bursts during UI transitions.
    /// </summary>
    public TelemetrySnapshot ReadOnDemand(TelemetryFields fields)
    {
        if (fields == TelemetryFields.None)
            return LatestSnapshot;

        long now = _clock();
        lock (_stateLock)
        {
            if (_disposed)
                return TelemetrySnapshot.Empty;

            if (_latest.SampleTickMs > 0 &&
                now - _latest.SampleTickMs <= FreshOnDemandWindowMs &&
                (_latest.SampledFields & fields) == fields)
            {
                return _latest;
            }
        }

        return SampleFieldsSerialized(fields);
    }

    internal void SetSessionLocked(bool locked)
    {
        bool shouldWake = false;
        lock (_stateLock)
        {
            if (_disposed || _sessionLocked == locked) return;
            _sessionLocked = locked;
            if (locked)
            {
                _wasIdle = true;
                StopTimerLocked();
                return;
            }

            if (!_systemSuspended && _subs.Count > 0)
            {
                _wasIdle = false;
                _pendingBaselineReset = true;
                long now = _clock();
                foreach (var s in _subs.Values)
                    s.NextDueTickMs = now;
                shouldWake = true;
            }
        }

        if (shouldWake && _autoScheduleTimer)
            ScheduleTimer(0);
    }

    internal void SetSystemSuspended(bool suspended)
    {
        bool shouldWake = false;
        lock (_stateLock)
        {
            if (_disposed || _systemSuspended == suspended) return;
            _systemSuspended = suspended;
            if (suspended)
            {
                _wasIdle = true;
                StopTimerLocked();
                return;
            }

            if (!_sessionLocked && _subs.Count > 0)
            {
                _wasIdle = false;
                _pendingBaselineReset = true;
                long now = _clock();
                foreach (var s in _subs.Values)
                    s.NextDueTickMs = now;
                shouldWake = true;
            }
        }

        if (shouldWake && _autoScheduleTimer)
            ScheduleTimer(0);
    }

    /// <summary>Executes any due subscriber samples deterministically (used both by background timer and unit tests).</summary>
    internal void RunDueTick()
    {
        if (Interlocked.Exchange(ref _tickRunning, 1) != 0)
        {
            lock (_stateLock) { _rescheduleRequested = true; }
            return;
        }

        try
        {
            while (true)
            {
                List<Subscription>? dueSubs = null;
                TelemetryFields dueFields = TelemetryFields.None;
                long now = _clock();

                lock (_stateLock)
                {
                    _rescheduleRequested = false;
                    if (_disposed || _sessionLocked || _systemSuspended || _subs.Count == 0)
                    {
                        _wasIdle = true;
                        StopTimerLocked();
                        return;
                    }

                    foreach (var s in _subs.Values)
                    {
                        if (s.NextDueTickMs <= now)
                        {
                            dueSubs ??= new List<Subscription>(_subs.Count);
                            dueSubs.Add(s);
                            dueFields |= s.Fields;
                        }
                    }
                }

                if (dueSubs is { Count: > 0 } && dueFields != TelemetryFields.None)
                {
                    var snap = SampleFieldsSerialized(dueFields);
                    long afterSample = _clock();

                    lock (_stateLock)
                    {
                        foreach (var s in dueSubs)
                        {
                            if (!_subs.ContainsKey(s.Id)) continue;

                            bool missingPrimedDelta =
                                ((s.Fields & TelemetryFields.Cpu) != 0 && float.IsNaN(snap.CpuPercent)) ||
                                ((s.Fields & TelemetryFields.Gpu) != 0 && snap.GpuAvailable && float.IsNaN(snap.GpuPercent)) ||
                                ((s.Fields & TelemetryFields.Npu) != 0 && snap.NpuPresent && float.IsNaN(snap.NpuPercent));

                            if (missingPrimedDelta && !s.NeedsWarmUpDelta)
                            {
                                // Prime completed on first sample; fire one fast warm-up tick at 250 ms so UI gets live delta %
                                s.NeedsWarmUpDelta = true;
                                s.NextDueTickMs = afterSample + Math.Min(WarmUpDelayMs, s.IntervalMs);
                            }
                            else
                            {
                                s.NeedsWarmUpDelta = false;
                                s.NextDueTickMs = afterSample + s.IntervalMs;
                            }
                        }
                    }

                    foreach (var s in dueSubs)
                    {
                        if (s.IsDisposed) continue;
                        try { s.Callback(snap); }
                        catch (Exception ex) { Log.Ex($"UnifiedTelemetryHub.Deliver({s.Name})", ex); }
                    }
                }

                long nextDelayMs;
                bool loopAgain;
                lock (_stateLock)
                {
                    if (_disposed || _sessionLocked || _systemSuspended || _subs.Count == 0)
                    {
                        _wasIdle = true;
                        StopTimerLocked();
                        return;
                    }

                    loopAgain = _rescheduleRequested;
                    long nowCheck = _clock();
                    long earliest = long.MaxValue;
                    foreach (var s in _subs.Values)
                    {
                        if (s.NextDueTickMs < earliest)
                            earliest = s.NextDueTickMs;
                    }
                    nextDelayMs = earliest == long.MaxValue ? Timeout.Infinite : Math.Max(0L, earliest - nowCheck);
                    if (nextDelayMs == 0 && _autoScheduleTimer)
                        loopAgain = true;
                }

                if (!loopAgain)
                {
                    if (_autoScheduleTimer && nextDelayMs >= 0)
                        ScheduleTimer((int)Math.Min(nextDelayMs, 60_000));
                    return;
                }
            }
        }
        finally
        {
            Interlocked.Exchange(ref _tickRunning, 0);
        }
    }

    private TelemetrySnapshot SampleFieldsSerialized(TelemetryFields fields)
    {
        lock (_sampleLock)
        {
            TelemetrySnapshot prev;
            bool resetBaselines;
            lock (_stateLock)
            {
                if (_disposed) return TelemetrySnapshot.Empty;
                prev = _latest;
                resetBaselines = _pendingBaselineReset;
                _pendingBaselineReset = false;
            }

            if (resetBaselines)
                _sensors.ResetDeltaBaselines();

            float batWatts = prev.BatteryWatts;
            float effPower = prev.EffectivePowerWatts;
            bool fromPkg = prev.PowerFromCpuPackage;

            if ((fields & (TelemetryFields.BatteryPower | TelemetryFields.PowerCpuFallback)) != 0)
            {
                var (bw, alive, rateUnknown) = _sensors.ReadBatteryPower();
                batWatts = bw;
                if ((fields & TelemetryFields.PowerCpuFallback) != 0 &&
                    TrayMetricFormat.UsesCpuPackageFallback(alive, rateUnknown))
                {
                    float pkg = _sensors.ReadCpuPackagePower();
                    effPower = pkg;
                    fromPkg = !float.IsNaN(pkg);
                }
                else
                {
                    effPower = bw;
                    fromPkg = false;
                }
            }

            int adapterW = (fields & TelemetryFields.AdapterWatts) != 0
                ? _sensors.ReadAdapterWatts()
                : prev.AdapterWatts;

            float cpuPct = prev.CpuPercent;
            if ((fields & TelemetryFields.Cpu) != 0)
                cpuPct = _sensors.TryReadCpu(out float c) ? c : float.NaN;

            bool gpuAvail = prev.GpuAvailable;
            float gpuPct = prev.GpuPercent;
            float gpuW = prev.GpuWatts;
            float gpuMhz = prev.GpuMhz;
            if ((fields & TelemetryFields.Gpu) != 0)
            {
                var g = _sensors.ReadGpu();
                gpuAvail = g.Available;
                if (g.Available && g.HasSample)
                {
                    gpuPct = g.LoadPct;
                    gpuW = g.Watts;
                    gpuMhz = g.Mhz;
                }
                else
                {
                    gpuPct = float.NaN;
                }
            }

            bool npuPres = _sensors.IsNpuPresent;
            float npuPct = prev.NpuPercent;
            if ((fields & TelemetryFields.Npu) != 0)
                npuPct = npuPres && _sensors.TryReadNpu(out float n) ? n : float.NaN;

            float ramPct = prev.RamPercent;
            float ramUsed = prev.RamUsedGb;
            float ramTotal = prev.RamTotalGb;
            if ((fields & TelemetryFields.Ram) != 0)
            {
                var r = _sensors.ReadRam();
                if (r.Ok)
                {
                    ramPct = r.Percent;
                    ramUsed = r.UsedGb;
                    ramTotal = r.TotalGb;
                }
                else
                {
                    ramPct = float.NaN;
                }
            }

            bool tempPres = prev.TempPresent;
            float tempC = prev.TempCelsius;
            TempSource tempSrc = prev.TempSource;
            if ((fields & TelemetryFields.Temp) != 0)
            {
                var t = _sensors.ReadTemp();
                tempC = t.Celsius;
                tempPres = t.Present;
                tempSrc = t.Source;
            }

            var next = new TelemetrySnapshot
            {
                SampleTickMs = _clock(),
                SampledFields = fields,
                BatteryWatts = batWatts,
                EffectivePowerWatts = effPower,
                PowerFromCpuPackage = fromPkg,
                AdapterWatts = adapterW,
                CpuPercent = cpuPct,
                GpuAvailable = gpuAvail,
                GpuPercent = gpuPct,
                GpuWatts = gpuW,
                GpuMhz = gpuMhz,
                NpuPresent = npuPres,
                NpuPercent = npuPct,
                RamPercent = ramPct,
                RamUsedGb = ramUsed,
                RamTotalGb = ramTotal,
                TempPresent = tempPres,
                TempCelsius = tempC,
                TempSource = tempSrc,
            };

            lock (_stateLock)
            {
                _latest = next;
            }

            return next;
        }
    }

    private void Unsubscribe(long id)
    {
        int? nextDueDelay = null;
        lock (_stateLock)
        {
            if (!_subs.Remove(id))
                return;

            if (_subs.Count == 0 || _sessionLocked || _systemSuspended || _disposed)
            {
                _wasIdle = true;
                StopTimerLocked();
                return;
            }

            long now = _clock();
            long earliest = long.MaxValue;
            foreach (var s in _subs.Values)
            {
                if (s.NextDueTickMs < earliest)
                    earliest = s.NextDueTickMs;
            }
            if (earliest != long.MaxValue)
                nextDueDelay = (int)Math.Clamp(earliest - now, 0L, 60_000L);
        }

        if (_autoScheduleTimer && nextDueDelay is int d)
            ScheduleTimer(d);
    }

    private void ScheduleTimer(int dueMs)
    {
        try
        {
            _timer?.Change(Math.Max(0, dueMs), Timeout.Infinite);
        }
        catch (ObjectDisposedException) { /* shutting down */ }
    }

    private void StopTimerLocked()
    {
        try
        {
            _timer?.Change(Timeout.Infinite, Timeout.Infinite);
        }
        catch (ObjectDisposedException) { /* shutting down */ }
    }

    private void OnPowerModeChanged(PowerModes mode)
    {
        if (mode == PowerModes.Suspend)
            SetSystemSuspended(true);
        else if (mode == PowerModes.Resume)
            SetSystemSuspended(false);
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock)
            SetSessionLocked(true);
        else if (e.Reason == SessionSwitchReason.SessionUnlock)
            SetSessionLocked(false);
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
            _subs.Clear();
            StopTimerLocked();
        }

        if (_powerEvents is not null)
            _powerEvents.PowerModeChanged -= OnPowerModeChanged;

        if (_listenSystemSessionSwitch)
            SystemEvents.SessionSwitch -= OnSessionSwitch;

        _timer?.Dispose();

        lock (_sampleLock)
        {
            _sensors.Dispose();
        }
    }

    private sealed class NoopDisposable : IDisposable
    {
        public static readonly NoopDisposable Instance = new();
        public void Dispose() { }
    }
}

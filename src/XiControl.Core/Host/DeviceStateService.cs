using XiControl.SystemIntegration;
using XiControl.Wmi;

namespace XiControl.Host;

public readonly record struct LiveTelemetrySnapshot(
    float PowerW,
    float CpuPct,
    float RamPct,
    float TempC);

/// <summary>
/// Thin in-process hardware state &amp; telemetry facade owned by <see cref="XiControlHost"/>.
/// Delegates all live sensor sampling to <see cref="UnifiedTelemetryHub"/> (eliminating duplicate
/// <see cref="PowerDraw"/>/<see cref="CpuLoad"/>/<see cref="TemperatureSource"/> handles) and caches
/// fast readouts off the UI thread in preparation for the 0.4.x GUI/MMHP split.
/// </summary>
internal sealed class DeviceStateService : IDisposable
{
    private readonly IMifsClient _mifs;
    private readonly UnifiedTelemetryHub _telemetryHub;

    private readonly object _cacheLock = new();
    private volatile bool _disposed;
    private PerfMode? _lastMode;
    private int? _lastBrightness;
    private bool? _lastAutoStart;

    public UnifiedTelemetryHub Telemetry => _telemetryHub;
    public PerfMode? LastKnownPerfMode { get { lock (_cacheLock) return _lastMode; } }
    public int? LastKnownBrightness { get { lock (_cacheLock) return _lastBrightness; } }
    public bool? LastKnownAutoStart { get { lock (_cacheLock) return _lastAutoStart; } }

    public DeviceStateService(IMifsClient mifs, UnifiedTelemetryHub telemetryHub)
    {
        _mifs = mifs ?? throw new ArgumentNullException(nameof(mifs));
        _telemetryHub = telemetryHub ?? throw new ArgumentNullException(nameof(telemetryHub));
    }

    public void UpdatePerfMode(PerfMode? mode)
    {
        if (mode is PerfMode m)
            lock (_cacheLock) _lastMode = m;
    }

    public void UpdateBrightness(int? level)
    {
        if (level is int v)
            lock (_cacheLock) _lastBrightness = v;
    }

    public void UpdateAutoStart(bool enabled)
    {
        lock (_cacheLock) _lastAutoStart = enabled;
    }

    public Task<PerfMode?> GetPerfModeAsync() => Task.Run(() =>
    {
        if (_disposed) return LastKnownPerfMode;
        try
        {
            var mode = _mifs.GetPerfMode();
            if (mode is PerfMode m)
                lock (_cacheLock) _lastMode = m;
            return mode;
        }
        catch (Exception ex)
        {
            Log.Ex("DeviceStateService.GetPerfMode", ex);
            return LastKnownPerfMode;
        }
    });

    public Task<int?> GetBrightnessAsync() => Task.Run(() =>
    {
        if (_disposed) return LastKnownBrightness;
        int? b = Brightness.Get();
        if (b is int val)
            lock (_cacheLock) _lastBrightness = val;
        return b;
    });

    public Task<bool> GetAutoStartAsync() => Task.Run(() =>
    {
        bool on = AutoStart.IsEnabled();
        lock (_cacheLock) _lastAutoStart = on;
        return on;
    });

    public LiveTelemetrySnapshot ReadLiveTelemetry()
    {
        if (_disposed)
            return new(float.NaN, float.NaN, float.NaN, float.NaN);

        var snap = _telemetryHub.ReadOnDemand(TelemetryFields.QuickPanelStats);
        return new LiveTelemetrySnapshot(
            snap.BatteryWatts,
            snap.CpuPercent,
            snap.RamPercent,
            snap.TempCelsius);
    }

    public void Dispose()
    {
        _disposed = true;
    }
}

using System.Text.Json;
using System.Text.Json.Serialization;
using XiControl.Config;
using XiControl.Diagnostics;
using XiControl.Extensions;

namespace XiControl.SystemIntegration;

/// <summary>Tri-state support status for a hardware capability probe.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FeatureSupportState>))]
public enum FeatureSupportState
{
    Unknown = 0,
    Supported = 1,
    Unsupported = 2,
}

/// <summary>
/// Cached snapshot of detected hardware/firmware feature capabilities for the current laptop.
/// </summary>
public sealed record HardwareCapabilityReport
{
    public int SchemaVersion { get; init; } = 1;
    public string HardwareFingerprint { get; init; } = "";
    public DateTimeOffset DetectedAtUtc { get; init; }

    public FeatureSupportState BatteryCare { get; init; } = FeatureSupportState.Unknown;
    public FeatureSupportState PerformanceModes { get; init; } = FeatureSupportState.Unknown;
    public FeatureSupportState AdapterWatts { get; init; } = FeatureSupportState.Unknown;
    public FeatureSupportState BatteryHealth { get; init; } = FeatureSupportState.Unknown;
    public FeatureSupportState KeyboardBacklight { get; init; } = FeatureSupportState.Unknown;
    public FeatureSupportState NumpadBacklight { get; init; } = FeatureSupportState.Unknown;
    public FeatureSupportState TouchpadToggle { get; init; } = FeatureSupportState.Unknown;
    public FeatureSupportState TouchpadGestures { get; init; } = FeatureSupportState.Unknown;
    public FeatureSupportState TouchscreenToggle { get; init; } = FeatureSupportState.Unknown;
    public FeatureSupportState AmbientLightSensor { get; init; } = FeatureSupportState.Unknown;
    public FeatureSupportState AutoBrightness { get; init; } = FeatureSupportState.Unknown;
    public FeatureSupportState ScreenBrightness { get; init; } = FeatureSupportState.Unknown;
    public FeatureSupportState NpuTelemetry { get; init; } = FeatureSupportState.Unknown;
    public int[] SupportedRefreshRatesHz { get; init; } = [];

    /// <summary>Compares only capability fields (ignoring <see cref="DetectedAtUtc"/>).</summary>
    public bool HasSameCapabilitiesAs(HardwareCapabilityReport? other)
    {
        if (other is null) return false;
        return string.Equals(HardwareFingerprint, other.HardwareFingerprint, StringComparison.Ordinal)
               && BatteryCare == other.BatteryCare
               && PerformanceModes == other.PerformanceModes
               && AdapterWatts == other.AdapterWatts
               && BatteryHealth == other.BatteryHealth
               && KeyboardBacklight == other.KeyboardBacklight
               && NumpadBacklight == other.NumpadBacklight
               && TouchpadToggle == other.TouchpadToggle
               && TouchpadGestures == other.TouchpadGestures
               && TouchscreenToggle == other.TouchscreenToggle
               && AmbientLightSensor == other.AmbientLightSensor
               && AutoBrightness == other.AutoBrightness
               && ScreenBrightness == other.ScreenBrightness
               && NpuTelemetry == other.NpuTelemetry
               && SupportedRefreshRatesHz.AsSpan().SequenceEqual(other.SupportedRefreshRatesHz);
    }
}

/// <summary>
/// Hardware capability detection engine:
/// - Runs initial read-only detection on first launch.
/// - Persists and reuses cached results across launches while hardware/firmware fingerprint matches.
/// - Periodically refreshes in the background on a low-frequency interval (default 6 hours).
/// - Emits <see cref="Changed"/> only when hardware/firmware fingerprint or detected capabilities change.
/// </summary>
public sealed class HardwareCapabilityEngine : IDisposable
{
    public const string CacheFileName = "hardware-capabilities.json";
    public static readonly TimeSpan DefaultRefreshInterval = TimeSpan.FromHours(6);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _cachePath;
    private readonly Func<string> _getFingerprint;
    private readonly Func<string, DateTimeOffset, HardwareCapabilityReport> _probe;
    private readonly TimeSpan _refreshInterval;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly object _gate = new();

    private HardwareCapabilityReport? _current;
    private Timer? _timer;
    private int _refreshing;
    private volatile bool _disposed;

    public HardwareCapabilityReport? Current
    {
        get { lock (_gate) return _current; }
    }

    public event Action<HardwareCapabilityReport>? Changed;

    public static string DefaultCachePath
    {
        get
        {
            if (AppPaths.Portable && !string.IsNullOrWhiteSpace(AppPaths.DataDir))
                return Path.Combine(AppPaths.DataDir, CacheFileName);

            string local = "";
            try
            {
                string expanded = SessionUser.Expand("%LOCALAPPDATA%");
                if (!string.IsNullOrWhiteSpace(expanded) && !expanded.Contains('%'))
                    local = expanded;
            }
            catch { /* fall back */ }
            if (string.IsNullOrWhiteSpace(local))
                local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local, "Mi Manager", CacheFileName);
        }
    }

    public HardwareCapabilityEngine(
        Func<string> getFingerprint,
        Func<string, DateTimeOffset, HardwareCapabilityReport> probe,
        string? cachePath = null,
        TimeSpan? refreshInterval = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _getFingerprint = getFingerprint ?? throw new ArgumentNullException(nameof(getFingerprint));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _cachePath = string.IsNullOrWhiteSpace(cachePath) ? DefaultCachePath : cachePath;
        _refreshInterval = refreshInterval ?? DefaultRefreshInterval;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Loads cached capabilities if valid and matching the current hardware/firmware fingerprint.
    /// Runs an initial probe immediately on first launch or whenever the fingerprint changes,
    /// then schedules low-frequency background refreshes.
    /// </summary>
    public HardwareCapabilityReport InitializeAndStart()
    {
        if (_disposed)
            return Current ?? new HardwareCapabilityReport();

        string fingerprint = SafeGetFingerprint();
        var cached = LoadCache();
        var now = _utcNow();

        bool cacheValid = cached is not null
                          && cached.SchemaVersion == 1
                          && string.Equals(cached.HardwareFingerprint, fingerprint, StringComparison.Ordinal);

        if (cacheValid)
        {
            lock (_gate) _current = cached;
            bool isStale = now - cached!.DetectedAtUtc >= _refreshInterval;
            StartTimer(isStale ? TimeSpan.FromSeconds(1) : _refreshInterval);
            return cached;
        }

        // First launch or BIOS/board fingerprint changed: probe immediately and persist.
        var fresh = RefreshNow(forceSave: true);
        StartTimer(_refreshInterval);
        return fresh;
    }

    /// <summary>Runs a single read-only capability probe, updating cache and raising <see cref="Changed"/> if modified.</summary>
    public HardwareCapabilityReport RefreshNow(bool forceSave = false)
    {
        if (_disposed)
            return Current ?? new HardwareCapabilityReport();

        if (Interlocked.Exchange(ref _refreshing, 1) != 0)
            return Current ?? new HardwareCapabilityReport();

        try
        {
            string fingerprint = SafeGetFingerprint();
            var now = _utcNow();
            var next = _probe(fingerprint, now);
            if (_disposed)
                return Current ?? next;

            HardwareCapabilityReport? prev;
            bool changed;
            lock (_gate)
            {
                prev = _current;
                changed = !next.HasSameCapabilitiesAs(prev);
                _current = next;
            }

            if (changed || forceSave || prev is null)
                SaveCache(next);

            if (changed)
                Changed?.Invoke(next);

            return next;
        }
        catch (Exception ex)
        {
            AppLog.Ex("HardwareCapabilityEngine.Refresh", ex);
            return Current ?? new HardwareCapabilityReport();
        }
        finally
        {
            Volatile.Write(ref _refreshing, 0);
        }
    }

    private void StartTimer(TimeSpan dueTime)
    {
        if (_disposed || _refreshInterval <= TimeSpan.Zero)
            return;

        lock (_gate)
        {
            _timer?.Dispose();
            _timer = new Timer(_ => _ = Task.Run(() => RefreshNow()), null, dueTime, _refreshInterval);
        }
    }

    private string SafeGetFingerprint()
    {
        try { return _getFingerprint() ?? ""; }
        catch (Exception ex)
        {
            AppLog.Ex("HardwareCapabilityEngine.Fingerprint", ex);
            return "";
        }
    }

    private HardwareCapabilityReport? LoadCache()
    {
        try
        {
            if (!File.Exists(_cachePath))
                return null;
            string json = File.ReadAllText(_cachePath);
            if (string.IsNullOrWhiteSpace(json))
                return null;
            return JsonSerializer.Deserialize<HardwareCapabilityReport>(json, JsonOpts);
        }
        catch (Exception ex)
        {
            AppLog.Ex("HardwareCapabilityEngine.LoadCache", ex);
            return null;
        }
    }

    private void SaveCache(HardwareCapabilityReport report)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_cachePath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            string json = JsonSerializer.Serialize(report, JsonOpts);
            JsonFileSafety.AtomicWriteText(_cachePath, json);
        }
        catch (Exception ex)
        {
            AppLog.Ex("HardwareCapabilityEngine.SaveCache", ex);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Timer? t;
        lock (_gate)
        {
            t = _timer;
            _timer = null;
        }
        t?.Dispose();
    }
}

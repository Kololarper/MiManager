using Microsoft.UI.Dispatching;
using MiManager.Contracts;
using MiManager.Diagnostics;
using MiManager.Extensions;
using MiManager.Host;
using MiManager.Localization;
using MiManager.Services;
using MiManager.SystemIntegration;
using MiManager.WinUI.Helpers;
using MiManager.WinUI.Services;
using MiManager.Wmi;

namespace MiManager.WinUI.Views.QuickPanel;

/// <summary>
/// Owns Quick Settings state synchronization, coalesced hardware/audio commands,
/// ref-counted live telemetry subscription, and modular layout persistence.
/// </summary>
internal sealed class QuickPanelViewModel : IDisposable
{
    private readonly IHardwareBackend _backend;
    private readonly DeviceStateStore _store;
    private readonly UiPreferencesService _uiPrefs;
    private readonly DispatcherQueue _dispatcher;
    private readonly CoalescedAsyncWriter<int> _brightnessWriter;
    private readonly CoalescedAsyncWriter<int> _volumeWriter;

    private readonly object _refreshGate = new();
    private bool _refreshInFlight;
    private bool _refreshRequested;
    private IDisposable? _telemetrySub;
    private IDisposable? _volumeWatch;
    private System.Threading.Timer? _awakeTimer;
    private int _awakeTimerSeq;
    private int _telemetrySubSeq;
    private long _lastBrightnessWriteTick;
    private long _lastVolumeWriteTick;
    private volatile bool _isOpen;
    private volatile bool _editMode;
    private volatile bool _disposed;

    public event Action? StateChanged;
    public event Action? LiveStatsUpdated;

    public BackendSnapshot Snapshot => _store.Current;
    public UiPreferencesSnapshot Preferences => _uiPrefs.Current;

    public PerfMode? CurrentMode { get; private set; }
    public int AdapterWatts { get; private set; }
    public int? BatteryHealthPercent { get; private set; }
    public int? AwakeTimerMinutes { get; private set; }
    public DateTimeOffset? AwakeExpiresAt { get; private set; }
    public int? AwakeRemainingMinutes => AwakeExpiresAt is DateTimeOffset exp
        ? Math.Max(1, (int)Math.Ceiling((exp - DateTimeOffset.UtcNow).TotalMinutes))
        : null;
    public bool EnergySaverOn { get; private set; }
    public bool TouchpadAvailable { get; private set; }
    public bool TouchpadOn { get; private set; }
    public bool TouchscreenAvailable { get; private set; }
    public bool TouchscreenOn { get; private set; }
    public CleaningModeService Cleaning { get; }
    public QuickShareDetectionResult? QuickShareResult { get; private set; }
    public int? Brightness { get; private set; }
    public int? Volume { get; private set; }
    public bool Muted { get; private set; }
    public float PowerWatts { get; private set; } = float.NaN;
    public float CpuPercent { get; private set; } = float.NaN;
    public float RamPercent { get; private set; } = float.NaN;
    public float TempCelsius { get; private set; } = float.NaN;

    public QuickPanelViewModel(
        IHardwareBackend backend,
        DeviceStateStore store,
        UiPreferencesService uiPrefs,
        DispatcherQueue dispatcher)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _uiPrefs = uiPrefs ?? throw new ArgumentNullException(nameof(uiPrefs));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

        _brightnessWriter = new CoalescedAsyncWriter<int>(val =>
        {
            _ = _backend.ExecuteAsync(new SetUserBrightnessCommand(val));
        }, "QuickPanel.Brightness");
        _volumeWriter = new CoalescedAsyncWriter<int>(MasterAudioHelper.SetVolume, "QuickPanel.Volume");

        Cleaning = new CleaningModeService(
            _backend,
            _dispatcher,
            isTouchscreenAvailable: () => TouchscreenAvailable,
            isTouchscreenCurrentlyOn: () => TouchscreenOn);
        Cleaning.StateChanged += OnCleaningStateChanged;

        _store.Changed += OnStoreChanged;
        _uiPrefs.Changed += OnUiPrefsChanged;
        SyncLocalStateFromSnapshot(_store.Current);
    }

    public void SetSurfaceState(bool isOpen, bool editMode)
    {
        bool openChanged = _isOpen != isOpen;
        _isOpen = isOpen;
        _editMode = editMode;

        if (openChanged)
        {
            _backend.NotifyUiSurfaceState(new UiSurfaceState(QuickPanelOpen: isOpen));
            SyncVolumeWatcher(isOpen);
        }

        SyncLiveTelemetrySubscription();
    }

    private void SyncVolumeWatcher(bool isOpen)
    {
        if (!isOpen || _disposed)
        {
            _volumeWatch?.Dispose();
            _volumeWatch = null;
            return;
        }
        if (_volumeWatch is not null) return;
        _volumeWatch = MasterAudioHelper.WatchVolumeChanges((vol, muted) =>
        {
            _dispatcher.TryEnqueue(() =>
            {
                if (_disposed || !_isOpen) return;
                if (Environment.TickCount64 - Interlocked.Read(ref _lastVolumeWriteTick) < 350)
                    return;
                if (Volume == vol && Muted == muted) return;
                Volume = vol;
                Muted = muted;
                StateChanged?.Invoke();
            });
        });
    }

    public string ComputeLayoutKey(bool isDark)
    {
        var prefs = _uiPrefs.Current;
        var snap = _store.Current;
        var enabled = QuickSettingsModules.GetEnabledIds(prefs);
        var qsResult = QuickShareResult;
        var qsProv = qsResult?.ResolveActive(prefs.QuickShareProvider)?.Provider ?? QuickShareProvider.None;
        bool qsBoth = qsResult?.HasBoth == true;
        var modesKey = string.Join(",", snap.State.VisiblePerfModes.Select(m => (int)m));
        return $"{isDark}|{Loc.Current}|{TouchpadAvailable}|{TouchscreenAvailable}|{snap.Capabilities.HasAmbientLightSensor}|{Brightness.HasValue}|{Volume.HasValue}|{snap.Config.RefreshRateFeatureEnabled}|{snap.Config.OwlFeatureEnabled}|{prefs.QuickShareTileVisible}|{qsProv}|{qsBoth}|{modesKey}|{string.Join(",", enabled)}";
    }

    public List<string> GetEnabledModuleIds() => QuickSettingsModules.GetEnabledIds(_uiPrefs.Current);

    public void SaveEnabledModuleIds(List<string> enabledIds) =>
        QuickSettingsModules.SaveEnabledIds(_uiPrefs, enabledIds);

    public void ResetDefaultModules() => QuickSettingsModules.ResetDefaults(_uiPrefs);

    public bool TryCommitReorderDrop(string srcId, bool isAdd, ReorderHitDecision hit)
    {
        var enabledIds = GetEnabledModuleIds();
        if (!CanvasReorderEngine.TryApplyDrop(enabledIds, srcId, isAdd, hit, minRemainingCount: 1))
            return false;

        SaveEnabledModuleIds(enabledIds);
        return true;
    }

    public Task RefreshHardwareStateAsync()
    {
        lock (_refreshGate)
        {
            _refreshRequested = true;
            if (_refreshInFlight) return Task.CompletedTask;
            _refreshInFlight = true;
        }
        return DrainRefreshHardwareStateAsync();
    }

    public void SetBrightness(int value)
    {
        Brightness = value;
        Interlocked.Exchange(ref _lastBrightnessWriteTick, Environment.TickCount64);
        _brightnessWriter.Enqueue(value);
    }

    public void SetVolume(int value)
    {
        Volume = value;
        Muted = value == 0;
        Interlocked.Exchange(ref _lastVolumeWriteTick, Environment.TickCount64);
        _volumeWriter.Enqueue(value);
    }

    public void ToggleMute()
    {
        _ = Task.Run(MasterAudioHelper.ToggleMute).ContinueWith(t =>
        {
            if (t.IsCanceled || _disposed) return;
            if (t.IsFaulted)
            {
                if (t.Exception is not null) AppLog.Ex("QuickPanel.ToggleMute", t.Exception.GetBaseException());
                return;
            }
            if (t.Result is not bool muted) return;
            _dispatcher.TryEnqueue(() =>
            {
                if (_disposed) return;
                Muted = muted;
                StateChanged?.Invoke();
            });
        }, TaskScheduler.Default);
    }

    public void ToggleChargeCare() => _ = _backend.ExecuteAsync(new ToggleChargeCareCommand());

    public void ToggleTravelMode()
    {
        var cfg = _store.Current.Config;
        if (cfg.ChargeCareEnabled)
            _ = _backend.ExecuteAsync(new SetTravelModeCommand(!cfg.TravelModeEnabled));
    }

    public void ToggleEnergySaver()
    {
        EnergySaverOn = !EnergySaverOn;
        _ = _backend.ExecuteAsync(new SetEnergySaverCommand(EnergySaverOn));
    }

    public void ToggleAutoRefreshRate() =>
        _ = _backend.ExecuteAsync(new SetAutoRefreshRateCommand(!_store.Current.Config.AutoRefreshRateEnabled));

    public void ToggleHoldRefreshRate() =>
        _ = _backend.ExecuteAsync(new SetHoldRefreshRateCommand(!_store.Current.Config.HoldRefreshRate));

    public void ToggleAwake()
    {
        if (_store.Current.Config.AwakeActive)
            ClearAwakeTimer();
        _ = _backend.ExecuteAsync(new ToggleAwakeCommand());
    }

    public void SetAwakeTimerMinutes(int? minutes)
    {
        ClearAwakeTimer();
        if (minutes is int m && m > 0)
        {
            int seq = Volatile.Read(ref _awakeTimerSeq);
            AwakeTimerMinutes = m;
            AwakeExpiresAt = DateTimeOffset.UtcNow.AddMinutes(m);
            if (!_store.Current.Config.AwakeActive)
                _ = _backend.ExecuteAsync(new ToggleAwakeCommand());

            _awakeTimer = new System.Threading.Timer(_ =>
            {
                if (_disposed || Volatile.Read(ref _awakeTimerSeq) != seq) return;
                if (_store.Current.Config.AwakeActive)
                    _ = _backend.ExecuteAsync(new ToggleAwakeCommand());
                _dispatcher.TryEnqueue(() =>
                {
                    if (_disposed || Volatile.Read(ref _awakeTimerSeq) != seq) return;
                    ClearAwakeTimer();
                    StateChanged?.Invoke();
                });
            }, null, TimeSpan.FromMinutes(m), Timeout.InfiniteTimeSpan);
        }
        else if (!_store.Current.Config.AwakeActive)
        {
            _ = _backend.ExecuteAsync(new ToggleAwakeCommand());
        }
        StateChanged?.Invoke();
    }

    private void ClearAwakeTimer()
    {
        Interlocked.Increment(ref _awakeTimerSeq);
        AwakeTimerMinutes = null;
        AwakeExpiresAt = null;
        var timer = Interlocked.Exchange(ref _awakeTimer, null);
        timer?.Dispose();
    }

    public void SetTravelLimit(int percent) =>
        _ = _backend.ExecuteAsync(new SetTravelLimitCommand(percent));

    public void SetTravelOptions(bool? travelSound = null, bool? travelLockSound = null, bool? travelLockToast = null) =>
        _ = _backend.ExecuteAsync(new SetTravelOptionsCommand(
            TravelSound: travelSound,
            TravelLockSound: travelLockSound,
            TravelLockToast: travelLockToast));

    public void SetEnergySaverEcoSync(bool on) =>
        _ = _backend.ExecuteAsync(new SetEnergySaverEcoSyncCommand(on));

    public void SetWindowsPowerModeSync(bool on) =>
        _ = _backend.ExecuteAsync(new SetWindowsPowerModeSyncCommand(on));

    public void ToggleTouchpad() => _ = _backend.ExecuteAsync(new ToggleTouchpadCommand());
    public void ToggleTouchscreen() => _ = _backend.ExecuteAsync(new ToggleTouchscreenCommand());

    public void SetTouchpadEdgeSliders(bool on) =>
        _ = _backend.ExecuteAsync(new SetTouchpadEdgeSlidersCommand(Enabled: on));

    public void SetTouchpadDeadZone(bool? enabled = null, int? sizeMm = null) =>
        _ = _backend.ExecuteAsync(new SetTouchpadDeadZoneCommand(Enabled: enabled, SizeMm: sizeMm));

    public void SetTouchpadHaptics(HapticsVibration? vibration = null, int? pressure = null) =>
        _ = _backend.ExecuteAsync(new SetTouchpadHapticsCommand(Vibration: vibration, Pressure: pressure));

    public void ToggleAutoBrightness() =>
        _ = _backend.ExecuteAsync(new SetAutoBrightnessCommand(!_store.Current.Config.AutoBrightnessEnabled));

    public void SetAutoBrightnessLearning(bool on) =>
        _ = _backend.ExecuteAsync(new SetAutoBrightnessOptionsCommand(Learning: on));

    public void SetAutoBrightnessRevertMode(string? mode) =>
        _ = _backend.ExecuteAsync(new SetAutoBrightnessOptionsCommand(RevertMode: mode, UpdateRevertMode: true));

    public IDisposable SubscribeAmbientLux(string owner, Action<float> onLux) =>
        _backend.SubscribeAmbientLux(owner, onLux);

    public void ToggleTrayMetric() =>
        _ = _backend.ExecuteAsync(new SetTrayMetricPreferencesCommand(Enabled: !_store.Current.Config.TrayMetricEnabled));

    public void SetTrayMetricPreferences(bool? enabled = null, string? kind = null, int? periodSec = null) =>
        _ = _backend.ExecuteAsync(new SetTrayMetricPreferencesCommand(Enabled: enabled, Kind: kind, PeriodSec: periodSec));

    public void ToggleFiveFingerPinch() =>
        _ = _backend.ExecuteAsync(new SetFiveFingerPinchCommand(!_store.Current.Config.FiveFingerPinchScreenshot));

    public void SetPerfMode(PerfMode mode) => _ = _backend.ExecuteAsync(new SetPerfModeCommand(mode));
    public void SetCareLimit(int percent) => _ = _backend.ExecuteAsync(new SetCareLimitCommand(percent));
    public ValueTask<HardwareCommandResult> SetCareLimitWithResultAsync(int percent) =>
        _backend.ExecuteAsync(new SetCareLimitCommand(percent));
    public void SetRefreshRates(int acHz, int batteryHz) =>
        _ = _backend.ExecuteAsync(new SetRefreshRatesCommand(acHz, batteryHz));
    public void SetQuickShareProvider(string provider)
    {
        _uiPrefs.SetQuickShareProvider(provider);
        StateChanged?.Invoke();
    }

    public QuickShareProviderInfo? ResolveActiveQuickShare() =>
        (QuickShareResult ?? QuickShareHelper.Detect()).ResolveActive(_uiPrefs.Current.QuickShareProvider);

    public void LaunchQuickShareOrDownload()
    {
        var cur = ResolveActiveQuickShare();
        if (cur is not null)
            QuickShareHelper.Launch(cur);
        else
            DesktopLaunchService.OpenUrl(QuickShareHelper.OfficialDownloadUrl);
    }

    public void OpenQuickShareDownload() =>
        DesktopLaunchService.OpenUrl(QuickShareHelper.OfficialDownloadUrl);

    private void OnCleaningStateChanged()
    {
        if (_disposed) return;
        _dispatcher.TryEnqueue(() =>
        {
            if (!_disposed)
                StateChanged?.Invoke();
        });
    }

    private void OnStoreChanged(BackendSnapshot snap, SnapshotChangeFlags flags)
    {
        _ = flags;
        if (_disposed) return;
        SyncLocalStateFromSnapshot(snap);
        StateChanged?.Invoke();
    }

    private void OnUiPrefsChanged(UiPreferencesSnapshot _)
    {
        if (_disposed) return;
        _dispatcher.TryEnqueue(() =>
        {
            if (_disposed) return;
            SyncLiveTelemetrySubscription();
            StateChanged?.Invoke();
        });
    }

    private void SyncLocalStateFromSnapshot(BackendSnapshot snap)
    {
        var cfg = snap.Config;
        var st = snap.State;
        var caps = snap.Capabilities;
        CurrentMode = st.ActivePerfMode;
        AdapterWatts = st.AdapterWatts;
        EnergySaverOn = st.IsEnergySaverActive;
        TouchpadAvailable = cfg.TouchpadFeatureEnabled && caps.HasTouchpadToggle;
        TouchpadOn = st.IsTouchpadEnabled == true;
        TouchscreenAvailable = cfg.TouchscreenFeatureEnabled && caps.HasTouchscreenToggle;
        TouchscreenOn = st.IsTouchscreenEnabled == true;
        if (!cfg.AwakeActive && AwakeExpiresAt is not null)
            ClearAwakeTimer();
        if (st.ScreenBrightnessPercent is int bri &&
            Environment.TickCount64 - Interlocked.Read(ref _lastBrightnessWriteTick) >= 350)
        {
            Brightness = bri;
        }
    }

    private void SyncLiveTelemetrySubscription()
    {
        var enabled = QuickSettingsModules.GetEnabledIds(_uiPrefs.Current);
        bool shouldSubscribe = _isOpen && !_editMode && !_disposed &&
            (enabled.Contains("live_stats", StringComparer.OrdinalIgnoreCase)
             || enabled.Contains("battery_charger", StringComparer.OrdinalIgnoreCase));

        if (!shouldSubscribe)
        {
            if (_telemetrySub is not null)
            {
                Interlocked.Increment(ref _telemetrySubSeq);
                _telemetrySub.Dispose();
                _telemetrySub = null;
            }
            return;
        }

        if (_telemetrySub is not null)
            return;

        int subSeq = Interlocked.Increment(ref _telemetrySubSeq);
        _telemetrySub = _backend.SubscribeTelemetry(
            "QuickPanelWindow",
            TelemetryFields.QuickPanelStats,
            TimeSpan.FromMilliseconds(1500),
            snap =>
            {
                if (!_isOpen || _editMode || _disposed || Volatile.Read(ref _telemetrySubSeq) != subSeq)
                    return;

                _dispatcher.TryEnqueue(() =>
                {
                    if (!_isOpen || _editMode || _disposed || Volatile.Read(ref _telemetrySubSeq) != subSeq)
                        return;

                    PowerWatts = snap.BatteryWatts;
                    CpuPercent = snap.CpuPercent;
                    RamPercent = snap.RamPercent;
                    TempCelsius = snap.TempCelsius;
                    LiveStatsUpdated?.Invoke();
                });
            });
    }

    private async Task DrainRefreshHardwareStateAsync()
    {
        try
        {
            while (!_disposed)
            {
                lock (_refreshGate)
                {
                    if (!_refreshRequested || _disposed)
                    {
                        _refreshInFlight = false;
                        return;
                    }
                    _refreshRequested = false;
                }

                var snap = await Task.Run(async () =>
                {
                    try { await _backend.ExecuteAsync(new RefreshHardwareStateCommand(SyncCareFromFirmware: true)).ConfigureAwait(false); } catch { /* ignore */ }
                    var cur = _backend.CurrentSnapshot;
                    var mode = cur.State.ActivePerfMode;
                    int watts = cur.State.AdapterWatts;
                    bool esOn = cur.State.IsEnergySaverActive;
                    bool tpAvail = cur.Config.TouchpadFeatureEnabled && cur.Capabilities.HasTouchpadToggle;
                    bool tpOn = tpAvail && cur.State.IsTouchpadEnabled == true;
                    bool tsAvail = cur.Config.TouchscreenFeatureEnabled && cur.Capabilities.HasTouchscreenToggle;
                    bool tsOn = tsAvail && cur.State.IsTouchscreenEnabled == true;
                    var quickShare = QuickShareHelper.Detect();

                    int? bri = cur.State.ScreenBrightnessPercent;
                    var (vol, muted) = MasterAudioHelper.Read();

                    var enabledIds = QuickSettingsModules.GetEnabledIds(_uiPrefs.Current);
                    bool readLiveStats = _isOpen && !_editMode && !_disposed &&
                        (enabledIds.Contains("live_stats", StringComparer.OrdinalIgnoreCase)
                         || enabledIds.Contains("battery_charger", StringComparer.OrdinalIgnoreCase));
                    bool readBatteryHealth = enabledIds.Contains("battery_charger", StringComparer.OrdinalIgnoreCase);
                    int? healthPct = BatteryHealthPercent;
                    if (readBatteryHealth && !healthPct.HasValue)
                    {
                        try
                        {
                            var bat = await _backend.GetBatteryHealthAsync().ConfigureAwait(false);
                            healthPct = bat.HealthPercent;
                        }
                        catch { /* best effort */ }
                    }
                    float pW = float.NaN, cPct = float.NaN, rPct = float.NaN, tC = float.NaN;
                    if (readLiveStats)
                    {
                        var latest = _backend.LatestTelemetrySample;
                        pW = latest.BatteryWatts;
                        cPct = latest.CpuPercent;
                        rPct = latest.RamPercent;
                        tC = latest.TempCelsius;
                    }

                    return (mode, watts, esOn, tpAvail, tpOn, tsAvail, tsOn, quickShare, bri, vol, muted, readLiveStats, pW, cPct, rPct, tC, healthPct);
                }).ConfigureAwait(false);

                var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!_dispatcher.TryEnqueue(() =>
                {
                    try
                    {
                        if (_disposed) return;

                        CurrentMode = snap.mode;
                        AdapterWatts = snap.watts;
                        if (snap.healthPct.HasValue)
                            BatteryHealthPercent = snap.healthPct;
                        EnergySaverOn = snap.esOn;
                        TouchpadAvailable = snap.tpAvail;
                        TouchpadOn = snap.tpOn;
                        TouchscreenAvailable = snap.tsAvail;
                        TouchscreenOn = snap.tsOn;
                        QuickShareResult = snap.quickShare;
                        if (snap.bri is int freshBri &&
                            Environment.TickCount64 - Interlocked.Read(ref _lastBrightnessWriteTick) >= 350)
                        {
                            Brightness = freshBri;
                        }
                        if (snap.vol is int freshVol &&
                            Environment.TickCount64 - Interlocked.Read(ref _lastVolumeWriteTick) >= 350)
                        {
                            Volume = freshVol;
                            Muted = snap.muted;
                        }
                        if (snap.readLiveStats && _isOpen && !_editMode)
                        {
                            PowerWatts = snap.pW;
                            CpuPercent = snap.cPct;
                            RamPercent = snap.rPct;
                            TempCelsius = snap.tC;
                        }

                        StateChanged?.Invoke();
                    }
                    finally
                    {
                        tcs.TrySetResult();
                    }
                }))
                {
                    tcs.TrySetResult();
                }
                await tcs.Task.ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            AppLog.Ex("QuickPanel.RefreshHardwareState", ex);
        }
        finally
        {
            lock (_refreshGate) { _refreshInFlight = false; }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _isOpen = false;
        _editMode = false;
        _backend.NotifyUiSurfaceState(new UiSurfaceState(QuickPanelOpen: false));
        _store.Changed -= OnStoreChanged;
        _uiPrefs.Changed -= OnUiPrefsChanged;
        Cleaning.StateChanged -= OnCleaningStateChanged;
        Cleaning.Dispose();
        _volumeWatch?.Dispose();
        _volumeWatch = null;
        ClearAwakeTimer();
        Interlocked.Increment(ref _telemetrySubSeq);
        _telemetrySub?.Dispose();
        _telemetrySub = null;
        _brightnessWriter.Dispose();
        _volumeWriter.Dispose();
    }
}

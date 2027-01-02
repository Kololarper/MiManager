using System.Collections.Immutable;
using System.Threading.Channels;
using Microsoft.Win32;
using MiManager.Config;
using MiManager.Contracts;
using MiManager.Diagnostics;
using MiManager.Extensions;
using MiManager.Host;
using MiManager.SystemIntegration;
using MiManager.Ui;
using MiManager.Wmi;

namespace MiManager.Backend;

/// <summary>
/// In-process implementation of <see cref="IHardwareBackend"/> wrapping <see cref="MiManagerHost"/>,
/// <see cref="UnifiedTelemetryHub"/>, and <see cref="BackendFeatureStore"/> behind an IPC-ready
/// serialized FIFO command actor and immutable snapshot stream.
/// </summary>
internal sealed class InProcessHardwareBackend : IHardwareBackend
{
    private readonly record struct PendingCommand(
        HardwareCommand Command,
        TaskCompletionSource<HardwareCommandResult> Completion,
        CancellationToken CancellationToken);

    private readonly MiManagerHost _host;
    private readonly BackendShellBridge _bridge;
    private readonly BackendFeatureStore _featureStore;
    private readonly Channel<PendingCommand> _commandChannel;
    private readonly Task _commandWorker;
    private readonly CoalescedAsyncWriter<int> _brightnessWriter;
    private readonly Action<int> _setUserBrightnessAction;
    private readonly Func<int?> _getBrightnessAction;

    private readonly object _luxLock = new();
    private readonly Dictionary<long, Action<float>> _luxSubscribers = new();
    private long _nextLuxSubId;
    private IDisposable? _alsLease;
    private Timer? _luxTimer;
    private float _lastLux = float.NaN;

    private readonly object _oemCacheLock = new();
    private readonly Dictionary<string, OemServiceSnapshot> _oemCache = new(StringComparer.OrdinalIgnoreCase);

    private readonly object _snapshotLock = new();
    private BackendSnapshot _snapshot = BackendSnapshot.Empty;
    private CapabilitiesSnapshot? _cachedCaps;
    private bool _cachedAdaptiveBrightness;
    private bool _cachedStartMenuShortcut;
    private HardwareCapabilityEngine? _capabilityEngine;
    private long _revision;
    private long _eventSeq;

    private int? _cachedBrightness;
    private int _cachedAdapterWatts;
    private bool _cachedEnergySaverOn;
    private bool? _cachedTouchpadOn;
    private bool? _cachedTouchscreenOn;
    private bool _cachedAutoStartOn;
    private bool _cachedAutoStartHardwareOnly;
    private string _cachedPanelId = "";
    private bool _cachedHasPanel3DLut;
    private string _cachedActivePanelProfile = "native";
    private Timer? _powerPollTimer;
    private bool _lastPowerOnline;
    private int _lastPowerBattPct = -1;
    private int _adapterWattsRefreshSeq;
    private volatile bool _disposed;

    public BackendSnapshot CurrentSnapshot => Volatile.Read(ref _snapshot);

    public TelemetrySample LatestTelemetrySample => TelemetrySample.From(_host.TelemetryHub.LatestSnapshot);

    public event Action<BackendEvent>? EventReceived;

    internal MiManagerHost InnerHost => _host;

    public InProcessHardwareBackend(
        UiPreferencesService uiPreferences,
        BackendFeatureStore? featureStore = null,
        string? configDir = null,
        string? recoveryJournalPath = null,
        IMifsClient? mifsOverride = null,
        IPowerEvents? powerEventsOverride = null,
        IDisplayEvents? displayEventsOverride = null,
        Action<int>? setUserBrightnessOverride = null,
        Func<int?>? getBrightnessOverride = null,
        bool deferInitialCaps = false)
    {
        _featureStore = featureStore ?? new BackendFeatureStore();
        _featureStore.ImportFromLegacyForkConfigIfNeeded(uiPreferences.Config);

        _bridge = new BackendShellBridge(
            NextEventSeq,
            Emit,
            flags => PublishSnapshot(flags));

        _host = MiManagerHost.Create(
            _bridge,
            uiPreferences,
            _featureStore,
            launchCommandOverride: cmd => Emit(new ShellActionRequestedEvent(
                NextEventSeq(), ShellActionKind.LaunchCustomCommand, CommandText: cmd)),
            toastEmitter: (dur, title, msg, sev, action, url) => Emit(new ToastRequestedEvent(
                NextEventSeq(), dur, title, msg, sev, action, url)),
            runUpdateChecks: false,
            configDir: configDir,
            recoveryJournalPath: recoveryJournalPath,
            mifsOverride: mifsOverride,
            powerEventsOverride: powerEventsOverride,
            displayEventsOverride: displayEventsOverride);

        _setUserBrightnessAction = setUserBrightnessOverride ?? Brightness.SetAsUser;
        _getBrightnessAction = getBrightnessOverride ?? Brightness.Get;

        _brightnessWriter = new CoalescedAsyncWriter<int>(level =>
        {
            int clamped = Math.Clamp(level, 0, 100);
            _setUserBrightnessAction(clamped);
            _cachedBrightness = clamped;
            _host.DeviceState.UpdateBrightness(clamped);
            PublishSnapshot(SnapshotChangeFlags.State);
        }, "InProcessBackend.Brightness");

        _host.StateInvalidated += OnHostStateInvalidated;
        _host.ExternalBrightnessObserved += OnExternalBrightnessObserved;
        _host.ExternalTouchpadStateObserved += OnTouchpadToggled;
        _host.ExternalTouchscreenStateObserved += OnTouchscreenToggled;
        _host.EnergySaverSync.EnergySaverChanged += OnEnergySaverChanged;
        _host.DisplayEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _host.PowerEvents.PowerModeChanged += OnPowerModeChanged;

        var initialPower = PowerStatus.Read();
        _lastPowerOnline = PowerLine.IsOnline(initialPower.LineStatus);
        _lastPowerBattPct = initialPower.BatteryPercent ?? -1;

        _cachedEnergySaverOn = _host.EnergySaverSync.CachedEnergySaverOn;
        _cachedAutoStartOn = _host.Controller.AutoStartEnabled;
        _cachedAutoStartHardwareOnly = _host.FeatureStore.AutoStartHardwareOnly;
        _cachedActivePanelProfile = _host.FeatureStore.ActivePanelProfile;
        _snapshot = BuildSnapshot(
            Interlocked.Increment(ref _revision),
            deferInitialCaps ? SnapshotChangeFlags.State | SnapshotChangeFlags.Config : SnapshotChangeFlags.All);

        _powerPollTimer = new Timer(_ => PollPowerStatus(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));

        _commandChannel = Channel.CreateUnbounded<PendingCommand>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
        _commandWorker = Task.Run(RunCommandLoopAsync);
    }

    public Task StartAsync(CancellationToken ct = default)
    {
        if (_disposed) return Task.CompletedTask;
        _host.Start();
        PublishSnapshot(SnapshotChangeFlags.State | SnapshotChangeFlags.Config);

        // 1. Fast hardware hydration (no schtasks.exe subprocess blocking!)
        _ = Task.Run(async () =>
        {
            try
            {
                await RefreshLiveStateCoreAsync(
                    syncCareFromFirmware: false,
                    includeAutoStart: false,
                    skipPerfModeIfKnown: true).ConfigureAwait(false);
            }
            catch (Exception ex) { Log.Ex("InProcessBackend.InitialRefresh", ex); }
        }, ct);

        // 2. Capability engine in parallel (loads disk cache instantly when valid)
        _ = Task.Run(() =>
        {
            try
            {
                if (_disposed || _capabilityEngine is not null) return;
                var engine = new HardwareCapabilityEngine(
                    () => $"{SystemInfo.Current.Board}|{SystemInfo.Current.Bios}",
                    ProbeCapabilitiesReport);
                bool changedFired = false;
                engine.Changed += _ =>
                {
                    changedFired = true;
                    PublishSnapshot(SnapshotChangeFlags.Capabilities);
                };

                bool attached;
                lock (_snapshotLock)
                {
                    if (_disposed || _capabilityEngine is not null)
                        attached = false;
                    else
                    {
                        _capabilityEngine = engine;
                        attached = true;
                    }
                }

                if (!attached)
                {
                    engine.Dispose();
                }
                else
                {
                    engine.InitializeAndStart();
                    if (!_disposed && !changedFired)
                        PublishSnapshot(SnapshotChangeFlags.Capabilities);
                }
            }
            catch (Exception ex) { Log.Ex("InProcessBackend.CapabilityInit", ex); }
        }, ct);

        // 3. Slow subprocess checks (AutoStart / StartMenu) isolated off the critical path
        _ = Task.Run(() =>
        {
            try
            {
                if (_disposed) return;
                var autoState = MiManagerAutoStart.ReadState();
                bool startMenu = AppController.StartMenuEnabled;
                bool changed = autoState.Enabled != _cachedAutoStartOn
                    || autoState.HardwareOnly != _cachedAutoStartHardwareOnly
                    || startMenu != _cachedStartMenuShortcut;
                _cachedAutoStartOn = autoState.Enabled;
                _cachedAutoStartHardwareOnly = autoState.HardwareOnly;
                _cachedStartMenuShortcut = startMenu;
                _host.DeviceState.UpdateAutoStart(autoState.Enabled);
                _cachedPanelId = PanelProfileEngine.ReadInternalPanelId();
                _cachedHasPanel3DLut = PanelProfileEngine.IsIgclAvailable();
                if (_cachedHasPanel3DLut && !string.Equals(_cachedActivePanelProfile, PanelProfileEngine.NativeId, StringComparison.OrdinalIgnoreCase))
                    _ = PanelProfileEngine.ApplyProfile(_cachedActivePanelProfile);
                if (!_disposed)
                    PublishSnapshot(SnapshotChangeFlags.Capabilities | SnapshotChangeFlags.State);
            }
            catch (Exception ex) { Log.Ex("InProcessBackend.StartupTasksCheck", ex); }
        }, ct);

        // 4. Re-publish capabilities/state once async ALS & TouchpadHaptics probes settle (no upstream callback)
        _ = Task.Run(async () =>
        {
            bool hadAls = _host.Controller.AlsAvailable;
            bool hadHaptics = _host.Controller.TouchpadHaptics is not null;
            foreach (int delayMs in new[] { 450, 900, 1800 })
            {
                if (_disposed || (hadAls && hadHaptics)) break;
                try { await Task.Delay(delayMs, ct).ConfigureAwait(false); } catch { break; }
                if (_disposed) break;

                bool nowAls = _host.Controller.AlsAvailable;
                bool nowHaptics = _host.Controller.TouchpadHaptics is not null;
                if (nowAls != hadAls || nowHaptics != hadHaptics)
                {
                    hadAls = nowAls;
                    hadHaptics = nowHaptics;
                    PublishSnapshot(SnapshotChangeFlags.Capabilities | SnapshotChangeFlags.State);
                    if (_capabilityEngine is { } eng)
                        _ = Task.Run(() => eng.RefreshNow());
                }
            }
        }, ct);

        return Task.CompletedTask;
    }

    public void AttachWake(InstanceWake wake, bool showNow) =>
        _host.RefreshWakeAttach(wake, showNow);

    public ValueTask<HardwareCommandResult> ExecuteAsync(HardwareCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (_disposed)
            return ValueTask.FromResult(HardwareCommandResult.Fail(HardwareErrorCode.BackendDisposed, CurrentSnapshot.Revision));

        if (command is SetUserBrightnessCommand briCmd)
        {
            int clamped = Math.Clamp(briCmd.Percent, 0, 100);
            _cachedBrightness = clamped;
            _brightnessWriter.Enqueue(clamped);
            return ValueTask.FromResult(HardwareCommandResult.Ok(CurrentSnapshot.Revision));
        }

        var tcs = new TaskCompletionSource<HardwareCommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_commandChannel.Writer.TryWrite(new PendingCommand(command, tcs, ct)))
            return ValueTask.FromResult(HardwareCommandResult.Fail(HardwareErrorCode.BackendDisposed, CurrentSnapshot.Revision));

        return new ValueTask<HardwareCommandResult>(tcs.Task);
    }

    public IDisposable SubscribeTelemetry(
        string consumerName,
        TelemetryFields fields,
        TimeSpan interval,
        Action<TelemetrySample> onSample)
    {
        ArgumentNullException.ThrowIfNull(onSample);
        if (_disposed || fields == TelemetryFields.None)
            return NoopDisposable.Instance;

        int intervalMs = (int)Math.Clamp(Math.Round(interval.TotalMilliseconds), 250, 60_000);
        return _host.TelemetryHub.Subscribe(consumerName, fields, intervalMs, snap =>
            onSample(TelemetrySample.From(snap)));
    }

    public async ValueTask<TelemetrySample> ReadTelemetryOnDemandAsync(
        TelemetryFields fields,
        CancellationToken ct = default)
    {
        if (_disposed) return TelemetrySample.Empty;
        if (fields == TelemetryFields.None)
            return LatestTelemetrySample;

        var snap = await Task.Run(() => _host.TelemetryHub.ReadOnDemand(fields), ct).ConfigureAwait(false);
        return TelemetrySample.From(snap);
    }

    public IDisposable SubscribeAmbientLux(string consumerName, Action<float> onLuxChanged)
    {
        _ = consumerName;
        ArgumentNullException.ThrowIfNull(onLuxChanged);
        if (_disposed) return NoopDisposable.Instance;

        long id;
        float initialLux;
        lock (_luxLock)
        {
            id = ++_nextLuxSubId;
            _luxSubscribers[id] = onLuxChanged;
            if (_luxSubscribers.Count == 1)
            {
                _alsLease = _host.Controller.WatchLux();
                _lastLux = _host.Controller.CurrentLux;
                _luxTimer = new Timer(_ => PollAmbientLux(), null, 500, 500);
            }
            initialLux = _lastLux;
        }

        try { onLuxChanged(initialLux); } catch { /* ignore */ }

        return new LuxSubscription(this, id);
    }

    private void UnsubscribeAmbientLux(long id)
    {
        IDisposable? leaseToDispose = null;
        Timer? timerToDispose = null;
        lock (_luxLock)
        {
            _luxSubscribers.Remove(id);
            if (_luxSubscribers.Count == 0)
            {
                leaseToDispose = _alsLease;
                _alsLease = null;
                timerToDispose = _luxTimer;
                _luxTimer = null;
            }
        }
        timerToDispose?.Dispose();
        leaseToDispose?.Dispose();
    }

    private void PollAmbientLux()
    {
        if (_disposed) return;
        float current = _host.Controller.CurrentLux;
        Action<float>[] targets;
        lock (_luxLock)
        {
            if (_luxSubscribers.Count == 0) return;
            bool changed = (float.IsNaN(current) != float.IsNaN(_lastLux)) ||
                           (!float.IsNaN(current) && MathF.Abs(current - _lastLux) >= 0.05f);
            if (!changed) return;
            _lastLux = current;
            targets = [.. _luxSubscribers.Values];
        }

        foreach (var cb in targets)
        {
            try { cb(current); } catch (Exception ex) { Log.Ex("InProcessBackend.LuxCallback", ex); }
        }
    }

    public async ValueTask<BatteryHealthSnapshot> GetBatteryHealthAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        _ = forceRefresh;
        if (_disposed) return new BatteryHealthSnapshot(null, null, 0, 0);
        var r = await Task.Run(_host.BatteryReportCached, ct).ConfigureAwait(false);
        return new BatteryHealthSnapshot(r.HealthPercent, r.Cycles, r.DesignWh, r.FullWh);
    }

    public async ValueTask<IReadOnlyList<ThermalDomainSnapshot>> GetThermalDomainsAsync(CancellationToken ct = default)
    {
        if (_disposed) return [];
        return await Task.Run<IReadOnlyList<ThermalDomainSnapshot>>(() =>
        {
            IReadOnlyList<DptfDomain>? domains = null;
            try
            {
                using var dptf = new DptfTemperature();
                domains = dptf.ReadDomains();
            }
            catch (Exception ex) { Log.Ex("InProcessBackend.GetThermalDomains", ex); }

            domains ??= DptfTemperature.LastDomains;
            return [.. domains.Select(d => new ThermalDomainSnapshot(d.Index, d.Celsius, DptfDomains.Plausible(d.Celsius)))];
        }, ct).ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyDictionary<string, string>> ReadFirmwareVersionsAsync(CancellationToken ct = default)
    {
        if (_disposed) return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return await Task.Run<IReadOnlyDictionary<string, string>>(() =>
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (_host.ReadFirmwareVersion(OemProtocol.TouchpadFirmware) is { } tp)
                    map[OemProtocol.TouchpadFirmware] = tp;
            }
            catch (Exception ex) { Log.Ex("InProcessBackend.ReadFirmware.TP", ex); }

            try
            {
                if (_host.ReadFirmwareVersion(OemProtocol.PanelFirmware) is { } panel)
                    map[OemProtocol.PanelFirmware] = panel;
            }
            catch (Exception ex) { Log.Ex("InProcessBackend.ReadFirmware.Panel", ex); }

            return map;
        }, ct).ConfigureAwait(false);
    }

    public async ValueTask<OemServiceSnapshot> GetOemServiceAsync(string serviceName, CancellationToken ct = default)
    {
        if (_disposed || string.IsNullOrWhiteSpace(serviceName))
            return new OemServiceSnapshot(serviceName, OemServiceState.Unknown, OemStartType.Unknown, null, null);

        var snap = await Task.Run(() =>
        {
            var view = _host.Controller.GetOemServiceView(serviceName);
            return new OemServiceSnapshot(serviceName, view.Info.State, view.Info.StartType, view.Pending, view.Error);
        }, ct).ConfigureAwait(false);

        lock (_oemCacheLock) _oemCache[serviceName] = snap;
        PublishSnapshot(SnapshotChangeFlags.State);
        return snap;
    }

    public void NotifyUiSurfaceState(UiSurfaceState surfaceState) =>
        _bridge.UpdateSurfaceState(surfaceState);

    private async Task RunCommandLoopAsync()
    {
        try
        {
            await foreach (var item in _commandChannel.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (item.CancellationToken.IsCancellationRequested)
                {
                    item.Completion.TrySetResult(HardwareCommandResult.Fail(HardwareErrorCode.TimedOut, CurrentSnapshot.Revision));
                    continue;
                }

                try
                {
                    var sw = DiagnosticLogBuffer.Shared.VerboseEnabled ? System.Diagnostics.Stopwatch.StartNew() : null;
                    var result = await ExecuteCommandCoreAsync(item.Command).ConfigureAwait(false);
                    if (!result.Succeeded)
                        DiagnosticLogBuffer.Shared.Record("Hardware", item.Command.GetType().Name, "Failed", result.ErrorDetail ?? result.ErrorCode.ToString());
                    else if (sw is not null)
                        DiagnosticLogBuffer.Shared.Record("Hardware", $"{item.Command.GetType().Name} ({sw.ElapsedMilliseconds} ms)", "OK");
                    item.Completion.TrySetResult(result);
                }
                catch (Exception ex)
                {
                    Log.Ex($"InProcessBackend.Command({item.Command.GetType().Name})", ex);
                    DiagnosticLogBuffer.Shared.Record("Hardware", item.Command.GetType().Name, "Failed", ex.Message);
                    item.Completion.TrySetResult(HardwareCommandResult.Fail(
                        HardwareErrorCode.UnexpectedError, CurrentSnapshot.Revision, ex.Message));
                }
            }
        }
        catch (Exception ex)
        {
            Log.Ex("InProcessBackend.CommandLoop", ex);
        }
    }

    private async Task<HardwareCommandResult> ExecuteCommandCoreAsync(HardwareCommand command)
    {
        if (_disposed)
            return HardwareCommandResult.Fail(HardwareErrorCode.BackendDisposed, CurrentSnapshot.Revision);

        var cfg = _host.Config;
        var ctrl = _host.Controller;
        var flags = SnapshotChangeFlags.None;

        switch (command)
        {
            case SetPerfModeCommand c:
                // Only update DeviceState inside _controller.ModeSet when firmware accepts the mode.
                ctrl.SetMode(c.Mode);
                flags = SnapshotChangeFlags.State;
                break;

            case CyclePerfModeCommand:
                ctrl.CycleMode();
                flags = SnapshotChangeFlags.State;
                break;

            case SetChargeCareCommand c:
                if (cfg.ChargeCare != c.Enabled)
                    ctrl.ToggleCharge();
                flags = SnapshotChangeFlags.Config | SnapshotChangeFlags.State;
                break;

            case ToggleChargeCareCommand:
                ctrl.ToggleCharge();
                flags = SnapshotChangeFlags.Config | SnapshotChangeFlags.State;
                break;

            case SetCareLimitCommand c:
                ctrl.SetCareLimit(c.Percent);
                flags = SnapshotChangeFlags.Config;
                break;

            case SetTravelModeCommand c:
                if (cfg.ChargeCare)
                    ctrl.SetTravel(c.Enabled);
                flags = SnapshotChangeFlags.Config | SnapshotChangeFlags.State;
                break;

            case SetTravelLimitCommand c:
                ctrl.SetTravelLimit(c.Percent);
                flags = SnapshotChangeFlags.Config;
                break;

            case SetTravelOptionsCommand c:
                if (c.TravelSound is bool ts) cfg.TravelSound = ts;
                if (c.UpdateTravelSoundFile) cfg.TravelSoundFile = string.IsNullOrWhiteSpace(c.TravelSoundFile) ? null : c.TravelSoundFile.Trim();
                if (c.TravelLockSound is bool tls) cfg.TravelLockSound = tls;
                if (c.TravelLockToast is bool tlt) cfg.TravelLockToast = tlt;
                cfg.Save();
                flags = SnapshotChangeFlags.Config;
                break;

            case SetSoftChargeOptionsCommand c:
                if (c.Enabled is bool scOn) cfg.SoftChargeAlert = scOn;
                if (c.LimitPercent is int scLim) cfg.SoftChargeLimitPercent = Math.Clamp(scLim, 50, 95);
                if (c.AlertSound is bool scSnd) cfg.SoftChargeAlertSound = scSnd;
                cfg.Save();
                _host.RearmChargeLimit();
                flags = SnapshotChangeFlags.Config;
                break;

            case SetChargerOsdOptionsCommand c:
                if (c.ShowWattsOsd is bool cw) cfg.ChargerWattsOsd = cw;
                if (c.WeakChargerWatts is int ww) cfg.WeakChargerWatts = Math.Max(0, ww);
                cfg.Save();
                flags = SnapshotChangeFlags.Config;
                break;

            case SetEnergySaverCommand c:
                _cachedEnergySaverOn = c.Enabled;
                _host.EnergySaverSync.SetEnergySaver(c.Enabled);
                flags = SnapshotChangeFlags.State;
                break;

            case SetEnergySaverEcoSyncCommand c:
                _featureStore.SetEnergySaverEcoSync(c.Enabled);
                _host.EnergySaverSync.OnSyncSettingChanged(c.Enabled);
                flags = SnapshotChangeFlags.Config;
                break;

            case SetModeVisibilityCommand c:
                ctrl.SetModeVisible(c.Mode, c.Visible, c.ForAc);
                flags = SnapshotChangeFlags.Config | SnapshotChangeFlags.State;
                break;

            case SetStartStrategyCommand c:
                ctrl.SetStartStrategy(c.Strategy);
                flags = SnapshotChangeFlags.Config;
                break;

            case SetProfileModeCommand c:
                ctrl.SetProfileMode(c.ForAc, c.Mode);
                flags = SnapshotChangeFlags.Config | SnapshotChangeFlags.State;
                break;

            case SetWindowsPowerModeSyncCommand c:
                ctrl.SetPowerModeSync(c.Enabled);
                flags = SnapshotChangeFlags.Config;
                break;

            case SetTemperatureDomainCommand c:
                cfg.TemperatureDomain = c.DomainIndex;
                cfg.Save();
                flags = SnapshotChangeFlags.Config;
                break;

            case SetBrightnessCapCommand c:
                if (c.AcCap is not null || c.BatteryCap is not null)
                    ctrl.SetBrightnessCaps(c.AcCap ?? cfg.BrightnessCapAc, c.BatteryCap ?? cfg.BrightnessCapBattery);
                if (c.Enabled is bool capOn)
                    ctrl.SetBrightnessCap(capOn);
                flags = SnapshotChangeFlags.Config;
                break;

            case SetRememberBrightnessCommand c:
                ctrl.SetRememberBrightness(c.Enabled);
                flags = SnapshotChangeFlags.Config;
                break;

            case SetAutoBrightnessCommand c:
                ctrl.SetAutoBrightness(c.Enabled);
                flags = SnapshotChangeFlags.Config;
                break;

            case SetAutoBrightnessOptionsCommand c:
                if (c.Learning is bool learn) ctrl.SetAutoBrightnessLearning(learn);
                if (c.UpdateRevertMode) ctrl.SetAutoBrightnessRevert(c.RevertMode);
                if (c.MedianSec is int med) ctrl.SetBrightnessMedianSec(med);
                flags = SnapshotChangeFlags.Config;
                break;

            case SetBrightnessCurveCommand c:
                ctrl.SetBrightnessCurve(c.ForAc, [.. c.Points.Select(p => p.ToModel())]);
                flags = SnapshotChangeFlags.Config;
                break;

            case ResetBrightnessCurveCommand:
                ctrl.ResetBrightnessCurve();
                flags = SnapshotChangeFlags.Config;
                break;

            case SetRefreshRateFeatureCommand c:
                ctrl.ToggleRefreshRateFeature(c.Enabled);
                flags = SnapshotChangeFlags.Config;
                break;

            case SetAutoRefreshRateCommand c:
                ctrl.ToggleAutoHz(c.Enabled);
                flags = SnapshotChangeFlags.Config;
                break;

            case SetHoldRefreshRateCommand c:
                ctrl.SetHoldRefreshRate(c.Enabled);
                flags = SnapshotChangeFlags.Config;
                break;

            case SetRefreshRatesCommand c:
                ctrl.SetRefreshRates(c.AcHz, c.BatteryHz);
                flags = SnapshotChangeFlags.Config;
                break;

            case SetCycleRefreshRateCommand c:
                ctrl.SetCycleRate(c.Hz, c.Included);
                flags = SnapshotChangeFlags.Config;
                break;

            case ToggleTouchpadCommand:
                ctrl.ToggleTouchpad();
                flags = SnapshotChangeFlags.State;
                break;

            case SetTouchpadFeatureCommand c:
                if (c.Enabled is bool tpFeat) cfg.TouchpadFeature = tpFeat;
                if (c.KeepOff is bool tpKeep) cfg.TouchpadKeepOff = tpKeep;
                cfg.Save();
                flags = SnapshotChangeFlags.Config;
                break;

            case ToggleTouchscreenCommand:
                ctrl.ToggleTouchscreen();
                flags = SnapshotChangeFlags.State;
                break;

            case SetTouchscreenFeatureCommand c:
                if (c.Enabled is bool tsFeat) cfg.TouchscreenFeature = tsFeat;
                if (c.KeepOff is bool tsKeep) cfg.TouchscreenKeepOff = tsKeep;
                cfg.Save();
                flags = SnapshotChangeFlags.Config;
                break;

            case ToggleAwakeCommand:
                ctrl.ToggleAwake();
                flags = SnapshotChangeFlags.Config | SnapshotChangeFlags.State;
                break;

            case SetOwlFeatureCommand c:
                ctrl.ToggleOwlFeature(c.Enabled);
                flags = SnapshotChangeFlags.Config;
                break;

            case SetFiveFingerPinchCommand c:
                _featureStore.SetFiveFingerPinchScreenshot(c.Enabled);
                _host.TouchpadPinch.Apply();
                flags = SnapshotChangeFlags.Config;
                break;

            case SetTouchpadDeadZoneCommand c:
                if (c.SizeMm is int dzMm) ctrl.SetTouchpadDeadZoneMm(dzMm);
                if (c.Enabled is bool dzOn) ctrl.SetTouchpadDeadZone(dzOn);
                flags = SnapshotChangeFlags.Config;
                break;

            case SetTouchpadEdgeSlidersCommand c:
                bool modChanged = false;
                string prevMod = _featureStore.TouchpadEdgeSliderModifier;
                if (c.Modifier is not null)
                {
                    _featureStore.SetTouchpadEdgeSliderModifier(c.Modifier);
                    modChanged = !string.Equals(prevMod, _featureStore.TouchpadEdgeSliderModifier, StringComparison.OrdinalIgnoreCase);
                    Log.Write($"SetTouchpadEdgeSliders: modifier {prevMod} -> {_featureStore.TouchpadEdgeSliderModifier} (changed={modChanged})");
                }

                bool modifierMode = ModifierEdgeSliderController.IsModifierActive(_featureStore.TouchpadEdgeSliderModifier);
                if (modifierMode)
                {
                    // Update cfg directly in modifier mode so upstream AppController never spawns
                    // Task.Run(_edges.Apply) in the background and re-attaches un-gated sliders or SuperCurtains.
                    bool dirty = false;
                    if (c.WidthMm is int ew) { cfg.TouchpadEdgeWidthMm = TouchpadEdgeSliders.NormalizeWidthMm(ew); dirty = true; }
                    if (c.SwipesPerRange is int es) { cfg.TouchpadEdgeSwipesPerRange = EdgeSlideScale.Normalize(es); dirty = true; }
                    if (c.Swap is bool swap) { cfg.TouchpadEdgeSwap = swap; dirty = true; }
                    if (c.ShowLevelOsd is bool lvlOsd) { cfg.TouchpadEdgeLevelOsd = lvlOsd; dirty = true; }
                    if (c.EdgeHaptics is bool eh) { cfg.TouchpadEdgeHaptics = eh; dirty = true; }
                    if (c.EdgeHapticsMs is int ehMs) { cfg.TouchpadEdgeHapticsMs = Math.Clamp(ehMs, 50, 500); dirty = true; }
                    if (c.Enabled is bool esOn) { cfg.TouchpadEdgeSliders = esOn; dirty = true; }
                    if (dirty) cfg.Save();
                    _host.ModifierEdgeSliders.Apply(allowRegistryChange: modChanged || c.Enabled.HasValue);
                }
                else
                {
                    if (c.WidthMm is int ew) ctrl.SetTouchpadEdgeWidthMm(ew);
                    if (c.SwipesPerRange is int es) ctrl.SetTouchpadEdgeSwipes(es);
                    if (c.Swap is bool swap) ctrl.SetTouchpadEdgeSwap(swap);
                    if (c.ShowLevelOsd is bool lvlOsd) { cfg.TouchpadEdgeLevelOsd = lvlOsd; cfg.Save(); }
                    if (c.EdgeHaptics is bool eh) ctrl.SetTouchpadEdgeHaptics(eh);
                    if (c.EdgeHapticsMs is int ehMs) ctrl.SetTouchpadEdgeHapticsMs(ehMs);
                    if (c.Enabled is bool esOn)
                    {
                        ctrl.SetTouchpadEdgeSliders(esOn);
                        _host.ModifierEdgeSliders.Apply(allowRegistryChange: false);
                    }
                    else if (modChanged)
                    {
                        _host.ModifierEdgeSliders.Apply(allowRegistryChange: true);
                    }
                }
                flags = SnapshotChangeFlags.Config;
                break;

            case SetTouchpadHapticsCommand c:
                if (c.Vibration is HapticsVibration vib) ctrl.SetTouchpadVibration(vib);
                if (c.Pressure is int press) ctrl.SetTouchpadPressure(press);
                if (c.SlideStrength is int slide) ctrl.SetTouchpadSlideStrength(slide);
                flags = SnapshotChangeFlags.State;
                break;

            case SetTouchpadHeavyPressCommand c:
                if (c.ActionId is not null) ctrl.SetTouchpadHeavyPress(c.ActionId);
                if (c.UpdateCommand) ctrl.SetTouchpadHeavyPressCommand(c.Command);
                flags = SnapshotChangeFlags.Config;
                break;

            case SetKeyBindingCommand c:
                ApplyKeyBinding(cfg, c);
                flags = SnapshotChangeFlags.Config;
                break;

            case SetAutoStartCommand c:
                // Execute synchronously inside the backend worker (off the UI thread) so we manage both
                // MiManager_GUI_<SID> (MiManager.exe --autostart) and MiManager_MMHP_<SID> (MiHardwareService.exe)
                // without racing upstream AutoStart's fire-and-forget Task.Run(schtasks.exe).
                bool hardwareOnly = c.HardwareOnly ?? _host.FeatureStore.AutoStartHardwareOnly;
                _host.FeatureStore.SetAutoStartHardwareOnly(hardwareOnly);
                try { MiManagerAutoStart.Apply(c.Enabled, hardwareOnly); }
                catch (Exception ex) { Log.Ex("SetAutoStartCommand", ex); }
                var updatedAuto = MiManagerAutoStart.ReadState();
                _cachedAutoStartOn = updatedAuto.Enabled;
                _cachedAutoStartHardwareOnly = updatedAuto.HardwareOnly;
                cfg.AutoStart = _cachedAutoStartOn;
                cfg.Save();
                _host.DeviceState.UpdateAutoStart(_cachedAutoStartOn);
                flags = SnapshotChangeFlags.State | SnapshotChangeFlags.Config;
                break;

            case SetPanelProfileCommand c:
                _host.FeatureStore.SetActivePanelProfile(c.ProfileId);
                _cachedActivePanelProfile = _host.FeatureStore.ActivePanelProfile;
                try { PanelProfileEngine.ApplyProfile(_cachedActivePanelProfile); }
                catch (Exception ex) { Log.Ex("SetPanelProfileCommand", ex); }
                flags = SnapshotChangeFlags.State;
                break;

            case SetStartMenuShortcutCommand c:
                AppController.ToggleStartMenu(c.Enabled);
                _cachedStartMenuShortcut = AppController.StartMenuEnabled;
                flags = SnapshotChangeFlags.State;
                break;

            case SetCheckUpdatesEnabledCommand c:
                cfg.CheckUpdates = c.Enabled;
                cfg.Save();
                flags = SnapshotChangeFlags.Config;
                break;

            case SetDiagnosticLoggingCommand c:
                cfg.LogEnabled = c.Enabled;
                cfg.Save();
                if (c.Enabled) { Log.Enabled = true; Log.Write("Logging enabled"); }
                else { Log.Write("Logging disabled"); Log.Enabled = false; }
                flags = SnapshotChangeFlags.Config;
                break;

            case SetOemServiceStateCommand c:
                await SetOemServiceCoreAsync(c.ServiceName, c.Enabled).ConfigureAwait(false);
                flags = SnapshotChangeFlags.State;
                break;

            case SetLanguageCommand c:
                ctrl.SetLanguage(c.Culture);
                flags = SnapshotChangeFlags.Config;
                break;

            case SetFlyoutThemeCommand c:
                ctrl.SetFlyoutTheme(c.Theme);
                flags = SnapshotChangeFlags.Config;
                break;

            case SetOsdPreferencesCommand c:
                bool previewTransparency = false;
                if (c.Position is OsdPosition pos) cfg.OsdPosition = pos;
                if (c.DurationMs is int dur) cfg.OsdDurationMs = dur;
                if (c.TransparencyPercent is int tr)
                {
                    int clamped = OsdOpacity.Clamp(tr);
                    previewTransparency = clamped != cfg.OsdTransparencyPercent;
                    cfg.OsdTransparencyPercent = clamped;
                }
                if (c.ToggleLockKey is LockOsd lockKey && c.ShowLockOsd is bool showLock)
                {
                    if (showLock) cfg.HiddenLockOsd.Remove(lockKey);
                    else if (!cfg.HiddenLockOsd.Contains(lockKey)) cfg.HiddenLockOsd.Add(lockKey);
                }
                cfg.Save();
                if (previewTransparency)
                    _host.PreviewOsd();
                flags = SnapshotChangeFlags.Config;
                break;

            case PreviewOsdCommand:
                _host.PreviewOsd();
                break;

            case SetTrayMetricPreferencesCommand c:
                if (c.Enabled is bool tmOn) cfg.TrayMetricEnabled = tmOn;
                if (c.Kind is not null) cfg.TrayMetricKind = c.Kind;
                if (c.PeriodSec is int tmSec) cfg.TrayMetricPeriodSec = tmSec;
                cfg.Save();
                flags = SnapshotChangeFlags.Config;
                break;

            case RefreshHardwareStateCommand c:
                await RefreshLiveStateCoreAsync(c.SyncCareFromFirmware).ConfigureAwait(false);
                return HardwareCommandResult.Ok(CurrentSnapshot.Revision);

            case RedetectHardwareCapabilitiesCommand:
                _capabilityEngine?.RefreshNow(forceSave: true);
                flags = SnapshotChangeFlags.Capabilities;
                break;

            default:
                return HardwareCommandResult.Fail(HardwareErrorCode.InvalidArgument, CurrentSnapshot.Revision, "Unknown command");
        }

        long rev = flags != SnapshotChangeFlags.None
            ? PublishSnapshot(flags)
            : CurrentSnapshot.Revision;
        return HardwareCommandResult.Ok(rev);
    }

    private void ApplyKeyBinding(AppConfig cfg, SetKeyBindingCommand c)
    {
        switch (c.Slot)
        {
            case KeySlot.MiClick:
                if (c.ActionId is not null) cfg.MiClickAction = c.ActionId;
                if (c.UpdateCommand) cfg.MiClickCommand = c.Command;
                break;
            case KeySlot.MiDouble:
                if (c.ActionId is not null) cfg.MiDoubleAction = c.ActionId;
                if (c.UpdateCommand) cfg.MiDoubleCommand = c.Command;
                break;
            case KeySlot.MiHold:
                if (c.ActionId is not null) cfg.MiHoldAction = c.ActionId;
                if (c.UpdateCommand) cfg.MiHoldCommand = c.Command;
                break;
            case KeySlot.SettingsKey:
                if (c.ActionId is not null) cfg.SettingsKeyAction = c.ActionId;
                if (c.UpdateCommand) cfg.SettingsKeyCommand = c.Command;
                break;
            case KeySlot.AiKey:
                if (c.ActionId is not null) cfg.AiKeyAction = c.ActionId;
                if (c.UpdateCommand) cfg.AiKeyCommand = c.Command;
                break;
            case KeySlot.ProjectionKey:
                if (c.ActionId is not null) cfg.ProjKeyAction = c.ActionId;
                if (c.UpdateCommand) cfg.ProjKeyCommand = c.Command;
                break;
            case KeySlot.CopilotKey:
                if (c.ActionId is not null) cfg.CopilotKeyAction = c.ActionId;
                if (c.UpdateCommand) cfg.CopilotKeyCommand = c.Command;
                break;
        }
        cfg.Save();
        if (c.Slot == KeySlot.CopilotKey)
            _host.SyncCopilotKey();
    }

    private async Task SetOemServiceCoreAsync(string serviceName, bool enabled)
    {
        var run = _host.Controller.SetOemServiceAsync(serviceName, enabled);
        // Push pending state immediately so UI shows busy spinner cleanly
        var pendingView = _host.Controller.GetOemServiceView(serviceName);
        lock (_oemCacheLock)
            _oemCache[serviceName] = new OemServiceSnapshot(serviceName, pendingView.Info.State, pendingView.Info.StartType, pendingView.Pending, pendingView.Error);
        PublishSnapshot(SnapshotChangeFlags.State);

        await run.ConfigureAwait(false);
        _host.RecordOemServiceTransitionIfConfirmed(serviceName, enabled);

        var finalView = _host.Controller.GetOemServiceView(serviceName);
        lock (_oemCacheLock)
            _oemCache[serviceName] = new OemServiceSnapshot(serviceName, finalView.Info.State, finalView.Info.StartType, finalView.Pending, finalView.Error);
    }

    private async Task RefreshLiveStateCoreAsync(
        bool syncCareFromFirmware,
        bool includeAutoStart = true,
        bool skipPerfModeIfKnown = false)
    {
        await Task.Run(() =>
        {
            if (syncCareFromFirmware)
            {
                try { _host.Controller.SyncCareFromFirmware(); } catch { /* ignore */ }
            }

            if (!skipPerfModeIfKnown || !_host.DeviceState.LastKnownPerfMode.HasValue)
            {
                try
                {
                    var mode = _host.Mifs.GetPerfMode();
                    if (mode is PerfMode m) _host.DeviceState.UpdatePerfMode(m);
                }
                catch { /* ignore */ }
            }

            try
            {
                var ps = PowerStatus.Read();
                bool online = PowerLine.IsOnline(ps.LineStatus);
                _lastPowerOnline = online;
                _lastPowerBattPct = ps.BatteryPercent ?? -1;
                _cachedAdapterWatts = online ? _host.Mifs.GetAdapterWatts() : 0;
            }
            catch { _cachedAdapterWatts = 0; }

            _cachedEnergySaverOn = _host.EnergySaverSync.IsEnergySaverOn;

            bool tpAvail = _host.Config.TouchpadFeature && _host.Touchpad.Available;
            _cachedTouchpadOn = tpAvail ? _host.Touchpad.IsEnabled() : null;

            bool tsAvail = _host.Config.TouchscreenFeature && _host.Touchscreen.Available;
            _cachedTouchscreenOn = tsAvail ? _host.Touchscreen.IsEnabled() : null;

            int? bri = _getBrightnessAction();
            _cachedBrightness = bri;
            _host.DeviceState.UpdateBrightness(bri);

            if (includeAutoStart)
            {
                var autoState = MiManagerAutoStart.ReadState();
                _cachedAutoStartOn = autoState.Enabled;
                _cachedAutoStartHardwareOnly = autoState.HardwareOnly;
                _host.DeviceState.UpdateAutoStart(autoState.Enabled);
                _cachedStartMenuShortcut = AppController.StartMenuEnabled;
            }
        }).ConfigureAwait(false);

        PublishSnapshot(SnapshotChangeFlags.State | SnapshotChangeFlags.Config | SnapshotChangeFlags.Capabilities);
    }

    private void OnHostStateInvalidated(SnapshotChangeFlags flags) => PublishSnapshot(flags);

    private void OnExternalBrightnessObserved(int level)
    {
        int clamped = Math.Clamp(level, 0, 100);
        if (_cachedBrightness == clamped) return;
        _cachedBrightness = clamped;
        _host.DeviceState.UpdateBrightness(clamped);
        PublishSnapshot(SnapshotChangeFlags.State);
    }

    private void OnTouchpadToggled(bool on)
    {
        _cachedTouchpadOn = on;
        PublishSnapshot(SnapshotChangeFlags.State);
    }

    private void OnTouchscreenToggled(bool on)
    {
        _cachedTouchscreenOn = on;
        PublishSnapshot(SnapshotChangeFlags.State);
    }

    private void OnEnergySaverChanged(bool on)
    {
        _cachedEnergySaverOn = on;
        PublishSnapshot(SnapshotChangeFlags.State);
    }

    private void OnDisplaySettingsChanged() => PublishSnapshot(SnapshotChangeFlags.Capabilities);

    private void OnPowerModeChanged(PowerModes mode)
    {
        if (_disposed || mode is not (PowerModes.StatusChange or PowerModes.Resume)) return;
        var ps = PowerStatus.Read();
        bool online = PowerLine.IsOnline(ps.LineStatus);
        bool onlineChanged = online != _lastPowerOnline;
        _lastPowerOnline = online;
        _lastPowerBattPct = ps.BatteryPercent ?? -1;

        if (!online)
        {
            Interlocked.Increment(ref _adapterWattsRefreshSeq);
            _cachedAdapterWatts = 0;
        }

        PublishSnapshot(SnapshotChangeFlags.State);

        if (online && (onlineChanged || mode == PowerModes.Resume || _cachedAdapterWatts <= 0))
            RefreshAdapterWattsAsync();

        if (mode == PowerModes.Resume)
            _ = RefreshLiveStateCoreAsync(syncCareFromFirmware: false, includeAutoStart: false);
    }

    private void PollPowerStatus()
    {
        if (_disposed) return;
        try
        {
            var ps = PowerStatus.Read();
            bool online = PowerLine.IsOnline(ps.LineStatus);
            int pct = ps.BatteryPercent ?? -1;
            bool onlineChanged = online != _lastPowerOnline;
            bool pctChanged = pct != _lastPowerBattPct;
            if (!onlineChanged && !pctChanged) return;

            _lastPowerOnline = online;
            _lastPowerBattPct = pct;

            if (onlineChanged && !online)
            {
                Interlocked.Increment(ref _adapterWattsRefreshSeq);
                _cachedAdapterWatts = 0;
            }

            PublishSnapshot(SnapshotChangeFlags.State);

            if (onlineChanged && online)
                RefreshAdapterWattsAsync();
        }
        catch { /* ignore transient syscall errors */ }
    }

    private void RefreshAdapterWattsAsync()
    {
        int seq = Interlocked.Increment(ref _adapterWattsRefreshSeq);
        _ = Task.Run(async () =>
        {
            try
            {
                if (_disposed || seq != Volatile.Read(ref _adapterWattsRefreshSeq) || !PowerLine.IsOnline())
                    return;

                int watts = _host.Mifs.GetAdapterWatts();
                if (_disposed || seq != Volatile.Read(ref _adapterWattsRefreshSeq) || !PowerLine.IsOnline())
                    return;

                if (watts != _cachedAdapterWatts)
                {
                    _cachedAdapterWatts = watts;
                    PublishSnapshot(SnapshotChangeFlags.State);
                }

                // Some PD chargers settle wattage shortly after plug-in.
                if (watts <= 0)
                {
                    await Task.Delay(1500).ConfigureAwait(false);
                    if (_disposed || seq != Volatile.Read(ref _adapterWattsRefreshSeq) || !PowerLine.IsOnline())
                        return;

                    int retryWatts = _host.Mifs.GetAdapterWatts();
                    if (_disposed || seq != Volatile.Read(ref _adapterWattsRefreshSeq) || !PowerLine.IsOnline())
                        return;

                    if (retryWatts != _cachedAdapterWatts)
                    {
                        _cachedAdapterWatts = retryWatts;
                        PublishSnapshot(SnapshotChangeFlags.State);
                    }
                }
            }
            catch { /* ignore */ }
        });
    }

    private long PublishSnapshot(SnapshotChangeFlags flags)
    {
        if (_disposed) return CurrentSnapshot.Revision;
        BackendSnapshot next;
        lock (_snapshotLock)
        {
            long rev = Interlocked.Increment(ref _revision);
            next = BuildSnapshot(rev, flags);
            Volatile.Write(ref _snapshot, next);
        }
        Emit(new SnapshotChangedEvent(NextEventSeq(), next, flags));
        return next.Revision;
    }

    private BackendSnapshot BuildSnapshot(long revision, SnapshotChangeFlags flags = SnapshotChangeFlags.All)
    {
        var cfg = _host.Config;
        var ctrl = _host.Controller;
        var ps = PowerStatus.Read();
        bool online = PowerLine.IsOnline(ps.LineStatus);

        CapabilitiesSnapshot caps;
        if (_cachedCaps is not null && (flags & SnapshotChangeFlags.Capabilities) == 0)
        {
            caps = _cachedCaps;
        }
        else if ((flags & SnapshotChangeFlags.Capabilities) == 0)
        {
            // Deferred initial snapshot before pipe creation: avoid blocking WMI/SetupAPI queries.
            caps = CapabilitiesSnapshot.Empty;
        }
        else
        {
            var sys = SystemInfo.Current;

            string cfgPath = Path.Combine(AppPaths.DataDir, "config.json");
            string logPath = Path.Combine(AppPaths.DataDir, "log.txt");
            string appData = SessionUser.Current.AppData;
            static string Pretty(string p, string root) =>
                p.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? "%APPDATA%" + p[root.Length..] : p;

            caps = new CapabilitiesSnapshot
            {
                HasMifsInterface = true,
                DeviceModelLine = sys.ModelLine,
                BiosVersionLine = sys.BiosLine,
                RawBiosVersion = sys.Bios,
                ProductCode = sys.Board,
                SerialMasked = sys.SerialMasked,
                SerialFull = sys.Serial,
                IsPortableMode = AppPaths.Portable,
                DataDirectoryPath = AppPaths.DataDir,
                ConfigFilePath = cfgPath,
                PrettyConfigFilePath = Pretty(cfgPath, appData),
                LogFilePath = logPath,
                PrettyLogFilePath = Pretty(logPath, appData),
                HasTouchpadToggle = _host.Touchpad.Available,
                HasTouchpadEdges = ctrl.TouchpadEdgesAvailable,
                HasTouchpadHaptics = ctrl.TouchpadHaptics is not null,
                HasTouchscreenToggle = _host.Touchscreen.Available,
                HasAmbientLightSensor = ctrl.AlsAvailable,
                HasBrightnessControl = _cachedBrightness.HasValue,
                PanelId = _cachedPanelId,
                HasPanel3DLut = _cachedHasPanel3DLut,
                HasNpuTelemetry = NpuLoad.Present,
                ChargeCarePresets = [.. Mifs.ChargeCarePresets],
                SupportedRefreshRatesHz = [.. RefreshRate.Supported()],
                AvailableLanguages = [.. ctrl.Languages.Select(l => new LanguageOption(l.Culture, l.Name))],
                PrecisionTouchpadAapDisabled = TouchpadDeadZone.AapDisabled,
                PowerModeSyncBlockedByOemService = ctrl.PowerModeSyncBlocked,
                FeatureCapabilities = _capabilityEngine?.Current,
            };
            _cachedCaps = caps;
            _cachedAdaptiveBrightness = AdaptiveBrightness.IsEnabled(true) || AdaptiveBrightness.IsEnabled(false);
            _cachedStartMenuShortcut = AppController.StartMenuEnabled;
        }

        ImmutableArray<OemServiceSnapshot> oemList;
        lock (_oemCacheLock)
            oemList = [.. _oemCache.Values];

        var state = new HardwareStateSnapshot
        {
            ActivePerfMode = _host.DeviceState.LastKnownPerfMode,
            VisiblePerfModes = [.. ctrl.VisibleModes],
            IsAcOnline = online,
            BatteryPercent = ps.BatteryPercent,
            AdapterWatts = online ? _cachedAdapterWatts : 0,
            IsEnergySaverActive = _cachedEnergySaverOn,
            ScreenBrightnessPercent = _cachedBrightness ?? _host.DeviceState.LastKnownBrightness,
            IsAdaptiveBrightnessEnabledInWindows = _cachedAdaptiveBrightness,
            CurrentAmbientLux = ctrl.CurrentLux,
            IsTouchpadEnabled = _cachedTouchpadOn,
            IsTouchscreenEnabled = _cachedTouchscreenOn,
            IsAutoStartEnabled = _cachedAutoStartOn,
            IsAutoStartHardwareOnly = _cachedAutoStartHardwareOnly,
            ActivePanelProfile = _cachedActivePanelProfile,
            IsStartMenuShortcutPresent = _cachedStartMenuShortcut,
            TouchpadHaptics = ctrl.TouchpadHaptics is { } h
                ? new TouchpadHapticsSnapshot(h.Vibration, h.Pressure, h.Slide)
                : null,
            OemServices = oemList,
        };

        var configSnap = new HardwareConfigSnapshot
        {
            ChargeCareEnabled = cfg.ChargeCare,
            CareLimitPercent = cfg.CarePercent(),
            ChargeLimitUnsupported = cfg.ChargeLimitUnsupported,
            TravelModeEnabled = cfg.TravelMode,
            TravelLimitPercent = cfg.TravelPercent(),
            AvailableTravelChoices = [.. AppConfig.TravelChoices(cfg.CarePercent())],
            TravelSound = cfg.TravelSound,
            TravelSoundFile = cfg.TravelSoundFile,
            TravelLockSound = cfg.TravelLockSound,
            TravelLockToast = cfg.TravelLockToast,
            SoftChargeAlert = cfg.SoftChargeAlert,
            SoftChargeLimitPercent = cfg.SoftChargeLimitPercent,
            SoftChargeAlertSound = cfg.SoftChargeAlertSound,
            ChargerWattsOsd = cfg.ChargerWattsOsd,
            WeakChargerWatts = cfg.WeakChargerWatts,

            StartStrategy = ctrl.CurrentStartStrategy,
            AcPerfMode = cfg.AcPerfMode,
            BatteryPerfMode = cfg.BatteryPerfMode,
            HiddenModesAc = [.. ctrl.HiddenModesFor(true)],
            HiddenModesBattery = [.. ctrl.HiddenModesFor(false)],
            CanHideMoreModesAc = ctrl.CanHideModeFor(true),
            CanHideMoreModesBattery = ctrl.CanHideModeFor(false),
            WindowsPowerModeSync = cfg.PowerModeSync,
            EnergySaverEcoSync = _featureStore.EnergySaverEcoSync,
            TemperatureDomainIndex = cfg.TemperatureDomain,

            BrightnessCapEnabled = cfg.BrightnessCapEnabled,
            BrightnessCapAc = cfg.BrightnessCapAc,
            BrightnessCapBattery = cfg.BrightnessCapBattery,
            RememberBrightness = cfg.RememberBrightness,
            AutoBrightnessEnabled = cfg.AutoBrightness,
            AutoBrightnessLearning = cfg.AutoBrightnessLearning,
            AutoBrightnessRevertMode = cfg.AutoBrightnessRevert,
            AutoBrightnessMedianSec = cfg.AutoBrightnessMedianSec,
            AutoBrightnessHysteresis = (float)cfg.AutoBrightnessHysteresis,
            BrightnessCurveAc = [.. ctrl.BrightnessCurvePoints(true).Select(BrightnessCurvePointDto.From)],
            BrightnessCurveBattery = [.. ctrl.BrightnessCurvePoints(false).Select(BrightnessCurvePointDto.From)],
            RefreshRateFeatureEnabled = cfg.RefreshRateFeature,
            AutoRefreshRateEnabled = cfg.AutoRefreshRate,
            HoldRefreshRate = cfg.HoldRefreshRate,
            AcRefreshRateHz = cfg.AcRefreshRate,
            BatteryRefreshRateHz = cfg.BatteryRefreshRate,
            CycleRefreshRatesHz = cfg.CycleRefreshRates is { Count: > 0 } cy ? [.. cy] : [],

            TouchpadFeatureEnabled = cfg.TouchpadFeature,
            TouchpadKeepOff = cfg.TouchpadKeepOff,
            TouchscreenFeatureEnabled = cfg.TouchscreenFeature,
            TouchscreenKeepOff = cfg.TouchscreenKeepOff,
            OwlFeatureEnabled = cfg.OwlMode,
            AwakeActive = cfg.Awake,
            FiveFingerPinchScreenshot = _featureStore.FiveFingerPinchScreenshot,
            TouchpadDeadZoneEnabled = cfg.TouchpadDeadZone,
            TouchpadDeadZoneMm = cfg.TouchpadDeadZoneMm,
            TouchpadEdgeSlidersEnabled = cfg.TouchpadEdgeSliders,
            TouchpadEdgeWidthMm = cfg.TouchpadEdgeWidthMm,
            TouchpadEdgeSwipesPerRange = cfg.TouchpadEdgeSwipesPerRange,
            TouchpadEdgeSwap = cfg.TouchpadEdgeSwap,
            TouchpadEdgeLevelOsd = cfg.TouchpadEdgeLevelOsd,
            TouchpadEdgeSliderModifier = _featureStore.TouchpadEdgeSliderModifier,
            TouchpadEdgeHapticsEnabled = cfg.TouchpadEdgeHaptics,
            TouchpadEdgeHapticsMs = cfg.TouchpadEdgeHapticsMs,
            TouchpadHeavyPressAction = cfg.TouchpadHeavyPressAction,
            TouchpadHeavyPressCommand = cfg.TouchpadHeavyPressCommand,

            MiClickAction = cfg.MiClickAction,
            MiClickCommand = cfg.MiClickCommand,
            MiDoubleAction = cfg.MiDoubleAction,
            MiDoubleCommand = cfg.MiDoubleCommand,
            MiHoldAction = cfg.MiHoldAction,
            MiHoldCommand = cfg.MiHoldCommand,
            SettingsKeyAction = cfg.SettingsKeyAction,
            SettingsKeyCommand = cfg.SettingsKeyCommand,
            AiKeyAction = cfg.AiKeyAction,
            AiKeyCommand = cfg.AiKeyCommand,
            ProjKeyAction = cfg.ProjKeyAction,
            ProjKeyCommand = cfg.ProjKeyCommand,
            CopilotKeyAction = cfg.CopilotKeyAction,
            CopilotKeyCommand = cfg.CopilotKeyCommand,

            Language = ctrl.CurrentLanguage,
            FlyoutTheme = cfg.FlyoutTheme,
            OsdPosition = cfg.OsdPosition,
            OsdDurationMs = cfg.OsdDurationMs,
            OsdTransparencyPercent = OsdOpacity.Clamp(cfg.OsdTransparencyPercent),
            HiddenLockOsds = [.. cfg.HiddenLockOsd],
            TrayMetricEnabled = cfg.TrayMetricEnabled,
            TrayMetricKind = cfg.TrayMetricKind ?? "power",
            TrayMetricPeriodSec = cfg.TrayMetricPeriodSec,
            CheckUpdatesEnabled = cfg.CheckUpdates,
            DiagnosticLoggingEnabled = cfg.LogEnabled,
        };

        return new BackendSnapshot(revision, caps, state, configSnap);
    }

    private long NextEventSeq() => Interlocked.Increment(ref _eventSeq);

    private void Emit(BackendEvent evt)
    {
        try { EventReceived?.Invoke(evt); }
        catch (Exception ex) { Log.Ex($"InProcessBackend.Emit({evt.GetType().Name})", ex); }
    }

    private HardwareCapabilityReport ProbeCapabilitiesReport(string fingerprint, DateTimeOffset nowUtc)
    {
        var ctrl = _host.Controller;
        bool? chargeSupported = null;
        try { chargeSupported = _host.Mifs.IsChargeLimitSupported(); } catch { /* ignore */ }
        bool? hasPerf = null;
        try { hasPerf = _host.Mifs.GetPerfMode().HasValue; } catch { /* ignore */ }
        bool? hasHealth = null;
        try { hasHealth = _host.Mifs.GetBatteryHealth().HasValue; } catch { /* ignore */ }

        static FeatureSupportState ToState(bool? v) => v switch
        {
            true => FeatureSupportState.Supported,
            false => FeatureSupportState.Unsupported,
            null => FeatureSupportState.Unknown,
        };

        return new HardwareCapabilityReport
        {
            HardwareFingerprint = fingerprint,
            DetectedAtUtc = nowUtc,
            BatteryCare = ToState(chargeSupported),
            PerformanceModes = ToState(hasPerf),
            BatteryHealth = ToState(hasHealth),
            AdapterWatts = FeatureSupportState.Unknown,
            // Bitland MIFS returns 0xE0 for direct WMI reads on keyboard backlight (0x12);
            // backlight changes arrive via HID_EVENT20 0x05 instead. Numpad backlight has no documented opcode.
            KeyboardBacklight = FeatureSupportState.Unknown,
            NumpadBacklight = FeatureSupportState.Unknown,
            TouchpadToggle = _host.Touchpad.Available ? FeatureSupportState.Supported : FeatureSupportState.Unsupported,
            TouchpadGestures = (ctrl.TouchpadEdgesAvailable || ctrl.TouchpadHaptics is not null)
                ? FeatureSupportState.Supported
                : FeatureSupportState.Unknown,
            TouchscreenToggle = _host.Touchscreen.Available ? FeatureSupportState.Supported : FeatureSupportState.Unsupported,
            AmbientLightSensor = ctrl.AlsAvailable ? FeatureSupportState.Supported : FeatureSupportState.Unsupported,
            AutoBrightness = !ctrl.AlsAvailable
                ? FeatureSupportState.Unsupported
                : (_cachedBrightness.HasValue ? FeatureSupportState.Supported : FeatureSupportState.Unknown),
            ScreenBrightness = _cachedBrightness.HasValue ? FeatureSupportState.Supported : FeatureSupportState.Unknown,
            NpuTelemetry = NpuLoad.Present ? FeatureSupportState.Supported : FeatureSupportState.Unsupported,
            SupportedRefreshRatesHz = [.. RefreshRate.Supported()],
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _capabilityEngine?.Dispose();
        _capabilityEngine = null;

        _commandChannel.Writer.TryComplete();
        try { _commandWorker.Wait(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }

        lock (_luxLock)
        {
            _luxSubscribers.Clear();
            _luxTimer?.Dispose();
            _luxTimer = null;
            _alsLease?.Dispose();
            _alsLease = null;
        }

        _powerPollTimer?.Dispose();
        _powerPollTimer = null;

        _host.StateInvalidated -= OnHostStateInvalidated;
        _host.ExternalBrightnessObserved -= OnExternalBrightnessObserved;
        _host.ExternalTouchpadStateObserved -= OnTouchpadToggled;
        _host.ExternalTouchscreenStateObserved -= OnTouchscreenToggled;
        _host.EnergySaverSync.EnergySaverChanged -= OnEnergySaverChanged;
        _host.DisplayEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _host.PowerEvents.PowerModeChanged -= OnPowerModeChanged;

        _brightnessWriter.Dispose();
        _host.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    private sealed class NoopDisposable : IDisposable
    {
        public static readonly NoopDisposable Instance = new();
        public void Dispose() { }
    }

    private sealed class LuxSubscription(InProcessHardwareBackend owner, long id) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                owner.UnsubscribeAmbientLux(id);
        }
    }
}

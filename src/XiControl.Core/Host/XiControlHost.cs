using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using XiControl.Backend;
using XiControl.Config;
using XiControl.Extensions;
using XiControl.Input;
using XiControl.Localization;
using XiControl.SystemIntegration;
using XiControl.Ui;
using XiControl.Wmi;

namespace XiControl.Host;

/// <summary>
/// UI-agnostic application runtime host for Mi Manager: builds the DI container,
/// wires <see cref="AppController"/>, <see cref="KeyRouter"/>, <see cref="MiButtonGesture"/>,
/// <see cref="CopilotKeyHook"/>, <see cref="CustomActionRunner"/>, <see cref="EnergySaverSync"/>,
/// <see cref="TouchpadPinchWatcher"/>, and <see cref="ModeHold"/> to <see cref="IShellUi"/>.
/// </summary>
internal sealed class XiControlHost : IDisposable
{
    private const long BatteryReportTtlMs = 60_000;

    private readonly ServiceProvider _provider;
    private readonly IShellUi _ui;
    private readonly IMifsClient _mifs;
    private readonly AppConfig _cfg;
    private readonly ForkConfig _forkCfg;
    private readonly IKeyEventSource _events;
    private readonly IPowerEvents _power;
    private readonly IDisplayEvents _displayEvents;
    private readonly TravelChargeMonitor _travel;
    private readonly ChargeLimitWatcher _chargeLimit;
    private readonly TrayIconController _icon;
    private readonly AppController _controller;
    private readonly TouchpadControl _touchpad;
    private readonly TouchscreenControl _touchscreen;
    private readonly MiButtonGesture _mi;
    private readonly KeyRouter _router;
    private readonly CustomActionRunner _customActions;
    private readonly SystemStateRecoveryJournal _recoveryJournal;
    private readonly AtomicConfigStore _configStore;
    private readonly UiPreferencesService _uiPreferences;
    private readonly BackendFeatureStore _featureStore;
    private readonly Action<string> _launchCommand;
    private readonly Action<int, string, string, ToastSeverity, Contracts.ToastClickAction, string?>? _toastEmitter;
    private readonly bool _runUpdateChecks;
    private readonly UnifiedTelemetryHub _telemetryHub;
    private readonly UpdateService _updateService;
    private readonly EnergySaverSync _energySaverSync;
    private readonly TouchpadPinchWatcher _touchpadPinch;
    private readonly ModifierEdgeSliderController _modifierEdgeSliders;
    private readonly DeviceStateService _deviceState;
    private readonly CoalescedAsyncWriter<bool> _trayRefreshWriter;
    private readonly CopilotKeyHook _copilotKey = new();
    private readonly ModeHold _hold = new();
    private readonly TouchpadHaptics? _haptics;

    private readonly object _batLock = new();
    private (BatteryReport report, long at)? _batteryCache;
    private bool _lastOnline;
    private bool _locked;
    private bool _miInstantPressHandled;
    private PerfMode? _shownMode;
    private long _lastEcoEnterTick;
    private int _controllerShutdownDone;
    private bool _disposed;

    internal event Action<Contracts.SnapshotChangeFlags>? StateInvalidated;
    internal event Action<int>? ExternalBrightnessObserved;
    internal event Action<bool>? ExternalTouchpadStateObserved;
    internal event Action<bool>? ExternalTouchscreenStateObserved;

    public IMifsClient Mifs => _mifs;
    public AppConfig Config => _cfg;
    public ForkConfig ForkConfig => _forkCfg;
    public UiPreferencesService UiPreferences => _uiPreferences;
    internal BackendFeatureStore FeatureStore => _featureStore;
    public SystemStateRecoveryJournal RecoveryJournal => _recoveryJournal;
    public UnifiedTelemetryHub TelemetryHub => _telemetryHub;
    public UpdateService UpdateService => _updateService;
    public AppController Controller => _controller;
    public TouchpadControl Touchpad => _touchpad;
    public TouchscreenControl Touchscreen => _touchscreen;
    public EnergySaverSync EnergySaverSync => _energySaverSync;
    public TouchpadPinchWatcher TouchpadPinch => _touchpadPinch;
    public ModifierEdgeSliderController ModifierEdgeSliders => _modifierEdgeSliders;
    public DeviceStateService DeviceState => _deviceState;
    public IDisplayEvents DisplayEvents => _displayEvents;
    public IPowerEvents PowerEvents => _power;

    private XiControlHost(
        ServiceProvider provider,
        IShellUi ui,
        ForkConfig forkCfg,
        SystemStateRecoveryJournal recoveryJournal,
        AtomicConfigStore configStore,
        UiPreferencesService? uiPreferences = null,
        BackendFeatureStore? featureStore = null,
        Action<string>? launchCommandOverride = null,
        Action<int, string, string, ToastSeverity, Contracts.ToastClickAction, string?>? toastEmitter = null,
        bool runUpdateChecks = true)
    {
        _provider = provider;
        _ui = ui;
        _forkCfg = forkCfg;
        _recoveryJournal = recoveryJournal;
        _configStore = configStore;
        _uiPreferences = uiPreferences ?? new UiPreferencesService(_forkCfg);
        _featureStore = featureStore ?? new BackendFeatureStore();
        _featureStore.ImportFromLegacyForkConfigIfNeeded(_forkCfg);
        _launchCommand = launchCommandOverride ?? KeyActions.LaunchCommand;
        _toastEmitter = toastEmitter;
        _runUpdateChecks = runUpdateChecks;

        _cfg = _provider.GetRequiredService<AppConfig>();
        _touchpad = _provider.GetRequiredService<TouchpadControl>();
        _touchscreen = _provider.GetRequiredService<TouchscreenControl>();
        _haptics = _provider.GetService<TouchpadHaptics>();

        // Run startup recovery hydration BEFORE arming journal auto-sync or issuing any _cfg.Save()
        _forkCfg.MigrateLegacyEnergySaverThresholds(_recoveryJournal);
        _recoveryJournal.HydrateConfigForStartupRecovery(
            _cfg,
            onSuperCurtainsCleaned: () => _ = Task.Run(() => Safe(() => _touchpad.Restart(), false)));
        _configStore.ArmJournalSync(_cfg);
        _uiPreferences.ImportLegacyMonitorPreferences(_cfg);

        if (!_forkCfg.ModernBottomOsdMigrated)
        {
            _forkCfg.ModernBottomOsdMigrated = true;
            _forkCfg.Save();
            if (_cfg.OsdPosition == OsdPosition.Center)
            {
                _cfg.OsdPosition = OsdPosition.Bottom;
                _cfg.Save();
            }
        }
        _mifs = _provider.GetRequiredService<IMifsClient>();
        _events = _provider.GetRequiredService<IKeyEventSource>();
        _power = _provider.GetRequiredService<IPowerEvents>();
        _displayEvents = _provider.GetRequiredService<IDisplayEvents>();
        _travel = _provider.GetRequiredService<TravelChargeMonitor>();
        _chargeLimit = _provider.GetRequiredService<ChargeLimitWatcher>();
        _icon = _provider.GetRequiredService<TrayIconController>();
        _controller = _provider.GetRequiredService<AppController>();
        var touchpadInput = _provider.GetRequiredService<TouchpadInput>();
        var powerGuard = _provider.GetRequiredService<PowerProfileGuard>();

        _telemetryHub = new UnifiedTelemetryHub(_cfg, _mifs, _power);
        _deviceState = new DeviceStateService(_mifs, _telemetryHub);
        _updateService = new UpdateService(_cfg, _forkCfg);
        _updateService.MiManagerUpdateFound += release => UiDispatcher.Post(() =>
        {
            if (_disposed) return;
            _updateService.MarkMiManagerReleaseNotified(release);
            _ui.ShowToast(10_000, Loc.T("toast.update.title"), Loc.T("toast.update.text", release.Tag),
                ToastSeverity.Info, () => ShellOpen.OpenUrl(release.Url));
        });

        _trayRefreshWriter = new CoalescedAsyncWriter<bool>(_ =>
        {
            if (!_disposed) _icon.Refresh();
        }, "XiControlHost.TrayRefresh");

        _energySaverSync = new EnergySaverSync(
            _forkCfg, _controller, _mifs, _power, _recoveryJournal,
            isEcoSyncEnabled: () => _featureStore.EnergySaverEcoSync);
        _touchpadPinch = new TouchpadPinchWatcher(() => _featureStore.FiveFingerPinchScreenshot, touchpadInput);
        _touchpadPinch.Pinched += OnTouchpadPinched;
        _modifierEdgeSliders = new ModifierEdgeSliderController(
            _cfg,
            () => _featureStore.TouchpadEdgeSliderModifier,
            _touchpad,
            touchpadInput,
            _provider.GetRequiredService<TouchpadEdgeSliders>(),
            _provider.GetService<TouchpadHaptics>());

        // TrayIconController runs on WorkerTimer off the UI thread; marshal icon & tooltip writes to UI dispatcher
        _icon.Apply = (mode, light) =>
        {
            UpdateObservedPerfMode(mode);
            UiDispatcher.Post(() => Safe(() => { if (!_disposed) _ui.UpdateTrayIcon(mode, light); return true; }, false));
        };
        _icon.Polled = mode =>
        {
            UpdateObservedPerfMode(mode);
            string tip = TrayText(mode);
            UiDispatcher.Post(() => Safe(() => { if (!_disposed) _ui.UpdateTrayTooltip(tip); return true; }, false));
        };

        powerGuard.ModeApplied = () =>
        {
            _controller.SyncPowerMode();
            RefreshTray();
        };

        _travel.Ready = () =>
        {
            _ui.FlashOsd(OsdKind.Travel, Loc.T("osd.travel.ready"));
            if (_cfg.TravelSound) Sound.PlayTravelReady(_cfg.TravelSoundFile);
        };

        _chargeLimit.Reached = (pct, target, reminder) =>
        {
            if (target.Soft)
            {
                Log.Write($"SoftCharge: {pct}% ≥ {target.Limit}% — {(reminder ? "reminder" : "alert")}");
                _ui.FlashOsd(OsdKind.CareOn, Loc.T("osd.softcharge", pct),
                    Loc.T(reminder ? "osd.softcharge.again" : "osd.softcharge.sub"));
                if (_cfg.SoftChargeAlertSound) Sound.PlayTravelReady(_cfg.TravelSoundFile);
                if (!reminder)
                {
                    _ui.ShowToast(10_000, "Mi Manager",
                        $"{Loc.T("osd.softcharge", pct)} — {Loc.T("osd.softcharge.sub")}",
                        ToastSeverity.Warning);
                }
            }
        };

        _lastOnline = PowerLine.IsOnline();
        _power.PowerModeChanged += OnPower;
        _power.SessionEnding += OnSessionEnding;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.UserPreferenceChanged += OnUserPref;

        WireControllerCallbacks();

        _customActions = new CustomActionRunner
        {
            OnMicToggled = muted => UiDispatcher.Post(() =>
                _ui.FlashOsd(muted ? OsdKind.MicOff : OsdKind.MicOn, Loc.T(muted ? "osd.mic.off" : "osd.mic.on"))),
        };

        _mi = new MiButtonGesture(holdMs: _cfg.MiHoldMs, doubleClickMs: _cfg.MiDoubleClickMs)
        {
            Click = () => RunAction(_cfg.MiClickAction, _cfg.MiClickCommand),
            DoubleClick = null,
            Hold = () => RunAction(_cfg.MiHoldAction, _cfg.MiHoldCommand),
            DoubleEnabled = () => false,
            HoldEnabled = () => !IsNone(_cfg.MiHoldAction),
        };

        _router = new KeyRouter(_cfg, _mi)
        {
            CycleModes = _controller.CycleMode,
            ToggleCharge = _controller.ToggleCharge,
            TogglePanel = _ui.ToggleQuickPanel,
            ToggleOwl = _controller.ToggleAwake,
            ToggleMonitor = _ui.ToggleMonitor,
            ToggleTravel = () => _controller.SetTravel(!_cfg.TravelMode),
            ToggleTouchpad = _controller.ToggleTouchpad,
            ToggleTouchscreen = _controller.ToggleTouchscreen,
            ToggleAutoBrightness = () => _controller.SetAutoBrightness(!_cfg.AutoBrightness),
            AutoBrightnessAvailable = () => _controller.AlsAvailable,
            CycleRefreshRate = () => _ = CycleRefreshRateAsync(),
            Projection = KeyActions.Projection,
            Screenshot = KeyActions.Screenshot,
            TaskView = KeyActions.TaskView,
            OpenSettings = KeyActions.OpenSettings,
            Copilot = KeyActions.Copilot,
            MediaPlayPause = KeyActions.MediaPlayPause,
            MediaNext = KeyActions.MediaNext,
            MediaPrev = KeyActions.MediaPrev,
            MediaStop = KeyActions.MediaStop,
            Calculator = KeyActions.Calculator,
            ScreenOff = KeyActions.ScreenOff,
            Launch = cmd => _launchCommand(cmd),
            MicKey = OnMicKey,
            BacklightKey = OnBacklightKey,
            ProjectionWarningKey = OnProjectionWarningKey,
            TouchpadStateKey = value =>
            {
                ExternalTouchpadStateObserved?.Invoke(value != 0);
                ShowToggleOsd(
                    value != 0 ? OsdKind.TouchpadOn : OsdKind.TouchpadOff,
                    value != 0 ? "osd.touchpad.on" : "osd.touchpad.off");
            },
            LowPowerKey = _ => WeakChargerOsd(),
            NumLockKey = value => ShowLockOsd(LockOsd.NumLock,
                value != 0 ? OsdKind.NumLockOn : OsdKind.NumLockOff,
                "osd.numlock", value != 0),
            RefreshRateKey = OnRefreshRateKey,
            WinKeyLockKey = value => ShowLockOsd(LockOsd.WinKeyLock,
                value != 0 ? OsdKind.WinKeyLockOn : OsdKind.WinKeyLockOff,
                value != 0 ? "osd.winkey.locked" : "osd.winkey.unlocked"),
            CameraPrivacyKey = value => Log.Write($"Key: camera/privacy 0xA0 value=0x{value:X2}"),
            FnLockKey = OnFnLockKey,
            CapsLockKey = value => ShowLockOsd(LockOsd.CapsLock,
                value != 0 ? OsdKind.CapsLockOn : OsdKind.CapsLockOff,
                "osd.capslock", value != 0),
            PerformanceKey = OnPerformanceKey,
            PanelVisible = () => _ui.IsQuickPanelVisible,
        };

        _events.KeyPressed += OnKey;

        _controller.TouchpadHeavyPressed = () => UiDispatcher.Post(() =>
            RunAction(_cfg.TouchpadHeavyPressAction, _cfg.TouchpadHeavyPressCommand));

        _copilotKey.Pressed += () => UiDispatcher.Post(() =>
            RunAction(_cfg.CopilotKeyAction, _cfg.CopilotKeyCommand));
        _copilotKey.Sync(_cfg.CopilotKeyAction);

        _controller.EdgeLevelChanged = (kind, level) => UiDispatcher.Post(() => _ui.ShowEdgeLevel(kind, level));
        _controller.LevelChangedElsewhere = (kind, level) =>
        {
            if (kind == EdgeLevel.Brightness && level >= 0)
                ExternalBrightnessObserved?.Invoke(level);
            UiDispatcher.Post(() => _ui.HideEdgeLevelElsewhere(kind, level));
        };
        _modifierEdgeSliders.BrightnessChanged += level =>
        {
            if (_cfg.TouchpadEdgeLevelOsd)
                _controller.EdgeLevelChanged?.Invoke(EdgeLevel.Brightness, level);
        };
        _modifierEdgeSliders.VolumeChanged += level =>
        {
            if (_cfg.TouchpadEdgeLevelOsd)
                _controller.EdgeLevelChanged?.Invoke(EdgeLevel.Volume, level);
        };
        _modifierEdgeSliders.VolumeChangedElsewhere += () =>
            _controller.LevelChangedElsewhere?.Invoke(EdgeLevel.Volume, -1);

        _deviceState.UpdateAutoStart(_controller.AutoStartEnabled);
    }

    public static XiControlHost Create(IShellUi ui) => Create(ui, null, null, null, null, runUpdateChecks: true);

    internal static XiControlHost Create(
        IShellUi ui,
        UiPreferencesService? uiPreferences,
        BackendFeatureStore? featureStore,
        Action<string>? launchCommandOverride,
        Action<int, string, string, ToastSeverity, Contracts.ToastClickAction, string?>? toastEmitter,
        bool runUpdateChecks = false,
        string? configDir = null,
        string? recoveryJournalPath = null,
        IMifsClient? mifsOverride = null,
        IPowerEvents? powerEventsOverride = null,
        IDisplayEvents? displayEventsOverride = null)
    {
        var recoveryJournal = new SystemStateRecoveryJournal(recoveryJournalPath);
        var configStore = new AtomicConfigStore(configDir, recoveryJournal: recoveryJournal, deferJournalSync: true);
        var services = new ServiceCollection();
        services.AddSingleton<IConfigStore>(configStore);
        services.AddSingleton(sp => sp.GetRequiredService<IConfigStore>().Load());
        services.AddSingleton<ILocalizer, Localizer>();
        if (mifsOverride is not null)
            services.AddSingleton(mifsOverride);
        else
            services.AddSingleton<IMifsClient, MifsClient>();
        services.AddSingleton<IKeyEventSource, MifsEventWatcher>();
        services.AddSingleton<SystemEventsSource>();
        if (powerEventsOverride is not null)
            services.AddSingleton(powerEventsOverride);
        else
            services.AddSingleton<IPowerEvents>(sp => sp.GetRequiredService<SystemEventsSource>());
        if (displayEventsOverride is not null)
            services.AddSingleton(displayEventsOverride);
        else
            services.AddSingleton<IDisplayEvents>(sp => sp.GetRequiredService<SystemEventsSource>());
        services.AddSingleton<TouchpadControl>();
        services.AddSingleton<TouchscreenControl>();
        services.AddSingleton<TouchpadDeadZone>();
        services.AddSingleton<TouchpadEdgeSliders>();
        services.AddSingleton<TouchpadHaptics>();
        services.AddSingleton<TouchpadInput>();
        services.AddSingleton<TouchpadHeavyPress>();
        services.AddSingleton(sp =>
        {
            var c = sp.GetRequiredService<AppConfig>();
            return new ChargeGuard(sp.GetRequiredService<IMifsClient>(), sp.GetRequiredService<IPowerEvents>(),
                c.ChargeTargetPercent);
        });
        services.AddSingleton<RefreshRateGuard>();
        services.AddSingleton<BrightnessCapGuard>();
        services.AddSingleton<AlsWatcher>();
        services.AddSingleton(sp => new AutoBrightnessGuard(
            sp.GetRequiredService<AppConfig>(), sp.GetRequiredService<IPowerEvents>(),
            clamp: (level, online) => sp.GetRequiredService<BrightnessCapGuard>().ClampRestore(level, online)));
        services.AddSingleton<PowerProfileGuard>();
        services.AddSingleton<PowerModeSync>();
        services.AddSingleton<TravelChargeMonitor>();
        services.AddSingleton<ChargeLimitWatcher>();
        services.AddSingleton<TrayIconController>(sp =>
            new TrayIconController(sp.GetRequiredService<IMifsClient>(), new WorkerTimer()));
        services.AddSingleton<AppController>();

        var provider = services.BuildServiceProvider();
        try
        {
            var cfg = provider.GetRequiredService<AppConfig>();
            Log.Enabled = cfg.LogEnabled;
            if (AppPaths.FallbackReason is { } why) Log.Write($"AppPaths: {why}");
            else if (AppPaths.Portable) Log.Write($"AppPaths: portable mode, data in {AppPaths.DataDir}");
            if (SessionUser.Note is { } who) Log.Write($"SessionUser: {who}");

            provider.GetRequiredService<ILocalizer>().Current = cfg.Language ?? "";
            FlyoutPalette.Apply(cfg.FlyoutTheme);

            _ = provider.GetRequiredService<IMifsClient>();

            var forkCfg = uiPreferences?.Config ?? ForkConfig.Load();
            return new XiControlHost(
                provider, ui, forkCfg, recoveryJournal, configStore,
                uiPreferences, featureStore, launchCommandOverride, toastEmitter, runUpdateChecks);
        }
        catch
        {
            provider.Dispose();
            throw;
        }
    }

    public void Start()
    {
        _ui.ApplyOsdSettings();
        _controller.Startup();
        _energySaverSync.Start();
        _touchpadPinch.Start();
        _modifierEdgeSliders.Apply(allowRegistryChange: false);

        if (Safe<PerfMode?>(() => _mifs.GetPerfMode(), null) is PerfMode started)
        {
            _hold.Choose(started);
            UpdateObservedPerfMode(started);
        }

        _events.Start();
        _ = Task.Run(() => { if (!_disposed) _icon.Start(); });

        if (_cfg.TrayMetricEnabled)
            _ui.ApplyTrayMetricSettings();

        _chargeLimit.Rearm();

        if (!_cfg.FirstRunShown)
        {
            _cfg.FirstRunShown = true;
            _cfg.Save();
            bool offer = !AppController.StartMenuEnabled;
                if (_toastEmitter is not null)
                {
                    _toastEmitter(
                        10_000,
                        Loc.T("toast.firstrun.title").Replace("XiControl", "Mi Manager"),
                        (offer ? $"{Loc.T("toast.firstrun.text")}\n{Loc.T("toast.firstrun.startmenu")}" : Loc.T("toast.firstrun.text")).Replace("XiControl", "Mi Manager"),
                        ToastSeverity.Info,
                        offer ? Contracts.ToastClickAction.EnableStartMenuShortcut : Contracts.ToastClickAction.None,
                        null);
                }
                else
                {
                    _ui.ShowToast(
                        10_000,
                        Loc.T("toast.firstrun.title").Replace("XiControl", "Mi Manager"),
                        (offer ? $"{Loc.T("toast.firstrun.text")}\n{Loc.T("toast.firstrun.startmenu")}" : Loc.T("toast.firstrun.text")).Replace("XiControl", "Mi Manager"),
                        ToastSeverity.Info,
                        offer ? AddStartMenuFromToast : null);
                }
        }

        if (_runUpdateChecks)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                if (!_disposed)
                    await _updateService.CheckMiManagerUpdatesAsync(force: false).ConfigureAwait(false);
            });
        }
    }

    public void AttachWake(InstanceWake wake, bool showNow)
    {
        wake.Listen(() => UiDispatcher.Post(_ui.RevealSettings));
        if (showNow) UiDispatcher.Post(_ui.RevealSettings);
    }

    public void RunAction(string? action, string? command)
    {
        if (_customActions.TryRun(action, command)) return;
        _router.Run(action, command);
    }

    public void RefreshTray()
    {
        if (!_disposed)
            _trayRefreshWriter.Enqueue(true);
    }

    private void OnTouchpadPinched() => UiDispatcher.Post(() =>
    {
        if (_disposed) return;
        Log.Write("TouchpadPinch: 5-finger pinch -> Screenshot");
        KeyActions.Screenshot();
    });

    private void OnSessionEnding()
    {
        if (_disposed) return;
        Log.Write("SessionEnding: restoring Windows state and shutting down");
        try { _energySaverSync.RestoreOnShutdown(); } catch (Exception ex) { Log.Ex("SessionEnding.EnergySaver", ex); }
        if (Interlocked.Exchange(ref _controllerShutdownDone, 1) == 0)
        {
            try { _controller.Shutdown(); } catch (Exception ex) { Log.Ex("SessionEnding.ControllerShutdown", ex); }
        }
        UiDispatcher.Post(_ui.RequestExit);
    }

    private void WireControllerCallbacks()
    {
        _controller.CareChanged = on =>
        {
            _chargeLimit.Rearm();
            StateInvalidated?.Invoke(Contracts.SnapshotChangeFlags.Config | Contracts.SnapshotChangeFlags.State);
            if (_ui.IsQuickPanelVisible) _ui.RefreshQuickPanel();
            else _ui.FlashOsd(on ? OsdKind.CareOn : OsdKind.CareOff,
                              on ? Loc.T("osd.care.on") : Loc.T("osd.care.off"));
        };
        _controller.TravelChanged = on =>
        {
            _chargeLimit.Rearm();
            StateInvalidated?.Invoke(Contracts.SnapshotChangeFlags.Config | Contracts.SnapshotChangeFlags.State);
            if (_locked)
            {
                if (_cfg.TravelLockSound) Sound.PlayToggle(on);
                if (_cfg.TravelLockToast)
                {
                    _ui.ShowToast(4000, "Mi Manager",
                        on ? $"{Loc.T("osd.travel")} — {Loc.T("osd.travel.sub", _cfg.TravelPercent())}" : Loc.T("osd.travel.off"),
                        ToastSeverity.Info);
                }
                return;
            }
            if (_ui.IsQuickPanelVisible) _ui.RefreshQuickPanel();
            else if (on) _ui.FlashOsd(OsdKind.Travel, Loc.T("osd.travel"), Loc.T("osd.travel.sub", _cfg.TravelPercent()));
            else _ui.FlashOsd(OsdKind.TravelOff, Loc.T("osd.travel.off"));
        };
        _controller.TravelCancelled = () =>
        {
            _chargeLimit.Rearm();
            StateInvalidated?.Invoke(Contracts.SnapshotChangeFlags.Config | Contracts.SnapshotChangeFlags.State);
            if (_ui.IsQuickPanelVisible) _ui.RefreshQuickPanel();
        };
        _controller.ModeSet = m =>
        {
            if (m == PerfMode.Eco && _shownMode != PerfMode.Eco)
                _lastEcoEnterTick = Environment.TickCount64;
            _hold.Choose(m);
            _shownMode = m;
            _deviceState.UpdatePerfMode(m);
            _energySaverSync.OnPerfModeChanged(m);
            StateInvalidated?.Invoke(Contracts.SnapshotChangeFlags.State);
            if (_ui.IsQuickPanelVisible) _ui.RefreshQuickPanel();
            else _ui.FlashOsd(ModeUi.Kind(m), Loc.T(ModeUi.Key(m) ?? "mode.auto"));
            RefreshTray();
        };
        _controller.ModeCycled = m =>
        {
            if (m == PerfMode.Eco && _shownMode != PerfMode.Eco)
                _lastEcoEnterTick = Environment.TickCount64;
            _hold.Choose(m);
            _shownMode = m;
            _deviceState.UpdatePerfMode(m);
            _energySaverSync.OnPerfModeChanged(m);
            StateInvalidated?.Invoke(Contracts.SnapshotChangeFlags.State);
            if (_ui.IsQuickPanelVisible) _ui.RefreshQuickPanel();
            else _ui.FlashOsd(ModeUi.Kind(m), Loc.T(ModeUi.Key(m) ?? "mode.auto"));
            RefreshTray();
        };
        _controller.ProfileModeApplied = () =>
        {
            StateInvalidated?.Invoke(Contracts.SnapshotChangeFlags.State);
            RefreshTray();
        };
        _controller.ModesReloaded = () =>
        {
            StateInvalidated?.Invoke(Contracts.SnapshotChangeFlags.State | Contracts.SnapshotChangeFlags.Config);
            _ui.ReloadQuickPanelModes();
        };
        _controller.AutoHzChanged = on =>
        {
            StateInvalidated?.Invoke(Contracts.SnapshotChangeFlags.Config);
            if (_ui.IsQuickPanelVisible) _ui.RefreshQuickPanel();
            else if (on) _ui.FlashOsd(OsdKind.RefreshRate, Loc.T("osd.hz.on"),
                                      Loc.T("osd.hz.on.sub", _cfg.AcRefreshRate, _cfg.BatteryRefreshRate));
            else _ui.FlashOsd(OsdKind.RefreshRateOff, Loc.T("osd.hz.off"));
        };
        _controller.AutoBrightnessChanged = on =>
        {
            StateInvalidated?.Invoke(Contracts.SnapshotChangeFlags.Config);
            if (_ui.IsQuickPanelVisible) _ui.RefreshQuickPanel();
            else _ui.FlashOsd(on ? OsdKind.AutoBrightOn : OsdKind.AutoBrightOff,
                              Loc.T(on ? "osd.autobright.on" : "osd.autobright.off"));
        };
        _controller.RefreshRateFeatureChanged = () =>
        {
            StateInvalidated?.Invoke(Contracts.SnapshotChangeFlags.Config);
            _ui.ReloadQuickPanelModes();
        };
        _controller.OwlFeatureChanged = () =>
        {
            StateInvalidated?.Invoke(Contracts.SnapshotChangeFlags.Config);
            _ui.ReloadQuickPanelModes();
        };
        _controller.AwakeChanged = () =>
        {
            StateInvalidated?.Invoke(Contracts.SnapshotChangeFlags.Config | Contracts.SnapshotChangeFlags.State);
            if (_ui.IsQuickPanelVisible) _ui.RefreshQuickPanel();
            else _ui.FlashOsd(_cfg.Awake ? OsdKind.OwlOn : OsdKind.OwlOff,
                              Loc.T("panel.awake"), Loc.T(_cfg.Awake ? "osd.on" : "osd.off"));
        };
        _controller.LanguageChanged = () =>
        {
            StateInvalidated?.Invoke(Contracts.SnapshotChangeFlags.Config);
            RefreshTray();
            _ui.OnLanguageChanged();
        };
        _controller.FlyoutThemeChanged = () =>
        {
            StateInvalidated?.Invoke(Contracts.SnapshotChangeFlags.Config);
            _ui.OnFlyoutThemeChanged();
        };
        _controller.FirmwareFailed = () => UiDispatcher.Post(() =>
            _ui.FlashOsd(OsdKind.Error, Loc.T("osd.failed"), Loc.T("osd.failed.sub")));
        _controller.TouchpadToggled = b => UiDispatcher.Post(() =>
        {
            ExternalTouchpadStateObserved?.Invoke(b);
            if (_ui.IsQuickPanelVisible) _ui.RefreshQuickPanel();
            else _ui.FlashOsd(b ? OsdKind.TouchpadOn : OsdKind.TouchpadOff,
                              Loc.T(b ? "osd.touchpad.on" : "osd.touchpad.off"));
        });
        _controller.TouchscreenToggled = b => UiDispatcher.Post(() =>
        {
            ExternalTouchscreenStateObserved?.Invoke(b);
            if (_ui.IsQuickPanelVisible) _ui.RefreshQuickPanel();
            else _ui.FlashOsd(b ? OsdKind.TouchscreenOn : OsdKind.TouchscreenOff,
                              Loc.T(b ? "osd.touchscreen.on" : "osd.touchscreen.off"));
        });
    }

    private void AddStartMenuFromToast()
    {
        bool ok = AppController.ToggleStartMenu(true);
        _ui.ShowToast(6000, "Mi Manager",
            Loc.T(ok ? "toast.startmenu.added" : "toast.startmenu.failed"),
            ok ? ToastSeverity.Info : ToastSeverity.Warning);
    }

    private static string TrayText(PerfMode? mode)
    {
        string s = "Mi Manager";
        if (mode is PerfMode m && ModeUi.Key(m) is string key) s += " • " + Loc.T(key);
        if (PowerStatus.Read().BatteryPercent is int pct) s += $" • {pct}%";
        return s.Length <= 127 ? s : s[..127];
    }

    private void OnUserPref(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General || _disposed) return;
        _ = Task.Run(() => { if (!_disposed) _icon.ThemeChanged(); });
        UiDispatcher.Post(() =>
        {
            if (_disposed) return;
            FlyoutPalette.Apply(_cfg.FlyoutTheme);
            _ui.OnSystemThemeChanged();
        });
    }

    private void OnKey(byte code, byte value) => UiDispatcher.Post(() =>
    {
        if (_disposed) return;
        switch (KeyMap.FromConfig(_cfg).Kind(code))
        {
            case KeyKind.MiDown when IsNone(_cfg.MiHoldAction):
                _miInstantPressHandled = true;
                RunAction(_cfg.MiClickAction, _cfg.MiClickCommand);
                return;
            case KeyKind.MiUp when _miInstantPressHandled:
                _miInstantPressHandled = false;
                return;
            case KeyKind.Projection when value == 0 && _customActions.TryRun(_cfg.ProjKeyAction, _cfg.ProjKeyCommand):
                return;
            case KeyKind.Ai when _customActions.TryRun(_cfg.AiKeyAction, _cfg.AiKeyCommand):
                return;
            case KeyKind.Settings when !_ui.IsQuickPanelVisible && _customActions.TryRun(_cfg.SettingsKeyAction, _cfg.SettingsKeyCommand):
                return;
        }
        _router.Handle(code, value);
    });

    private void OnMicKey(byte value)
    {
        bool mute = value == 0;
        using (var mic = new MicControl())
            if (mic.Available) mic.SetMute(mute);
        _ui.FlashOsd(mute ? OsdKind.MicOff : OsdKind.MicOn, Loc.T(mute ? "osd.mic.off" : "osd.mic.on"));
    }

    private void OnFnLockKey(byte value)
    {
        if (_cfg.HiddenLockOsd.Contains(LockOsd.FnLock)) return;
        bool on = value != 0;
        _ui.FlashOsd(on ? OsdKind.FnLockOn : OsdKind.FnLockOff,
                     Loc.T("osd.fnlock"), Loc.T(on ? "osd.fnlock.on" : "osd.fnlock.off"));
    }

    private void OnBacklightKey(byte value)
    {
        bool isEco = _deviceState.LastKnownPerfMode == PerfMode.Eco || _shownMode == PerfMode.Eco;
        if (isEco)
        {
            // Ignore the automatic shutoff notification EC emits right as Eco mode activates
            if (value == 0x00 && Environment.TickCount64 - _lastEcoEnterTick < 800)
                return;
            _ui.FlashOsd(OsdKind.BacklightOff, Loc.T("osd.backlight"), ForkLoc.T("ext.osd.backlight.eco"));
            return;
        }

        string sub = value switch
        {
            0x00 => Loc.T("osd.off"),
            0x80 => Loc.T("osd.auto"),
            _ => Loc.T("osd.backlight.level", value * 10),
        };
        var kind = value switch
        {
            0x00 => OsdKind.BacklightOff,
            0x80 => OsdKind.BacklightAuto,
            <= 5 => OsdKind.BacklightMid,
            _ => OsdKind.Backlight,
        };
        _ui.FlashOsd(kind, Loc.T("osd.backlight"), sub);
    }

    private void OnProjectionWarningKey(byte value)
    {
        if (value == 2) WeakChargerOsd();
        else Log.Write($"Key: unknown projection/power value=0x{value:X2}");
    }

    private void OnRefreshRateKey(byte value)
    {
        Log.Write($"Key: refresh rate key value=0x{value:X2} — cycling");
        if (!_cfg.RefreshRateFeature)
        {
            Log.Write("Key: refresh rate management disabled — ignoring");
            return;
        }
        _ = CycleRefreshRateAsync();
    }

    private async Task CycleRefreshRateAsync()
    {
        try
        {
            int[]? chosen = _cfg.CycleRefreshRates?.ToArray();
            int? hz = await Task.Run(() => RefreshRate.Cycle(chosen)).ConfigureAwait(false);
            if (hz is not int current)
            {
                Log.Write("Key: refresh rate unchanged — internal panel inactive or modes unavailable");
                return;
            }
            UiDispatcher.Post(() =>
            {
                if (_disposed) return;
                bool changed = RefreshRate.RememberCycleForHold(_cfg, _power.IsOnline, current);
                if (changed)
                    StateInvalidated?.Invoke(Contracts.SnapshotChangeFlags.Config);
                Log.Write($"Key: internal panel refresh rate = {current} Hz");
                _ui.FlashOsd(OsdKind.RefreshRate, Loc.T("osd.hz", current));
            });
        }
        catch (Exception ex) { Log.Ex("RefreshRate.Cycle.key", ex); }
    }

    private void WeakChargerOsd()
    {
        Log.Write("Key: firmware reported weak power adapter");
        if (_cfg.ChargerWattsOsd)
            _ui.FlashOsd(OsdKind.Error, Loc.T("osd.charger.weak"));
        else
            _ui.ShowToast(8_000, "Mi Manager", Loc.T("osd.charger.weak"), ToastSeverity.Warning);
    }

    private void OnPerformanceKey(byte value)
    {
        var actual = Safe<PerfMode?>(() => _mifs.GetPerfMode(), null);
        Log.Write(ModeUi.EventLine(value, actual, _power.IsOnline));
        if (ModeUi.FromHotkeyValue(value) is not PerfMode announced) return;

        var mode = actual ?? announced;
        _controller.SyncPowerMode();

        var (accept, restore) = _hold.Firmware(mode, Environment.TickCount64, ProfileMode(_power.IsOnline));
        if (!accept)
        {
            if (restore is PerfMode back)
            {
                RestoreMode(back, mode);
            }
            else
            {
                UpdateObservedPerfMode(mode);
                RefreshTray();
                if (_ui.IsQuickPanelVisible) _ui.RefreshQuickPanel();
            }
            return;
        }

        if (mode == _shownMode) return;
        UpdateObservedPerfMode(mode);

        _cfg.RememberMode(mode);
        _energySaverSync.OnPerfModeChanged(mode);
        if (_ui.IsQuickPanelVisible) _ui.RefreshQuickPanel();
        else _ui.FlashOsd(ModeUi.Kind(mode), Loc.T(ModeUi.Key(mode) ?? "mode.auto"));
        RefreshTray();
    }

    private void ShowToggleOsd(OsdKind kind, string titleKey, bool? on = null) =>
        _ui.FlashOsd(kind, Loc.T(titleKey), on is bool state ? Loc.T(state ? "osd.on" : "osd.off") : null);

    private void ShowLockOsd(LockOsd lockKey, OsdKind kind, string titleKey, bool? on = null)
    {
        if (_cfg.HiddenLockOsd.Contains(lockKey)) return;
        ShowToggleOsd(kind, titleKey, on);
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock) _locked = true;
        else if (e.Reason == SessionSwitchReason.SessionUnlock) _locked = false;
    }

    private void OnPower(PowerModes mode)
    {
        if (mode is not (PowerModes.StatusChange or PowerModes.Resume)) return;
        bool online = PowerLine.IsOnline();
        bool isResume = mode == PowerModes.Resume;
        if (online == _lastOnline)
        {
            if (isResume)
            {
                _chargeLimit.Rearm();
                if (_cfg.TravelMode && online) _travel.Rearm();
                StateInvalidated?.Invoke(Contracts.SnapshotChangeFlags.State);
                RefreshTray();
                LogModeAfterPower(online);
            }
            return;
        }
        _lastOnline = online;

        if (_hold.PowerChanged(Environment.TickCount64) && _hold.Intended is PerfMode intended)
            _cfg.RememberMode(intended);

        if (_cfg.TravelMode)
        {
            if (!online) _controller.DisableTravel();
            else _travel.Rearm();
        }

        _chargeLimit.Rearm();
        _controller.ReloadModeVisibility();
        StateInvalidated?.Invoke(Contracts.SnapshotChangeFlags.State);
        RefreshTray();
        ShowPowerOsd(online);
        LogModeAfterPower(online);
    }

    private void UpdateObservedPerfMode(PerfMode? mode)
    {
        if (mode is not PerfMode m) return;
        bool changed = _deviceState.LastKnownPerfMode != m || _shownMode != m;
        if (m == PerfMode.Eco && _deviceState.LastKnownPerfMode != PerfMode.Eco)
            _lastEcoEnterTick = Environment.TickCount64;
        _shownMode = m;
        _deviceState.UpdatePerfMode(m);
        if (changed && !_disposed)
            StateInvalidated?.Invoke(Contracts.SnapshotChangeFlags.State);
    }

    private void LogModeAfterPower(bool online)
    {
        const int LaterMs = 3000;
        _ = Task.Run(async () =>
        {
            var right = Safe<PerfMode?>(() => _mifs.GetPerfMode(), null);
            await Task.Delay(LaterMs).ConfigureAwait(false);
            var later = Safe<PerfMode?>(() => _mifs.GetPerfMode(), null);
            Log.Write(ModeUi.PowerLine(online, right, later, LaterMs));
            if (_hold.Check(later, Environment.TickCount64, ProfileMode(online)) is PerfMode back)
            {
                RestoreMode(back, later);
            }
            else if (later is PerfMode observed)
            {
                UiDispatcher.Post(() =>
                {
                    if (_disposed) return;
                    UpdateObservedPerfMode(observed);
                    RefreshTray();
                });
            }
        });
    }

    private PerfMode? ProfileMode(bool online) =>
        _cfg.PowerProfiles ? (online ? _cfg.AcPerfMode : _cfg.BatteryPerfMode) : null;

    private void RestoreMode(PerfMode back, PerfMode? was) => _ = Task.Run(() =>
    {
        bool ok = Safe(() => _mifs.SetPerfMode(back), false);
        Log.Write(ModeUi.RestoreLine(was, back, ok));
        UiDispatcher.Post(() =>
        {
            if (_disposed) return;
            UpdateObservedPerfMode(ok ? back : was);
            RefreshTray();
            if (_ui.IsQuickPanelVisible) _ui.RefreshQuickPanel();
        });
    });

    private void ShowPowerOsd(bool online)
    {
        int? pct = PowerStatus.Read().BatteryPercent;
        string? sub = pct is int level ? Loc.T("osd.level", level) : null;

        if (_cfg.AutoRefreshRate &&
            RefreshRate.Resolve(online ? _cfg.AcRefreshRate : _cfg.BatteryRefreshRate) is int real)
        {
            string hz = Loc.T("osd.hz", real);
            sub = sub is null ? hz : $"{sub} • {hz}";
        }

        if (online)
        {
            // Run synchronous WMI wattage query off the UI thread before displaying the OSD.
            string? capturedSub = sub;
            _ = Task.Run(() =>
            {
                int watts = Safe(() => _mifs.GetAdapterWatts(), 0);
                UiDispatcher.Post(() =>
                {
                    if (_disposed) return;
                    bool isWeak = _cfg.WeakChargerWatts > 0 && watts > 0 && watts < _cfg.WeakChargerWatts;

                    // When charging OSD is disabled, stay silent unless the charger is under the user's weak-charger limit,
                    // in which case warn via a standard Windows notification (not an OSD).
                    if (!_cfg.ChargerWattsOsd)
                    {
                        if (isWeak)
                        {
                            string msg = $"{Loc.T("osd.charger.weak")} · {Loc.T("osd.charger.watts", watts)}";
                            _ui.ShowToast(8_000, "Mi Manager", msg, ToastSeverity.Warning);
                        }
                        return;
                    }

                    var badge = ChargeBadge.None;
                    string? note;
                    if (watts == 0) { badge = ChargeBadge.NoPd; note = Loc.T("osd.charger.nopd"); }
                    else
                    {
                        note = Loc.T("osd.charger.watts", watts);
                        if (isWeak) badge = ChargeBadge.Slow;
                    }

                    if (_cfg.TravelMode)
                        _ui.FlashOsd(OsdKind.Travel, Loc.T("osd.travel"), Append(Loc.T("osd.travel.sub", _cfg.TravelPercent()), note), badge);
                    else if (_cfg.ChargeCare)
                        _ui.FlashOsd(OsdKind.ChargingLimited, Loc.T("osd.charging.limited", _cfg.CarePercent()), Append(capturedSub, note), badge);
                    else
                        _ui.FlashOsd(OsdKind.Charging, Loc.T("osd.charging"), Append(capturedSub, note), badge);
                });
            });
            return;
        }
        else
        {
            _ui.FlashOsd(OsdKind.OnBattery, Loc.T("osd.onbattery"), sub);
        }
    }

    private static string? Append(string? a, string? b) => a is null ? b : b is null ? a : $"{a} • {b}";

    private static bool IsNone(string? action) =>
        string.Equals(action, "none", StringComparison.OrdinalIgnoreCase);

    public BatteryReport BatteryReportCached()
    {
        lock (_batLock)
        {
            if (_batteryCache is (var cached, var at) && Environment.TickCount64 - at < BatteryReportTtlMs)
                return cached;
            var r = BatteryInfo.Read();
            if (r.HealthPercent is null && Safe(() => _mifs.GetBatteryHealth(), (int?)null) is int soh && soh > 0)
                r = r with { HealthPercent = soh };
            _batteryCache = (r, Environment.TickCount64);
            return r;
        }
    }

    internal void SyncCopilotKey() => _copilotKey.Sync(_cfg.CopilotKeyAction);

    internal void RearmChargeLimit() => _chargeLimit.Rearm();

    internal void RecordOemServiceTransitionIfConfirmed(string name, bool on)
    {
        try
        {
            var actual = OemService.Read(name);
            bool confirmed = on
                ? actual.State is OemServiceState.Running or OemServiceState.Stopped && actual.StartType != OemStartType.Disabled
                : actual.StartType == OemStartType.Disabled;
            if (confirmed)
                _recoveryJournal.RecordOemServiceTransition(name, on, _cfg.OemServiceStartTypes);
        }
        catch (Exception ex) { Log.Ex("XiControlHost.RecordOemServiceTransition", ex); }
    }

    internal string? ReadFirmwareVersion(string module) => module switch
    {
        OemProtocol.TouchpadFirmware when _haptics is { } h =>
            DriverMatch.TouchpadCurrent(h.ReadControllerVersion(), h.ReadFirmwareVersion()),
        OemProtocol.PanelFirmware => PanelFirmware.ReadRomVersion(),
        _ => null,
    };

    internal void SetLockOsd(LockOsd lockKey, bool show)
    {
        if (show) _cfg.HiddenLockOsd.Remove(lockKey);
        else if (!_cfg.HiddenLockOsd.Contains(lockKey)) _cfg.HiddenLockOsd.Add(lockKey);
        _cfg.Save();
    }

    internal void PreviewOsd()
    {
        _ui.ApplyOsdSettings();
        _ui.FlashOsd(OsdKind.CapsLockOn, Loc.T("osd.capslock"), Loc.T("osd.on"));
    }

    internal void NotifyStateInvalidated(Contracts.SnapshotChangeFlags flags) =>
        StateInvalidated?.Invoke(flags);

    internal void RefreshWakeAttach(InstanceWake wake, bool showNow) => AttachWake(wake, showNow);

    private static T Safe<T>(Func<T> f, T fallback,
        [System.Runtime.CompilerServices.CallerMemberName] string caller = "")
    {
        try { return f(); }
        catch (Exception ex) { Log.Ex($"XiControlHost.{caller}", ex); return fallback; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _trayRefreshWriter.Dispose();
        _touchpadPinch.Pinched -= OnTouchpadPinched;
        _events.KeyPressed -= OnKey;

        try { _energySaverSync.RestoreOnShutdown(); } catch (Exception ex) { Log.Ex("XiControlHost.RestoreEnergySaver", ex); }

        if (Interlocked.Exchange(ref _controllerShutdownDone, 1) == 0)
            _controller.Shutdown();
        _touchpadPinch.Dispose();
        _modifierEdgeSliders.Dispose();
        _energySaverSync.Dispose();
        _deviceState.Dispose();
        _telemetryHub.Dispose();

        _power.PowerModeChanged -= OnPower;
        _power.SessionEnding -= OnSessionEnding;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.UserPreferenceChanged -= OnUserPref;

        _copilotKey.Dispose();
        _mi.Dispose();
        _provider.Dispose();
    }
}

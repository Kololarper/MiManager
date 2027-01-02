using MiManager.Contracts;
using MiManager.Diagnostics;
using MiManager.Extensions;
using MiManager.Host;
using MiManager.Localization;
using MiManager.Services;
using MiManager.SystemIntegration;
using MiManager.Ui;
using MiManager.WinUI.Helpers;
using MiManager.WinUI.Services;
using MiManager.WinUI.Tray;
using MiManager.WinUI.Views.Monitor;
using MiManager.WinUI.Views.Osd;
using MiManager.WinUI.Views.QuickPanel;
using MiManager.WinUI.Views.Settings;
using MiManager.Wmi;

namespace MiManager.WinUI;

/// <summary>
/// WinUI 3 shell coordinator driven strictly by <see cref="IHardwareBackend"/>, <see cref="DeviceStateStore"/>,
/// and GUI-local services (<see cref="UiPreferencesService"/>, <see cref="UpdateService"/>,
/// <see cref="OemDriverCatalogService"/>). Holds zero references to backend implementation internals.
/// </summary>
public sealed class WinUiShell : IShellNavigator, IDisposable
{
    public static readonly TimeSpan SettingsReclamationDelay = TimeSpan.FromSeconds(60);

    private readonly Win32NotifyIcon _tray = new(id: 1);
    private readonly IdleReclamationTimer _settingsReclaimer;
    private Win32TrayMenu? _trayMenu;
    private Win32TrayMetricIcon? _metricIcon;

    private IHardwareBackend? _backend;
    private DeviceStateStore? _store;
    private UiPreferencesService? _uiPrefs;
    private UpdateService? _updates;
    private OemDriverCatalogService? _drivers;
    private SettingsContext? _settingsCtx;

    private OsdManager? _osdManager;
    private QuickPanelWindow? _quickPanel;
    private SettingsWindow? _settings;
    private MonitorWindow? _monitor;
    private string _lastSettingsRoute = "home";
    private PerfMode? _lastTrayMode;
    private bool _lastTrayLight;
    private bool _trayIconSynced;
    private bool _disposed;

    public WinUiShell()
    {
        _settingsReclaimer = new IdleReclamationTimer(
            SettingsReclamationDelay,
            () => UiDispatcher.Post(ReclaimHiddenSettingsWindow));
    }

    public void AttachBackend(
        IHardwareBackend backend,
        DeviceStateStore store,
        UiPreferencesService uiPrefs,
        UpdateService updates,
        OemDriverCatalogService drivers)
    {
        _backend = backend;
        _store = store;
        _uiPrefs = uiPrefs;
        _updates = updates;
        _drivers = drivers;
        DiagnosticLogBuffer.Shared.VerboseEnabled = uiPrefs.Current.DebugModeEnabled;
        _settingsCtx = new SettingsContext(backend, store, uiPrefs, updates, drivers, this);

        // Central OSD coordinator owns keep-alive OSD windows + OS lock/mic watchers
        _osdManager = new OsdManager(store, uiPrefs, () => IsQuickPanelVisible);

        _trayMenu = new Win32TrayMenu(backend, store)
        {
            OpenQuickSettings = ToggleQuickPanel,
            ShowMonitor = ToggleMonitor,
            OpenSettings = () => OpenSettings(),
            ExitRequested = RequestExit,
            MonitorVisible = () => IsMonitorVisible,
            MonitorClickThrough = () => _monitor?.IsClickThrough == true,
            DisableMonitorClickThrough = () => _monitor?.SetClickThrough(false),
        };

        _backend.EventReceived += OnBackendEvent;
        _store.Changed += OnSnapshotChanged;
        _updates.MiManagerUpdateFound += OnMiManagerUpdateFound;
        ThemeService.AppThemeChanged += OnAppThemeChanged;

        // Sync GUI process Loc.Current and mirror cached language in extensions.json for WakeRunning() dialogs
        string initialLang = store.Current.Config.Language;
        if (!string.IsNullOrWhiteSpace(initialLang))
        {
            Loc.Current = initialLang;
            _uiPrefs.SetCachedLanguage(initialLang);
        }
        else
        {
            Loc.Current = UiPreferencesService.ReadCachedLanguageOrDefault();
        }

        _lastTrayLight = Theme.TaskbarIsLight();
        _lastTrayMode = store.Current.State.ActivePerfMode;
        _trayIconSynced = true;
        var initIcon = TrayIcons.ForMode(_lastTrayMode, _lastTrayLight);
        _tray.Show(initIcon.Handle, BuildTrayTooltip(store.Current));
        _tray.LeftClicked += ToggleQuickPanel;
        _tray.RightClicked += () => _trayMenu.ShowAtCursor();

        if (store.Current.Config.TrayMetricEnabled)
            ApplyTrayMetricSettings();
    }

    public void ScheduleStartupUpdateCheck()
    {
        if (_updates is null || _disposed) return;
        var updates = _updates;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            if (!_disposed)
                await updates.CheckMiManagerUpdatesAsync(force: false).ConfigureAwait(false);
        });
    }

    public bool IsQuickPanelVisible => _quickPanel?.IsFlyoutVisible == true;
    public bool IsMonitorVisible => _monitor?.IsWidgetVisible == true;

    public void ToggleQuickPanel()
    {
        if (_backend is null || _store is null || _uiPrefs is null || _disposed) return;
        _quickPanel ??= new QuickPanelWindow(_backend, _store, _uiPrefs, this);
        _quickPanel.Toggle();
    }

    public void RefreshQuickPanel() => _quickPanel?.RefreshUi();

    public void ReloadQuickPanelLayout() => _quickPanel?.ReloadModes();

    public void FlashSimulatedOsd(OsdKind kind, string title, string? subtitle = null) =>
        _osdManager?.ShowOsd(kind, title, subtitle, ChargeBadge.None, force: true);

    public void PreviewSliderOsd(EdgeLevel kind, int levelPercent) =>
        _osdManager?.PreviewSlider(kind, levelPercent);

    public void PreviewScrollLockOsd(bool isOn) =>
        _osdManager?.PreviewScrollLock(isOn);

    public void OpenSettings(string? route = null)
    {
        if (_settingsCtx is null || _disposed) return;
        _settingsReclaimer.Cancel();
        _quickPanel?.HideFlyout();
        if (_settings is null)
        {
            _settings = EnsureSettingsWindow();
            _settings.ShowTab(route ?? _lastSettingsRoute);
            return;
        }
        _settings.ShowTab(route);
    }

    public void RevealSettings()
    {
        if (_disposed) return;
        _settingsReclaimer.Cancel();
        if (_settings is { IsWindowVisible: true })
            _settings.Reveal();
        else
            OpenSettings();
    }

    private SettingsWindow EnsureSettingsWindow()
    {
        var win = new SettingsWindow(_settingsCtx!);
        win.HiddenToTray += () =>
        {
            if (!_disposed)
            {
                _lastSettingsRoute = win.ActiveRoute;
                _settingsReclaimer.Arm();
            }
        };
        win.ShownFromTray += () => _settingsReclaimer.Cancel();
        return win;
    }

    private void ReclaimHiddenSettingsWindow()
    {
        // Keep-alive _osdManager windows must remain live so WinUI's DispatcherQueue stays warm for tray/OSD/QuickPanel.
        if (_disposed || _settings is null || _settings.IsWindowVisible || _osdManager is null)
            return;

        _lastSettingsRoute = _settings.ActiveRoute;
        var target = _settings;
        _settings = null;
        target.CloseForReclamation();
        FluentIcons.ClearColorSourceCache();
        AppLog.Write("WinUiShell: reclaimed hidden SettingsWindow XAML tree after 60s idle");
    }

    public void ToggleMonitor()
    {
        if (_backend is null || _store is null || _uiPrefs is null || _disposed) return;
        _monitor ??= new MonitorWindow(
            _backend,
            _store,
            _uiPrefs,
            openQuickSettings: ToggleQuickPanel,
            openSettings: () => OpenSettings());
        _monitor.Toggle();
    }

    public void ApplyOsdSettings() => _osdManager?.ApplySettings();

    public void ApplyTrayMetricSettings()
    {
        if (_backend is null || _store is null || _disposed) return;
        if (!_store.Current.Config.TrayMetricEnabled)
        {
            _metricIcon?.Dispose();
            _metricIcon = null;
            return;
        }
        if (_metricIcon is null)
        {
            _metricIcon = new Win32TrayMetricIcon(_backend, _store, ToggleMonitor);
            _metricIcon.Start();
        }
        else
        {
            _metricIcon.SettingsChanged();
        }
    }

    public void RequestExit()
    {
        if (_disposed) return;
        App.ShutdownApp();
    }

    private void OnSnapshotChanged(BackendSnapshot snap, SnapshotChangeFlags flags)
    {
        if (_disposed) return;
        if ((flags & SnapshotChangeFlags.State) != 0)
        {
            UiDispatcher.Post(() =>
            {
                if (!_disposed)
                    SyncTrayFromSnapshot(snap);
            });
        }
        if ((flags & SnapshotChangeFlags.Config) != 0)
        {
            ApplyOsdSettings();
            ApplyTrayMetricSettings();
            if (!string.IsNullOrWhiteSpace(snap.Config.Language))
            {
                _uiPrefs?.SetCachedLanguage(snap.Config.Language);
                if (!string.Equals(Loc.Current, snap.Config.Language, StringComparison.OrdinalIgnoreCase))
                {
                    Loc.Current = snap.Config.Language;
                    UiDispatcher.Post(() =>
                    {
                        if (_disposed) return;
                        SyncTrayFromSnapshot(snap, forceTooltip: true);
                        _settings?.RefreshLocalization();
                        _quickPanel?.RefreshUi();
                        _monitor?.RefreshLocalizedLabels();
                    });
                }
            }
        }
    }

    private void OnAppThemeChanged() => UiDispatcher.Post(() =>
    {
        if (_disposed) return;
        ThemeService.InvalidateAccentCache();
        if (_store is not null)
            SyncTrayFromSnapshot(_store.Current, forceIcon: true);
        _trayMenu?.RefreshTheme();
        _metricIcon?.ThemeChanged();
        _quickPanel?.ApplyTheme();
        _osdManager?.ApplyTheme();
        _monitor?.ApplyTheme();
    });

    private void SyncTrayFromSnapshot(BackendSnapshot snap, bool forceIcon = false, bool forceTooltip = false)
    {
        var mode = snap.State.ActivePerfMode;
        bool light = Theme.TaskbarIsLight();
        if (!_trayIconSynced || forceIcon || mode != _lastTrayMode || light != _lastTrayLight)
        {
            _lastTrayMode = mode;
            _lastTrayLight = light;
            _trayIconSynced = true;
            var icon = TrayIcons.ForMode(mode, light);
            _tray.SetIcon(icon.Handle);
        }
        if (forceTooltip || snap.Revision > 0)
            _tray.SetTooltip(BuildTrayTooltip(snap));
    }

    private static string BuildTrayTooltip(BackendSnapshot snap)
    {
        var mode = snap.State.ActivePerfMode;
        string? modeText = mode is PerfMode pm && PerfModeInfo.LocalizationKey(pm) is string mk ? Loc.T(mk) : null;
        string? battText = snap.State.BatteryPercent is int pct ? $"{pct}%" : null;
        if (modeText is null && battText is null)
            return "Mi Manager";
        if (modeText is not null && battText is not null)
            return $"Mi Manager — {modeText} · {battText}";
        return $"Mi Manager — {modeText ?? battText}";
    }

    private void OnMiManagerUpdateFound(ReleaseInfo release) => UiDispatcher.Post(() =>
    {
        if (_disposed || _updates is null) return;
        _updates.MarkMiManagerReleaseNotified(release);
        _tray.ShowBalloon(
            Loc.T("toast.update.title"),
            Loc.T("toast.update.text", release.Tag),
            ToastSeverity.Info,
            () => DesktopLaunchService.OpenUrl(release.Url));
    });

    private void OnBackendEvent(BackendEvent evt)
    {
        if (_disposed) return;

        switch (evt)
        {
            case OsdRequestedEvent osd:
                UiDispatcher.Post(() =>
                {
                    if (_disposed) return;
                    _osdManager?.ShowOsd(osd.Kind, osd.Title, osd.Subtitle, osd.Badge, force: osd.ForceEvenIfQuickPanelOpen);
                });
                break;

            case EdgeLevelChangedEvent el:
                UiDispatcher.Post(() => { if (!_disposed) _osdManager?.ShowEdgeLevel(el.Kind, el.LevelPercent); });
                break;

            case EdgeLevelExternalChangeEvent ex:
                UiDispatcher.Post(() => { if (!_disposed) _osdManager?.HideEdgeLevelElsewhere(ex.Kind, ex.LevelPercent); });
                break;

            case TrayIconChangedEvent ti:
                UiDispatcher.Post(() =>
                {
                    if (_disposed) return;
                    _lastTrayMode = ti.Mode;
                    _lastTrayLight = ti.LightTaskbar;
                    _trayIconSynced = true;
                    var icon = TrayIcons.ForMode(ti.Mode, ti.LightTaskbar);
                    _tray.SetIcon(icon.Handle);
                });
                break;

            case TrayTooltipChangedEvent tt:
                UiDispatcher.Post(() => { if (!_disposed) _tray.SetTooltip(tt.Tooltip); });
                break;

            case ToastRequestedEvent toast:
                UiDispatcher.Post(() =>
                {
                    if (_disposed) return;
                    Action? onClick = toast.ClickAction switch
                    {
                        ToastClickAction.EnableStartMenuShortcut => () =>
                        {
                            if (_backend is not null)
                                _ = _backend.ExecuteAsync(new SetStartMenuShortcutCommand(true));
                        },
                        ToastClickAction.OpenUrl when !string.IsNullOrWhiteSpace(toast.ActionUrl) =>
                            () => DesktopLaunchService.OpenUrl(toast.ActionUrl!),
                        _ => null,
                    };
                    _tray.ShowBalloon(toast.Title, toast.Message, toast.Severity, onClick);
                });
                break;

            case ShellActionRequestedEvent sa:
                UiDispatcher.Post(() =>
                {
                    if (_disposed) return;
                    switch (sa.Action)
                    {
                        case ShellActionKind.ToggleQuickPanel:
                            ToggleQuickPanel();
                            break;
                        case ShellActionKind.RevealSettings:
                            RevealSettings();
                            break;
                        case ShellActionKind.OpenSettingsRoute:
                            OpenSettings(sa.Route);
                            break;
                        case ShellActionKind.ToggleMonitor:
                            ToggleMonitor();
                            break;
                        case ShellActionKind.LaunchCustomCommand:
                            DesktopLaunchService.LaunchCustomCommand(sa.CommandText);
                            break;
                    }
                });
                break;

            case SystemThemeChangedEvent:
                UiDispatcher.Post(() =>
                {
                    if (_disposed) return;
                    ThemeService.InvalidateAccentCache();
                    ThemeService.NotifyAppThemeChanged();
                });
                break;

            case FlyoutThemeChangedEvent:
                UiDispatcher.Post(() =>
                {
                    if (_disposed) return;
                    _quickPanel?.ApplyTheme();
                    _osdManager?.ApplyTheme();
                    _monitor?.ApplyTheme();
                });
                break;

            case LanguageChangedEvent:
                UiDispatcher.Post(() =>
                {
                    if (_disposed) return;
                    if (_store?.Current.Config.Language is { Length: > 0 } lang)
                        Loc.Current = lang;
                    _settings?.RefreshLocalization();
                    _quickPanel?.RefreshUi();
                    _monitor?.RefreshLocalizedLabels();
                });
                break;

            case ExitRequestedEvent:
                UiDispatcher.Post(RequestExit);
                break;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _settingsReclaimer.Dispose();

        if (_backend is not null)
            _backend.EventReceived -= OnBackendEvent;
        if (_store is not null)
            _store.Changed -= OnSnapshotChanged;
        if (_updates is not null)
            _updates.MiManagerUpdateFound -= OnMiManagerUpdateFound;
        ThemeService.AppThemeChanged -= OnAppThemeChanged;

        _metricIcon?.Dispose();
        _metricIcon = null;

        _tray.Dispose();
        _trayMenu?.Dispose();
        TrayIcons.DisposeAll();

        try { _quickPanel?.CloseForShutdown(); } catch { /* ignore */ }
        try { _settings?.CloseForShutdown(); } catch { /* ignore */ }
        try { _monitor?.CloseForShutdown(); } catch { /* ignore */ }
        try { _osdManager?.CloseForShutdown(); } catch { /* ignore */ }
    }
}

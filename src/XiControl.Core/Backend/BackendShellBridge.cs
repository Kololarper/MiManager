using XiControl.Contracts;
using XiControl.Host;
using XiControl.Ui;
using XiControl.Wmi;

namespace XiControl.Backend;

/// <summary>
/// Adapts internal <see cref="IShellUi"/> callbacks from <see cref="XiControlHost"/> into
/// typed, IPC-ready <see cref="BackendEvent"/> records on <see cref="InProcessHardwareBackend"/>.
/// Never holds any reference to WinUI windows or controls.
/// </summary>
internal sealed class BackendShellBridge : IShellUi
{
    private readonly Func<long> _nextSeq;
    private readonly Action<BackendEvent> _emit;
    private readonly Action<SnapshotChangeFlags> _invalidate;
    private volatile bool _quickPanelVisible;

    public bool IsQuickPanelVisible => _quickPanelVisible;
    public bool IsMonitorVisible { get; set; }

    public BackendShellBridge(
        Func<long> nextSeq,
        Action<BackendEvent> emit,
        Action<SnapshotChangeFlags> invalidate)
    {
        _nextSeq = nextSeq;
        _emit = emit;
        _invalidate = invalidate;
    }

    public void UpdateSurfaceState(UiSurfaceState state) =>
        _quickPanelVisible = state.QuickPanelOpen;

    public void ToggleQuickPanel() =>
        _emit(new ShellActionRequestedEvent(_nextSeq(), ShellActionKind.ToggleQuickPanel));

    public void RefreshQuickPanel() =>
        _invalidate(SnapshotChangeFlags.State | SnapshotChangeFlags.Config);

    public void ReloadQuickPanelModes() =>
        _invalidate(SnapshotChangeFlags.State | SnapshotChangeFlags.Config);

    public void OpenSettings(string? tabKey = null) =>
        _emit(new ShellActionRequestedEvent(_nextSeq(), ShellActionKind.OpenSettingsRoute, Route: tabKey));

    public void RevealSettings() =>
        _emit(new ShellActionRequestedEvent(_nextSeq(), ShellActionKind.RevealSettings));

    public void ShowMonitor() =>
        _emit(new ShellActionRequestedEvent(_nextSeq(), ShellActionKind.ToggleMonitor));

    public void ToggleMonitor() =>
        _emit(new ShellActionRequestedEvent(_nextSeq(), ShellActionKind.ToggleMonitor));

    public void FlashOsd(OsdKind kind, string title, string? subtitle = null, ChargeBadge badge = ChargeBadge.None) =>
        _emit(new OsdRequestedEvent(_nextSeq(), kind, title, subtitle, badge));

    public void ShowEdgeLevel(EdgeLevel kind, int level) =>
        _emit(new EdgeLevelChangedEvent(_nextSeq(), kind, level));

    public void HideEdgeLevelElsewhere(EdgeLevel kind, int level) =>
        _emit(new EdgeLevelExternalChangeEvent(_nextSeq(), kind, level));

    public void ApplyOsdSettings() =>
        _invalidate(SnapshotChangeFlags.Config);

    public void UpdateTrayIcon(PerfMode? mode, bool lightTaskbar) =>
        _emit(new TrayIconChangedEvent(_nextSeq(), mode, lightTaskbar));

    public void UpdateTrayTooltip(string tooltip) =>
        _emit(new TrayTooltipChangedEvent(_nextSeq(), tooltip));

    public void ApplyTrayMetricSettings() =>
        _invalidate(SnapshotChangeFlags.Config);

    public void ShowToast(int durationMs, string title, string message, ToastSeverity severity = ToastSeverity.None, Action? onClick = null) =>
        _emit(new ToastRequestedEvent(_nextSeq(), durationMs, title, message, severity));

    public void OnSystemThemeChanged() =>
        _emit(new SystemThemeChangedEvent(_nextSeq()));

    public void OnFlyoutThemeChanged() =>
        _emit(new FlyoutThemeChangedEvent(_nextSeq()));

    public void OnLanguageChanged() =>
        _emit(new LanguageChangedEvent(_nextSeq()));

    public void RequestExit() =>
        _emit(new ExitRequestedEvent(_nextSeq()));
}

using XiControl.Ui;
using XiControl.Wmi;

namespace XiControl.Host;

public enum ToastSeverity { None, Info, Warning, Error }

/// <summary>
/// Frontend UI contract implemented by WinUI 3 shell. Decouples all hardware/controller orchestration
/// in <see cref="XiControlHost"/> from any UI framework.
/// </summary>
internal interface IShellUi
{
    bool IsQuickPanelVisible { get; }
    void ToggleQuickPanel();
    void RefreshQuickPanel();
    void ReloadQuickPanelModes();

    void OpenSettings(string? tabKey = null);
    void RevealSettings();

    bool IsMonitorVisible { get; }
    void ShowMonitor();
    void ToggleMonitor();

    void FlashOsd(OsdKind kind, string title, string? subtitle = null, ChargeBadge badge = ChargeBadge.None);
    void ShowEdgeLevel(EdgeLevel kind, int level);
    void HideEdgeLevelElsewhere(EdgeLevel kind, int level);
    void ApplyOsdSettings();

    void UpdateTrayIcon(PerfMode? mode, bool lightTaskbar);
    void UpdateTrayTooltip(string tooltip);
    void ApplyTrayMetricSettings();
    void ShowToast(int durationMs, string title, string message, ToastSeverity severity = ToastSeverity.None, Action? onClick = null);

    void OnSystemThemeChanged();
    void OnFlyoutThemeChanged();
    void OnLanguageChanged();
    void RequestExit();
}

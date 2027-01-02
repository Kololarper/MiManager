namespace MiManager.WinUI.Services;

/// <summary>
/// Navigation abstraction replacing static <c>App.Shell</c> back-references across Settings pages and QuickPanel.
/// </summary>
public interface IShellNavigator
{
    bool IsMonitorVisible { get; }
    void ToggleQuickPanel();
    void ToggleMonitor();
    void OpenSettings(string? route = null);
    void ReloadQuickPanelLayout();
    void FlashSimulatedOsd(MiManager.Ui.OsdKind kind, string title, string? subtitle = null);
    void PreviewSliderOsd(MiManager.Ui.EdgeLevel kind, int levelPercent);
    void PreviewScrollLockOsd(bool isOn);
    void RequestExit();
}

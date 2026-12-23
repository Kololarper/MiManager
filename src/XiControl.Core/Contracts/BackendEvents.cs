using System.Text.Json.Serialization;
using XiControl.Host;
using XiControl.Ui;
using XiControl.Wmi;

namespace XiControl.Contracts;

public enum ToastClickAction
{
    None = 0,
    EnableStartMenuShortcut,
    OpenUrl,
}

public enum ShellActionKind
{
    ToggleQuickPanel,
    RevealSettings,
    OpenSettingsRoute,
    ToggleMonitor,
    LaunchCustomCommand,
}

/// <summary>
/// Closed, strongly typed, source-gen JSON serializable unsolicited event stream emitted from backend to GUI.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$evt")]
[JsonDerivedType(typeof(SnapshotChangedEvent), "snapshot_changed")]
[JsonDerivedType(typeof(OsdRequestedEvent), "osd_requested")]
[JsonDerivedType(typeof(EdgeLevelChangedEvent), "edge_level_changed")]
[JsonDerivedType(typeof(EdgeLevelExternalChangeEvent), "edge_level_external")]
[JsonDerivedType(typeof(TrayIconChangedEvent), "tray_icon_changed")]
[JsonDerivedType(typeof(TrayTooltipChangedEvent), "tray_tooltip_changed")]
[JsonDerivedType(typeof(ToastRequestedEvent), "toast_requested")]
[JsonDerivedType(typeof(ShellActionRequestedEvent), "shell_action_requested")]
[JsonDerivedType(typeof(SystemThemeChangedEvent), "system_theme_changed")]
[JsonDerivedType(typeof(FlyoutThemeChangedEvent), "flyout_theme_changed")]
[JsonDerivedType(typeof(LanguageChangedEvent), "language_changed")]
[JsonDerivedType(typeof(ExitRequestedEvent), "exit_requested")]
public abstract record BackendEvent(long SequenceId);

public sealed record SnapshotChangedEvent(
    long SequenceId,
    BackendSnapshot Snapshot,
    SnapshotChangeFlags ChangedDomains) : BackendEvent(SequenceId);

public sealed record OsdRequestedEvent(
    long SequenceId,
    OsdKind Kind,
    string Title,
    string? Subtitle = null,
    ChargeBadge Badge = ChargeBadge.None,
    bool ForceEvenIfQuickPanelOpen = false) : BackendEvent(SequenceId);

public sealed record EdgeLevelChangedEvent(
    long SequenceId,
    EdgeLevel Kind,
    int LevelPercent) : BackendEvent(SequenceId);

public sealed record EdgeLevelExternalChangeEvent(
    long SequenceId,
    EdgeLevel Kind,
    int LevelPercent) : BackendEvent(SequenceId);

public sealed record TrayIconChangedEvent(
    long SequenceId,
    PerfMode? Mode,
    bool LightTaskbar) : BackendEvent(SequenceId);

public sealed record TrayTooltipChangedEvent(
    long SequenceId,
    string Tooltip) : BackendEvent(SequenceId);

public sealed record ToastRequestedEvent(
    long SequenceId,
    int DurationMs,
    string Title,
    string Message,
    ToastSeverity Severity,
    ToastClickAction ClickAction = ToastClickAction.None,
    string? ActionUrl = null) : BackendEvent(SequenceId);

public sealed record ShellActionRequestedEvent(
    long SequenceId,
    ShellActionKind Action,
    string? Route = null,
    string? CommandText = null) : BackendEvent(SequenceId);

public sealed record SystemThemeChangedEvent(long SequenceId) : BackendEvent(SequenceId);
public sealed record FlyoutThemeChangedEvent(long SequenceId) : BackendEvent(SequenceId);
public sealed record LanguageChangedEvent(long SequenceId) : BackendEvent(SequenceId);
public sealed record ExitRequestedEvent(long SequenceId) : BackendEvent(SequenceId);

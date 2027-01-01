using System.Collections.Immutable;
using System.Text.Json.Serialization;
using XiControl.SystemIntegration;
using XiControl.Ui;
using XiControl.Wmi;

namespace XiControl.Contracts;

public enum HardwareErrorCode
{
    None = 0,
    HardwareUnavailable,
    FirmwareRejected,
    AccessDenied,
    InvalidArgument,
    OperationBusy,
    TimedOut,
    BackendDisposed,
    UnexpectedError,
}

public readonly record struct HardwareCommandResult(
    bool Succeeded,
    HardwareErrorCode ErrorCode,
    string? ErrorDetail,
    long ResultingRevision)
{
    public static HardwareCommandResult Ok(long revision) =>
        new(true, HardwareErrorCode.None, null, revision);

    public static HardwareCommandResult Fail(HardwareErrorCode code, long revision, string? detail = null) =>
        new(false, code, detail, revision);
}

public enum KeySlot
{
    MiClick,
    MiDouble,
    MiHold,
    SettingsKey,
    AiKey,
    ProjectionKey,
    CopilotKey,
}

/// <summary>
/// Closed, strongly typed, source-gen JSON serializable hardware and configuration command hierarchy.
/// Zero raw WMI invocation or arbitrary shell execution commands are permitted.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$cmd")]
[JsonDerivedType(typeof(SetUserBrightnessCommand), "set_user_brightness")]
[JsonDerivedType(typeof(SetPerfModeCommand), "set_perf_mode")]
[JsonDerivedType(typeof(CyclePerfModeCommand), "cycle_perf_mode")]
[JsonDerivedType(typeof(SetChargeCareCommand), "set_charge_care")]
[JsonDerivedType(typeof(ToggleChargeCareCommand), "toggle_charge_care")]
[JsonDerivedType(typeof(SetCareLimitCommand), "set_care_limit")]
[JsonDerivedType(typeof(SetTravelModeCommand), "set_travel_mode")]
[JsonDerivedType(typeof(SetTravelLimitCommand), "set_travel_limit")]
[JsonDerivedType(typeof(SetTravelOptionsCommand), "set_travel_options")]
[JsonDerivedType(typeof(SetSoftChargeOptionsCommand), "set_soft_charge_options")]
[JsonDerivedType(typeof(SetChargerOsdOptionsCommand), "set_charger_osd_options")]
[JsonDerivedType(typeof(SetEnergySaverCommand), "set_energy_saver")]
[JsonDerivedType(typeof(SetEnergySaverEcoSyncCommand), "set_energy_saver_eco_sync")]
[JsonDerivedType(typeof(SetModeVisibilityCommand), "set_mode_visibility")]
[JsonDerivedType(typeof(SetStartStrategyCommand), "set_start_strategy")]
[JsonDerivedType(typeof(SetProfileModeCommand), "set_profile_mode")]
[JsonDerivedType(typeof(SetWindowsPowerModeSyncCommand), "set_windows_power_mode_sync")]
[JsonDerivedType(typeof(SetTemperatureDomainCommand), "set_temperature_domain")]
[JsonDerivedType(typeof(SetBrightnessCapCommand), "set_brightness_cap")]
[JsonDerivedType(typeof(SetRememberBrightnessCommand), "set_remember_brightness")]
[JsonDerivedType(typeof(SetAutoBrightnessCommand), "set_auto_brightness")]
[JsonDerivedType(typeof(SetAutoBrightnessOptionsCommand), "set_auto_brightness_options")]
[JsonDerivedType(typeof(SetBrightnessCurveCommand), "set_brightness_curve")]
[JsonDerivedType(typeof(ResetBrightnessCurveCommand), "reset_brightness_curve")]
[JsonDerivedType(typeof(SetRefreshRateFeatureCommand), "set_refresh_rate_feature")]
[JsonDerivedType(typeof(SetAutoRefreshRateCommand), "set_auto_refresh_rate")]
[JsonDerivedType(typeof(SetHoldRefreshRateCommand), "set_hold_refresh_rate")]
[JsonDerivedType(typeof(SetRefreshRatesCommand), "set_refresh_rates")]
[JsonDerivedType(typeof(SetCycleRefreshRateCommand), "set_cycle_refresh_rate")]
[JsonDerivedType(typeof(ToggleTouchpadCommand), "toggle_touchpad")]
[JsonDerivedType(typeof(SetTouchpadFeatureCommand), "set_touchpad_feature")]
[JsonDerivedType(typeof(ToggleTouchscreenCommand), "toggle_touchscreen")]
[JsonDerivedType(typeof(SetTouchscreenFeatureCommand), "set_touchscreen_feature")]
[JsonDerivedType(typeof(ToggleAwakeCommand), "toggle_awake")]
[JsonDerivedType(typeof(SetOwlFeatureCommand), "set_owl_feature")]
[JsonDerivedType(typeof(SetFiveFingerPinchCommand), "set_five_finger_pinch")]
[JsonDerivedType(typeof(SetTouchpadDeadZoneCommand), "set_touchpad_dead_zone")]
[JsonDerivedType(typeof(SetTouchpadEdgeSlidersCommand), "set_touchpad_edge_sliders")]
[JsonDerivedType(typeof(SetTouchpadHapticsCommand), "set_touchpad_haptics")]
[JsonDerivedType(typeof(SetTouchpadHeavyPressCommand), "set_touchpad_heavy_press")]
[JsonDerivedType(typeof(SetKeyBindingCommand), "set_key_binding")]
[JsonDerivedType(typeof(SetAutoStartCommand), "set_auto_start")]
[JsonDerivedType(typeof(SetPanelProfileCommand), "set_panel_profile")]
[JsonDerivedType(typeof(SetStartMenuShortcutCommand), "set_start_menu_shortcut")]
[JsonDerivedType(typeof(SetCheckUpdatesEnabledCommand), "set_check_updates_enabled")]
[JsonDerivedType(typeof(SetDiagnosticLoggingCommand), "set_diagnostic_logging")]
[JsonDerivedType(typeof(SetOemServiceStateCommand), "set_oem_service_state")]
[JsonDerivedType(typeof(SetLanguageCommand), "set_language")]
[JsonDerivedType(typeof(SetFlyoutThemeCommand), "set_flyout_theme")]
[JsonDerivedType(typeof(SetOsdPreferencesCommand), "set_osd_preferences")]
[JsonDerivedType(typeof(PreviewOsdCommand), "preview_osd")]
[JsonDerivedType(typeof(SetTrayMetricPreferencesCommand), "set_tray_metric_preferences")]
[JsonDerivedType(typeof(RefreshHardwareStateCommand), "refresh_hardware_state")]
[JsonDerivedType(typeof(RedetectHardwareCapabilitiesCommand), "redetect_capabilities")]
public abstract record HardwareCommand;

public sealed record SetUserBrightnessCommand(int Percent) : HardwareCommand;
public sealed record SetPerfModeCommand(PerfMode Mode) : HardwareCommand;
public sealed record CyclePerfModeCommand() : HardwareCommand;
public sealed record SetChargeCareCommand(bool Enabled) : HardwareCommand;
public sealed record ToggleChargeCareCommand() : HardwareCommand;
public sealed record SetCareLimitCommand(int Percent) : HardwareCommand;
public sealed record SetTravelModeCommand(bool Enabled) : HardwareCommand;
public sealed record SetTravelLimitCommand(int Percent) : HardwareCommand;
public sealed record SetTravelOptionsCommand(
    bool? TravelSound = null,
    string? TravelSoundFile = null,
    bool UpdateTravelSoundFile = false,
    bool? TravelLockSound = null,
    bool? TravelLockToast = null) : HardwareCommand;
public sealed record SetSoftChargeOptionsCommand(
    bool? Enabled = null,
    int? LimitPercent = null,
    bool? AlertSound = null) : HardwareCommand;
public sealed record SetChargerOsdOptionsCommand(
    bool? ShowWattsOsd = null,
    int? WeakChargerWatts = null) : HardwareCommand;
public sealed record SetEnergySaverCommand(bool Enabled) : HardwareCommand;
public sealed record SetEnergySaverEcoSyncCommand(bool Enabled) : HardwareCommand;
public sealed record SetModeVisibilityCommand(PerfMode Mode, bool Visible, bool ForAc) : HardwareCommand;
public sealed record SetStartStrategyCommand(StartStrategy Strategy) : HardwareCommand;
public sealed record SetProfileModeCommand(bool ForAc, PerfMode? Mode) : HardwareCommand;
public sealed record SetWindowsPowerModeSyncCommand(bool Enabled) : HardwareCommand;
public sealed record SetTemperatureDomainCommand(int? DomainIndex) : HardwareCommand;
public sealed record SetBrightnessCapCommand(bool? Enabled = null, int? AcCap = null, int? BatteryCap = null) : HardwareCommand;
public sealed record SetRememberBrightnessCommand(bool Enabled) : HardwareCommand;
public sealed record SetAutoBrightnessCommand(bool Enabled) : HardwareCommand;
public sealed record SetAutoBrightnessOptionsCommand(
    bool? Learning = null,
    string? RevertMode = null,
    bool UpdateRevertMode = false,
    int? MedianSec = null) : HardwareCommand;
public sealed record SetBrightnessCurveCommand(bool ForAc, ImmutableArray<BrightnessCurvePointDto> Points) : HardwareCommand;
public sealed record ResetBrightnessCurveCommand() : HardwareCommand;
public sealed record SetRefreshRateFeatureCommand(bool Enabled) : HardwareCommand;
public sealed record SetAutoRefreshRateCommand(bool Enabled) : HardwareCommand;
public sealed record SetHoldRefreshRateCommand(bool Enabled) : HardwareCommand;
public sealed record SetRefreshRatesCommand(int AcHz, int BatteryHz) : HardwareCommand;
public sealed record SetCycleRefreshRateCommand(int Hz, bool Included) : HardwareCommand;
public sealed record ToggleTouchpadCommand() : HardwareCommand;
public sealed record SetTouchpadFeatureCommand(bool? Enabled = null, bool? KeepOff = null) : HardwareCommand;
public sealed record ToggleTouchscreenCommand() : HardwareCommand;
public sealed record SetTouchscreenFeatureCommand(bool? Enabled = null, bool? KeepOff = null) : HardwareCommand;
public sealed record ToggleAwakeCommand() : HardwareCommand;
public sealed record SetOwlFeatureCommand(bool Enabled) : HardwareCommand;
public sealed record SetFiveFingerPinchCommand(bool Enabled) : HardwareCommand;
public sealed record SetTouchpadDeadZoneCommand(bool? Enabled = null, int? SizeMm = null) : HardwareCommand;
public sealed record SetTouchpadEdgeSlidersCommand(
    bool? Enabled = null,
    int? WidthMm = null,
    int? SwipesPerRange = null,
    bool? Swap = null,
    bool? ShowLevelOsd = null,
    bool? EdgeHaptics = null,
    int? EdgeHapticsMs = null,
    string? Modifier = null) : HardwareCommand;
public sealed record SetTouchpadHapticsCommand(
    HapticsVibration? Vibration = null,
    int? Pressure = null,
    int? SlideStrength = null) : HardwareCommand;
public sealed record SetTouchpadHeavyPressCommand(
    string? ActionId = null,
    string? Command = null,
    bool UpdateCommand = false) : HardwareCommand;
public sealed record SetKeyBindingCommand(
    KeySlot Slot,
    string? ActionId = null,
    string? Command = null,
    bool UpdateCommand = false) : HardwareCommand;
public sealed record SetAutoStartCommand(bool Enabled, bool? HardwareOnly = null) : HardwareCommand;
public sealed record SetPanelProfileCommand(string ProfileId) : HardwareCommand;
public sealed record SetStartMenuShortcutCommand(bool Enabled) : HardwareCommand;
public sealed record SetCheckUpdatesEnabledCommand(bool Enabled) : HardwareCommand;
public sealed record SetDiagnosticLoggingCommand(bool Enabled) : HardwareCommand;
public sealed record SetOemServiceStateCommand(string ServiceName, bool Enabled) : HardwareCommand;
public sealed record SetLanguageCommand(string Culture) : HardwareCommand;
public sealed record SetFlyoutThemeCommand(string? Theme) : HardwareCommand;
public sealed record SetOsdPreferencesCommand(
    OsdPosition? Position = null,
    int? DurationMs = null,
    int? TransparencyPercent = null,
    LockOsd? ToggleLockKey = null,
    bool? ShowLockOsd = null) : HardwareCommand;
public sealed record PreviewOsdCommand() : HardwareCommand;
public sealed record SetTrayMetricPreferencesCommand(
    bool? Enabled = null,
    string? Kind = null,
    int? PeriodSec = null) : HardwareCommand;
public sealed record RefreshHardwareStateCommand(bool SyncCareFromFirmware = true) : HardwareCommand;
public sealed record RedetectHardwareCapabilitiesCommand() : HardwareCommand;

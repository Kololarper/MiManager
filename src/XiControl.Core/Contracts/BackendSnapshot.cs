using System.Collections.Immutable;
using XiControl.SystemIntegration;
using XiControl.Ui;
using XiControl.Wmi;

namespace XiControl.Contracts;

[Flags]
public enum SnapshotChangeFlags
{
    None = 0,
    Capabilities = 1 << 0,
    State = 1 << 1,
    Config = 1 << 2,
    All = Capabilities | State | Config,
}

/// <summary>Non-blocking UI surface visibility hint pushed from GUI to backend.</summary>
public readonly record struct UiSurfaceState(bool QuickPanelOpen);

/// <summary>Static or infrequently changing hardware and OS capabilities.</summary>
public sealed record CapabilitiesSnapshot
{
    public bool HasMifsInterface { get; init; }
    public string? DeviceModelLine { get; init; }
    public string? BiosVersionLine { get; init; }
    public string? RawBiosVersion { get; init; }
    public string? ProductCode { get; init; }
    public string? SerialMasked { get; init; }
    public string? SerialFull { get; init; }
    public bool IsPortableMode { get; init; }
    public string DataDirectoryPath { get; init; } = "";
    public string ConfigFilePath { get; init; } = "";
    public string PrettyConfigFilePath { get; init; } = "";
    public string LogFilePath { get; init; } = "";
    public string PrettyLogFilePath { get; init; } = "";
    public bool HasTouchpadToggle { get; init; }
    public bool HasTouchpadEdges { get; init; }
    public bool HasTouchpadHaptics { get; init; }
    public bool HasTouchscreenToggle { get; init; }
    public bool HasAmbientLightSensor { get; init; }
    public bool HasBrightnessControl { get; init; }
    public bool HasNpuTelemetry { get; init; }
    public string PanelId { get; init; } = "";
    public bool HasPanel3DLut { get; init; }
    public ImmutableArray<int> ChargeCarePresets { get; init; } = [80, 70, 60, 50, 40];
    public ImmutableArray<int> SupportedRefreshRatesHz { get; init; } = [];
    public ImmutableArray<LanguageOption> AvailableLanguages { get; init; } = [];
    public bool? PrecisionTouchpadAapDisabled { get; init; }
    public bool PowerModeSyncBlockedByOemService { get; init; }
    public HardwareCapabilityReport? FeatureCapabilities { get; init; }

    /// <summary>
    /// Returns the detected <see cref="FeatureSupportState"/> for a capability, defaulting to
    /// <see cref="FeatureSupportState.Unknown"/> when detection has not completed yet.
    /// Unknown is never automatically treated as Unsupported.
    /// </summary>
    public FeatureSupportState GetFeatureState(Func<HardwareCapabilityReport, FeatureSupportState> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        return FeatureCapabilities is { } report ? selector(report) : FeatureSupportState.Unknown;
    }

    /// <summary>
    /// Resolves a capability's effective state after applying optional Developer Options overrides
    /// (<c>ForceEnabled</c> / <c>ForceDisabled</c>). Overrides never bypass the mandatory
    /// Bitland <c>MiCommonInterface</c> compatibility check.
    /// </summary>
    public (FeatureSupportState State, bool IsOverridden) ResolveFeature(
        string capabilityKey,
        Func<HardwareCapabilityReport, FeatureSupportState> selector,
        IReadOnlyDictionary<string, string>? overrides)
    {
        ArgumentNullException.ThrowIfNull(selector);
        if (overrides is not null && overrides.TryGetValue(capabilityKey, out string? raw))
        {
            if (string.Equals(raw, "ForceEnabled", StringComparison.OrdinalIgnoreCase))
                return (FeatureSupportState.Supported, true);
            if (string.Equals(raw, "ForceDisabled", StringComparison.OrdinalIgnoreCase))
                return (FeatureSupportState.Unsupported, true);
        }
        return (GetFeatureState(selector), false);
    }

    public static CapabilitiesSnapshot Empty { get; } = new();
}

/// <summary>Dynamic live hardware/OS state projected into GUI.</summary>
public sealed record HardwareStateSnapshot
{
    public PerfMode? ActivePerfMode { get; init; }
    public ImmutableArray<PerfMode> VisiblePerfModes { get; init; } = [];
    public bool IsAcOnline { get; init; }
    public int? BatteryPercent { get; init; }
    public int AdapterWatts { get; init; }
    public bool IsEnergySaverActive { get; init; }
    public int? ScreenBrightnessPercent { get; init; }
    public bool IsAdaptiveBrightnessEnabledInWindows { get; init; }
    public float CurrentAmbientLux { get; init; } = float.NaN;
    public bool? IsTouchpadEnabled { get; init; }
    public bool? IsTouchscreenEnabled { get; init; }
    public bool IsAutoStartEnabled { get; init; }
    public bool IsAutoStartHardwareOnly { get; init; }
    public string ActivePanelProfile { get; init; } = "native";
    public bool IsStartMenuShortcutPresent { get; init; }
    public TouchpadHapticsSnapshot? TouchpadHaptics { get; init; }
    public ImmutableArray<OemServiceSnapshot> OemServices { get; init; } = [];

    public static HardwareStateSnapshot Empty { get; } = new();
}

/// <summary>Immutable projection of all user-facing hardware and guard configuration.</summary>
public sealed record HardwareConfigSnapshot
{
    // Battery & Charging
    public bool ChargeCareEnabled { get; init; }
    public int CareLimitPercent { get; init; } = 80;
    public bool ChargeLimitUnsupported { get; init; }
    public bool TravelModeEnabled { get; init; }
    public int TravelLimitPercent { get; init; } = 100;
    public ImmutableArray<int> AvailableTravelChoices { get; init; } = [100];
    public bool TravelSound { get; init; }
    public string? TravelSoundFile { get; init; }
    public bool TravelLockSound { get; init; }
    public bool TravelLockToast { get; init; }
    public bool SoftChargeAlert { get; init; }
    public int SoftChargeLimitPercent { get; init; } = 80;
    public bool SoftChargeAlertSound { get; init; }
    public bool ChargerWattsOsd { get; init; }
    public int WeakChargerWatts { get; init; }

    // Performance & Sync
    public StartStrategy StartStrategy { get; init; } = StartStrategy.None;
    public PerfMode? AcPerfMode { get; init; }
    public PerfMode? BatteryPerfMode { get; init; }
    public ImmutableArray<PerfMode> HiddenModesAc { get; init; } = [];
    public ImmutableArray<PerfMode> HiddenModesBattery { get; init; } = [];
    public bool CanHideMoreModesAc { get; init; } = true;
    public bool CanHideMoreModesBattery { get; init; } = true;
    public bool WindowsPowerModeSync { get; init; }
    public bool EnergySaverEcoSync { get; init; } = true;
    public int? TemperatureDomainIndex { get; init; }

    // Display, ALS & Refresh Rate
    public bool BrightnessCapEnabled { get; init; }
    public int BrightnessCapAc { get; init; } = 100;
    public int BrightnessCapBattery { get; init; } = 100;
    public bool RememberBrightness { get; init; }
    public bool AutoBrightnessEnabled { get; init; }
    public bool AutoBrightnessLearning { get; init; }
    public string? AutoBrightnessRevertMode { get; init; }
    public int AutoBrightnessMedianSec { get; init; }
    public float AutoBrightnessHysteresis { get; init; } = 0.05f;
    public ImmutableArray<BrightnessCurvePointDto> BrightnessCurveAc { get; init; } = [];
    public ImmutableArray<BrightnessCurvePointDto> BrightnessCurveBattery { get; init; } = [];
    public bool RefreshRateFeatureEnabled { get; init; }
    public bool AutoRefreshRateEnabled { get; init; }
    public bool HoldRefreshRate { get; init; }
    public int AcRefreshRateHz { get; init; } = 120;
    public int BatteryRefreshRateHz { get; init; } = 60;
    public ImmutableArray<int> CycleRefreshRatesHz { get; init; } = [];

    // Touchpad, Touchscreen & Owl
    public bool TouchpadFeatureEnabled { get; init; }
    public bool TouchpadKeepOff { get; init; }
    public bool TouchscreenFeatureEnabled { get; init; }
    public bool TouchscreenKeepOff { get; init; }
    public bool OwlFeatureEnabled { get; init; }
    public bool AwakeActive { get; init; }
    public bool FiveFingerPinchScreenshot { get; init; } = true;
    public bool TouchpadDeadZoneEnabled { get; init; }
    public int TouchpadDeadZoneMm { get; init; } = 12;
    public bool TouchpadEdgeSlidersEnabled { get; init; }
    public int TouchpadEdgeWidthMm { get; init; } = 12;
    public string TouchpadEdgeSliderModifier { get; init; } = "none";
    public int TouchpadEdgeSwipesPerRange { get; init; } = 2;
    public bool TouchpadEdgeSwap { get; init; }
    public bool TouchpadEdgeLevelOsd { get; init; }
    public bool TouchpadEdgeHapticsEnabled { get; init; }
    public int TouchpadEdgeHapticsMs { get; init; } = 100;
    public string? TouchpadHeavyPressAction { get; init; }
    public string? TouchpadHeavyPressCommand { get; init; }

    // Keys & Shortcuts
    public string? MiClickAction { get; init; }
    public string? MiClickCommand { get; init; }
    public string? MiDoubleAction { get; init; }
    public string? MiDoubleCommand { get; init; }
    public string? MiHoldAction { get; init; }
    public string? MiHoldCommand { get; init; }
    public string? SettingsKeyAction { get; init; }
    public string? SettingsKeyCommand { get; init; }
    public string? AiKeyAction { get; init; }
    public string? AiKeyCommand { get; init; }
    public string? ProjKeyAction { get; init; }
    public string? ProjKeyCommand { get; init; }
    public string? CopilotKeyAction { get; init; }
    public string? CopilotKeyCommand { get; init; }

    // OSD, Tray Metric, Diagnostics & Locale
    public string Language { get; init; } = "";
    public string? FlyoutTheme { get; init; }
    public OsdPosition OsdPosition { get; init; } = OsdPosition.Bottom;
    public int OsdDurationMs { get; init; } = 2800;
    public int OsdTransparencyPercent { get; init; } = 20;
    public ImmutableArray<LockOsd> HiddenLockOsds { get; init; } = [];
    public bool TrayMetricEnabled { get; init; }
    public string TrayMetricKind { get; init; } = "power";
    public int TrayMetricPeriodSec { get; init; } = 2;
    public bool CheckUpdatesEnabled { get; init; } = true;
    public bool DiagnosticLoggingEnabled { get; init; }

    public static HardwareConfigSnapshot Empty { get; } = new();
}

/// <summary>Composite atomic snapshot published by <see cref="IHardwareBackend"/>.</summary>
public sealed record BackendSnapshot(
    long Revision,
    CapabilitiesSnapshot Capabilities,
    HardwareStateSnapshot State,
    HardwareConfigSnapshot Config)
{
    public static BackendSnapshot Empty { get; } = new(0, CapabilitiesSnapshot.Empty, HardwareStateSnapshot.Empty, HardwareConfigSnapshot.Empty);
}

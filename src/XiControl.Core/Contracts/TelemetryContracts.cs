using System.Collections.Immutable;
using XiControl.Config;
using XiControl.Extensions;
using XiControl.Host;
using XiControl.SystemIntegration;
using XiControl.Ui;
using XiControl.Wmi;

namespace XiControl.Contracts;

/// <summary>Immutable battery wear and capacity report read off the UI thread.</summary>
public readonly record struct BatteryHealthSnapshot(
    int? HealthPercent,
    int? Cycles,
    double DesignWh,
    double FullWh);

/// <summary>Immutable DPTF thermal domain reading exposed for the Performance sensor selector.</summary>
public readonly record struct ThermalDomainSnapshot(
    int Index,
    int Celsius,
    bool IsPlausible);

/// <summary>Immutable snapshot of a Xiaomi OEM Windows service state and pending operation.</summary>
public sealed record OemServiceSnapshot(
    string ServiceName,
    OemServiceState State,
    OemStartType StartType,
    bool? PendingTargetState,
    OemServiceResult? LastError);

/// <summary>Immutable touchpad haptics/force snapshot read from vendor HID collection.</summary>
public sealed record TouchpadHapticsSnapshot(
    HapticsVibration? Vibration,
    int Pressure,
    int SlideStrength);

/// <summary>Pure immutable DTO mirroring <see cref="BrightnessPoint"/> for source-gen JSON contract serialization.</summary>
public readonly record struct BrightnessCurvePointDto(float Lux, int Percent)
{
    public static BrightnessCurvePointDto From(BrightnessPoint p) => new(p.Lux, p.Percent);
    public BrightnessPoint ToModel() => new() { Lux = Lux, Percent = Percent };
}

/// <summary>Pure immutable DTO mirroring <see cref="LangInfo"/> for UI language pickers.</summary>
public sealed record LanguageOption(string Culture, string Name);

/// <summary>Pure immutable DTO mirroring <see cref="ActionOption"/> without referencing runner internals.</summary>
public sealed record KeyActionOption(string Id, string LabelKey, bool NeedsCommand = false, bool IsCustom = false);

/// <summary>Pure metadata helpers for <see cref="PerfMode"/> so WinUI never references internal <c>ModeUi</c> or <c>AppController</c>.</summary>
public static class PerfModeInfo
{
    public static readonly ImmutableArray<PerfMode> AllModes =
        [PerfMode.Eco, PerfMode.Quiet, PerfMode.Balance, PerfMode.Auto, PerfMode.Turbo, PerfMode.FullSpeed];

    public static string? LocalizationKey(PerfMode mode) => mode switch
    {
        PerfMode.Eco => "mode.eco",
        PerfMode.Quiet => "mode.quiet",
        PerfMode.Balance => "mode.balance",
        PerfMode.Auto => "mode.auto",
        PerfMode.Turbo => "mode.turbo",
        PerfMode.FullSpeed => "mode.full",
        _ => null,
    };
}

/// <summary>Pure shared presets and normalization helpers for Touchpad &amp; Key settings UI.</summary>
public static class TouchpadContractPresets
{
    public static readonly ImmutableArray<int> DeadZonePresetsMm = [8, 10, 12, 15, 20];
    public static readonly ImmutableArray<int> EdgeWidthPresetsMm = [8, 10, 12, 15, 20];
    public static readonly ImmutableArray<int> EdgeSwipesPresets = [1, 2, 3];
    public static readonly ImmutableArray<int> EdgeHapticsStepMsPresets = [50, 100, 250];
    public static readonly ImmutableArray<int> SlideStrengthPresets = [40, 60, 80];
    public static readonly ImmutableArray<int> PressurePresets = [100, 125, 140];
    public static readonly ImmutableArray<string> MouseClickActions = ["rclick", "mclick", "dblclick"];

    public static readonly ImmutableArray<string> BuiltInKeyActions =
    [
        "modes", "charge", "panel", "owl", "monitor", "travel", "touchpad", "touchscreen",
        "autobright", "hz", "screenoff", "projection", "screenshot", "settings", "copilot",
        "play", "next", "prev", "stop", "calc", "launch",
    ];

    public static readonly ImmutableArray<KeyActionOption> CustomKeyOptions =
    [
        new("ext:winquick", "ext.action.winquick", IsCustom: true),
        new("ext:winnotif", "ext.action.winnotif", IsCustom: true),
        new("ext:mute", "ext.action.mute", IsCustom: true),
        new("ext:micmute", "ext.action.micmute", IsCustom: true),
        new("ext:desktop", "ext.action.desktop", IsCustom: true),
        new("ext:clipboard", "ext.action.clipboard", IsCustom: true),
        new("ext:emoji", "ext.action.emoji", IsCustom: true),
        new("ext:closetab", "ext.action.closetab", IsCustom: true),
        new("ext:lock", "ext.action.lock", IsCustom: true),
        new("ext:hotkey", "ext.action.hotkey", NeedsCommand: true, IsCustom: true),
    ];

    public static int NormalizeDeadZoneMm(int mm) => Math.Clamp(mm, 1, 40);
    public static int NormalizeEdgeWidthMm(int mm) => Math.Clamp(mm, 4, 30);
    public static int NormalizeEdgeSwipes(int swipes) => Math.Clamp(swipes, 1, 3);
}

/// <summary>Shared pure constants for shell launch arguments.</summary>
public static class ShellContractConstants
{
    public const string ShowArg = "--show";
    public const string AutoStartArg = "--autostart";
    public const string DeviceServiceName = "MiDeviceService";
    public const string BaseServiceName = "MiService";
}

/// <summary>Pure immutable telemetry sample projection for <c>System.Text.Json</c> source-gen contracts.</summary>
public readonly record struct TelemetrySample
{
    public long SampleTickMs { get; init; }
    public TelemetryFields SampledFields { get; init; }

    public float BatteryWatts { get; init; }
    public float EffectivePowerWatts { get; init; }
    public bool PowerFromCpuPackage { get; init; }
    public int AdapterWatts { get; init; }

    public float CpuPercent { get; init; }

    public bool GpuAvailable { get; init; }
    public float GpuPercent { get; init; }
    public float GpuWatts { get; init; }
    public float GpuMhz { get; init; }

    public bool NpuPresent { get; init; }
    public float NpuPercent { get; init; }

    public float RamPercent { get; init; }
    public float RamUsedGb { get; init; }
    public float RamTotalGb { get; init; }

    public bool TempPresent { get; init; }
    public float TempCelsius { get; init; }
    public TempSource TempSource { get; init; }

    public static TelemetrySample From(TelemetrySnapshot s) => new()
    {
        SampleTickMs = s.SampleTickMs,
        SampledFields = s.SampledFields,
        BatteryWatts = s.BatteryWatts,
        EffectivePowerWatts = s.EffectivePowerWatts,
        PowerFromCpuPackage = s.PowerFromCpuPackage,
        AdapterWatts = s.AdapterWatts,
        CpuPercent = s.CpuPercent,
        GpuAvailable = s.GpuAvailable,
        GpuPercent = s.GpuPercent,
        GpuWatts = s.GpuWatts,
        GpuMhz = s.GpuMhz,
        NpuPresent = s.NpuPresent,
        NpuPercent = s.NpuPercent,
        RamPercent = s.RamPercent,
        RamUsedGb = s.RamUsedGb,
        RamTotalGb = s.RamTotalGb,
        TempPresent = s.TempPresent,
        TempCelsius = s.TempCelsius,
        TempSource = s.TempSource,
    };

    public static TelemetrySample Empty => From(TelemetrySnapshot.Empty);
}

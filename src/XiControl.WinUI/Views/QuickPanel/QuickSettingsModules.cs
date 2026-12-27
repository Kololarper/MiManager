using XiControl.Extensions;
using XiControl.WinUI.Helpers;

namespace XiControl.WinUI.Views.QuickPanel;

public enum QuickModuleKind
{
    Toggle,
    ModeSelector,
    Slider,
    Widget,
    Expandable,
}

public sealed record QuickModuleDefinition(
    string Id,
    string TitleKey,
    string Glyph,
    QuickModuleKind Kind,
    FluentRegularIcon Icon,
    string? SubPageId = null);

/// <summary>
/// Registry &amp; persistence helper for Mi Manager's modular Quick Settings tiles, split tiles,
/// sliders, expandable pickers, and telemetry widgets.
/// </summary>
public static class QuickSettingsModules
{
    public const string SubPageChargeLimit = "charge_limit";
    public const string SubPageRefreshRate = "refresh_rate";
    public const string SubPageQuickShare = "quick_share_provider";

    public static readonly IReadOnlyList<QuickModuleDefinition> Catalog =
    [
        new("charge_care", "ext.qp.mod.care", "\uEBA5", QuickModuleKind.Toggle, FluentRegularIcon.BatteryCheckmark, SubPageChargeLimit),
        new("travel_mode", "ext.qp.mod.travel", "\uE709", QuickModuleKind.Toggle, FluentRegularIcon.Airplane),
        new("energy_saver", "ext.qp.mod.energysaver", "\uEC0A", QuickModuleKind.Toggle, FluentRegularIcon.BatterySaver),
        new("auto_hz", "ext.qp.mod.hz", "\uE7F4", QuickModuleKind.Toggle, FluentRegularIcon.DesktopPulse, SubPageRefreshRate),
        new("owl_awake", "ext.qp.mod.owl", "\uE708", QuickModuleKind.Toggle, FluentRegularIcon.WeatherMoon),
        new("touchpad", "ext.qp.mod.touchpad", "\uEFA5", QuickModuleKind.Toggle, FluentRegularIcon.TapSingle),
        new("touchscreen", "ext.qp.mod.touchscreen", "\uEDA4", QuickModuleKind.Toggle, FluentRegularIcon.Tablet),
        new("five_finger_pinch", "ext.qp.mod.pinch", "\uE722", QuickModuleKind.Toggle, FluentRegularIcon.Screenshot),
        new("quick_share", "ext.qp.mod.quickshare", "\uE72D", QuickModuleKind.Toggle, FluentRegularIcon.Share, SubPageQuickShare),
        new("battery_care_picker", "ext.qp.mod.carepicker", "\uEBA5", QuickModuleKind.Expandable, FluentRegularIcon.BatteryCharge),
        new("live_stats", "ext.qp.mod.livestats", "\uE9D9", QuickModuleKind.Widget, FluentRegularIcon.Pulse),
        new("perf_modes", "ext.qp.mod.modes", "\uE945", QuickModuleKind.ModeSelector, FluentRegularIcon.Gauge),
        new("brightness_slider", "ext.qp.mod.brightness", "\uE706", QuickModuleKind.Slider, FluentRegularIcon.BrightnessHigh),
        new("volume_slider", "ext.qp.mod.volume", "\uE767", QuickModuleKind.Slider, FluentRegularIcon.Settings),
    ];

    public static readonly string[] DefaultIds =
    [
        "charge_care",
        "travel_mode",
        "energy_saver",
        "auto_hz",
        "owl_awake",
        "touchpad",
        "touchscreen",
        "quick_share",
        "perf_modes",
        "brightness_slider",
        "volume_slider",
    ];

    public static QuickModuleDefinition? Find(string id) =>
        Catalog.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

    public static List<string> GetEnabledIds(UiPreferencesSnapshot prefs)
    {
        if (prefs.QuickPanelModules is { Length: > 0 } saved)
        {
            var valid = new HashSet<string>(Catalog.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
            var list = saved.Where(id => valid.Contains(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (list.Count > 0) return list;
        }
        return [.. DefaultIds];
    }

    public static void SaveEnabledIds(UiPreferencesService prefs, List<string> ids) =>
        prefs.SetQuickPanelModules(ids);

    public static List<string> ResetDefaults(UiPreferencesService prefs)
    {
        prefs.SetQuickPanelModules([.. DefaultIds]);
        return [.. DefaultIds];
    }
}

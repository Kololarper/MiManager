using XiControl.Extensions;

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
    QuickModuleKind Kind);

/// <summary>
/// Registry &amp; persistence helper for Mi Manager's modular Quick Settings tiles, sliders,
/// expandable pickers, and telemetry widgets. Features register their own modules cleanly here.
/// </summary>
public static class QuickSettingsModules
{
    public static readonly IReadOnlyList<QuickModuleDefinition> Catalog =
    [
        new("charge_care", "ext.qp.mod.care", "\uEBA5", QuickModuleKind.Toggle),
        new("travel_mode", "ext.qp.mod.travel", "\uE709", QuickModuleKind.Toggle),
        new("energy_saver", "ext.qp.mod.energysaver", "\uEC0A", QuickModuleKind.Toggle),
        new("auto_hz", "ext.qp.mod.hz", "\uE7F4", QuickModuleKind.Toggle),
        new("owl_awake", "ext.qp.mod.owl", "\uE708", QuickModuleKind.Toggle),
        new("touchpad", "ext.qp.mod.touchpad", "\uEFA5", QuickModuleKind.Toggle),
        new("touchscreen", "ext.qp.mod.touchscreen", "\uEDA4", QuickModuleKind.Toggle),
        new("five_finger_pinch", "ext.qp.mod.pinch", "\uE722", QuickModuleKind.Toggle),
        new("quick_share", "ext.qp.mod.quickshare", "\uE72D", QuickModuleKind.Toggle),
        new("battery_care_picker", "ext.qp.mod.carepicker", "\uEBA5", QuickModuleKind.Expandable),
        new("live_stats", "ext.qp.mod.livestats", "\uE9D9", QuickModuleKind.Widget),
        new("perf_modes", "ext.qp.mod.modes", "\uE945", QuickModuleKind.ModeSelector),
        new("brightness_slider", "ext.qp.mod.brightness", "\uE706", QuickModuleKind.Slider),
        new("volume_slider", "ext.qp.mod.volume", "\uE767", QuickModuleKind.Slider),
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

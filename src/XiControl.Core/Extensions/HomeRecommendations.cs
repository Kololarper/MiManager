using XiControl.Wmi;

namespace XiControl.Extensions;

public sealed record RecommendationItem(
    string Id,
    string TitleKey,
    string DescKey,
    string Glyph,
    string ActionKind,
    string? Arg = null);

public sealed record RecommendationContext(
    bool ChargeCare,
    int CarePercent,
    bool Online,
    int? BrightnessPercent,
    bool BrightnessCapEnabled,
    bool EnergySaverEcoSync,
    PerfMode? CurrentMode,
    bool AutoStart,
    bool TouchpadFeature,
    bool TouchpadEdgeSliders,
    bool MiButtonUnused,
    bool QuickPanelDefault,
    string? UpdateTag,
    string? UpdateUrl);

/// <summary>
/// Evaluates contextual, state-aware Settings homepage recommendations without duplicates or
/// already-configured suggestions, and persists 1-week snoozes and permanent dismissals.
/// </summary>
public static class HomeRecommendations
{
    public const long OneWeekMs = 7L * 24 * 60 * 60 * 1000;
    public const int MaxVisible = 4;

    public static IReadOnlyList<RecommendationItem> Evaluate(
        RecommendationContext ctx,
        ForkConfig forkCfg,
        long nowUtcMs)
    {
        var candidates = new List<RecommendationItem>();

        if (!ctx.ChargeCare)
        {
            candidates.Add(new(
                "care_enable",
                "ext.home.rec.care.title",
                "ext.home.rec.care.desc",
                "\uEBA5",
                "enable_care"));
        }
        else if (ctx.Online && ctx.CarePercent >= 80)
        {
            candidates.Add(new(
                "care_limit_ac",
                "ext.home.rec.carelimit.title",
                "ext.home.rec.carelimit.desc",
                "\uEBA5",
                "nav",
                "battery"));
        }

        if (!ctx.Online && ctx.CurrentMode is PerfMode.Turbo or PerfMode.FullSpeed)
        {
            candidates.Add(new(
                "thermal_battery",
                "ext.home.rec.thermalbat.title",
                "ext.home.rec.thermalbat.desc",
                "\uE945",
                "nav",
                "perf"));
        }

        if (!ctx.Online && ctx.BrightnessPercent is >= 75 && !ctx.BrightnessCapEnabled)
        {
            candidates.Add(new(
                "brightness_battery",
                "ext.home.rec.brightbat.title",
                "ext.home.rec.brightbat.desc",
                "\uE706",
                "nav",
                "display"));
        }

        if (!ctx.EnergySaverEcoSync)
        {
            candidates.Add(new(
                "energy_saver_sync",
                "ext.home.rec.ecosync.title",
                "ext.home.rec.ecosync.desc",
                "\uEC0A",
                "nav",
                "perf"));
        }

        if (ctx.MiButtonUnused)
        {
            candidates.Add(new(
                "mi_button_setup",
                "ext.home.rec.mibtn.title",
                "ext.home.rec.mibtn.desc",
                "\uE765",
                "nav",
                "keys"));
        }

        if (ctx.QuickPanelDefault)
        {
            candidates.Add(new(
                "quick_settings_custom",
                "ext.home.rec.qpcustom.title",
                "ext.home.rec.qpcustom.desc",
                "\uE713",
                "open_quicksettings"));
        }

        if (ctx.TouchpadFeature && !ctx.TouchpadEdgeSliders)
        {
            candidates.Add(new(
                "touchpad_edges",
                "ext.home.rec.edges.title",
                "ext.home.rec.edges.desc",
                "\uE9E9",
                "nav",
                "touchpad"));
        }

        if (!ctx.AutoStart)
        {
            candidates.Add(new(
                "autostart_enable",
                "ext.home.rec.autostart.title",
                "ext.home.rec.autostart.desc",
                "\uE7E8",
                "nav",
                "system"));
        }

        if (!string.IsNullOrWhiteSpace(ctx.UpdateTag) && !string.IsNullOrWhiteSpace(ctx.UpdateUrl))
        {
            candidates.Add(new(
                $"update_{ctx.UpdateTag}",
                "ext.home.tip.update",
                "ext.home.tip.update",
                "\uE895",
                "url",
                ctx.UpdateUrl));
        }

        return candidates
            .Where(item => !IsDismissed(forkCfg, item.Id, nowUtcMs))
            .DistinctBy(item => item.Id, StringComparer.OrdinalIgnoreCase)
            .Take(MaxVisible)
            .ToList();
    }

    public static bool IsDismissed(ForkConfig cfg, string id, long nowUtcMs)
    {
        if (cfg.DismissedRecommendations is null) return false;
        if (!cfg.DismissedRecommendations.TryGetValue(id, out long until))
            return false;
        return until == long.MaxValue || nowUtcMs < until;
    }

    public static bool HasActiveDismissals(ForkConfig cfg, long nowUtcMs)
    {
        if (cfg.DismissedRecommendations is null || cfg.DismissedRecommendations.Count == 0)
            return false;
        return cfg.DismissedRecommendations.Values.Any(v => v == long.MaxValue || nowUtcMs < v);
    }

    public static void DismissForOneWeek(ForkConfig cfg, string id, long nowUtcMs, bool save = true)
    {
        cfg.DismissedRecommendations ??= new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        cfg.DismissedRecommendations[id] = nowUtcMs + OneWeekMs;
        if (save) cfg.Save();
    }

    public static void DismissPermanently(ForkConfig cfg, string id, bool save = true)
    {
        cfg.DismissedRecommendations ??= new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        cfg.DismissedRecommendations[id] = long.MaxValue;
        if (save) cfg.Save();
    }

    public static void ResetDismissals(ForkConfig cfg, bool save = true)
    {
        cfg.DismissedRecommendations?.Clear();
        if (save) cfg.Save();
    }
}

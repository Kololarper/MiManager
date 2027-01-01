using XiControl.Extensions;
using XiControl.Localization;
using XiControl.Ui;

namespace XiControl.WinUI.Views.Osd;

public enum OsdCategory
{
    Levels,
    Locks,
    Toggles,
    Modes,
    Power,
    Alerts,
}

public enum OsdFamily
{
    CenterSquare,
}

public enum OsdTone
{
    Primary,
    Muted,
}

public enum OsdSpecialKind
{
    None,
    ScrollLockOn,
    ScrollLockOff,
}

public sealed record OsdVisualSpec(
    OsdCategory Category,
    string ToggleId,
    bool IsSlider,
    string Glyph,
    OsdGlyphs.CustomGlyph CustomGlyph = OsdGlyphs.CustomGlyph.None,
    bool IconOnly = false,
    int? SliderPercent = null,
    bool IsBacklightGroup = false);

/// <summary>
/// Single unified centered dark translucent OSD catalog modeled directly on the user's screenshots:
/// - Always centered on the active monitor (`184 × 184 DIP`, `CornerRadius = 22`, no outer border).
/// - Always dark frosted translucency with pure monochrome white (`#FFFFFF`) glyphs and labels.
/// - Instant spawn (no fade-in, no slide, no scale pop) → hold → smooth fade-out.
/// </summary>
public static class OsdPresentation
{
    public const double SquareSizeDip = 184;
    public const double SquareCornerRadiusDip = 22;
    public const double SquareBarWidthDip = 104;
    public const double SquareBarHeightDip = 6;

    // Timing: instant spawn -> hold -> smooth fade-out
    public const int HoldDurationMs = 1400;
    public const int FadeOutMs = 340;

    // Granular per-type toggle IDs stored in UiPreferencesService.OsdDisabledCategories
    public const string IdBacklight = "backlight";
    public const string IdCapsLock = "capslock";
    public const string IdNumLock = "numlock";
    public const string IdScrollLock = "scrolllock";
    public const string IdFnLock = "fnlock";
    public const string IdWinKeyLock = "winkeylock";
    public const string IdMic = "mic";
    public const string IdTouch = "touch";
    public const string IdModes = "modes";
    public const string IdPower = "power";
    public const string IdAlerts = "alerts";

    public static string CategoryId(OsdCategory cat) => cat switch
    {
        OsdCategory.Levels => IdBacklight,
        OsdCategory.Locks => IdCapsLock,
        OsdCategory.Toggles => IdTouch,
        OsdCategory.Modes => IdModes,
        OsdCategory.Power => IdPower,
        OsdCategory.Alerts => IdAlerts,
        _ => IdAlerts,
    };

    public static OsdVisualSpec Describe(OsdKind kind, string? subtitle = null)
    {
        return kind switch
        {
            // Power / Battery
            OsdKind.Charging => new(OsdCategory.Power, IdPower, false, "\uEA93"),
            OsdKind.ChargingLimited => new(OsdCategory.Power, IdPower, false, "\uF432"),
            OsdKind.OnBattery => new(OsdCategory.Power, IdPower, false, "\uE83F"),
            OsdKind.CareOn => new(OsdCategory.Power, IdPower, false, "\uF432"),
            OsdKind.CareOff => new(OsdCategory.Power, IdPower, false, "\uE83F"),
            OsdKind.Travel => new(OsdCategory.Power, IdPower, false, "\uE709"),
            OsdKind.TravelOff => new(OsdCategory.Power, IdPower, false, "\uE709"),

            // Performance modes
            OsdKind.Eco => new(OsdCategory.Modes, IdModes, false, "\uE8BE"),
            OsdKind.Quiet => new(OsdCategory.Modes, IdModes, false, "\uE708"),
            OsdKind.Balance => new(OsdCategory.Modes, IdModes, false, "\uEC49"),
            OsdKind.Auto => new(OsdCategory.Modes, IdModes, false, "\uEC49"),
            OsdKind.Turbo => new(OsdCategory.Modes, IdModes, false, "\uE945"),
            OsdKind.Full => new(OsdCategory.Modes, IdModes, false, "\uEC4A"),

            // Keyboard Backlight (custom 5-ray glyph + thumb-less white pill bar, or "Auto" label)
            OsdKind.BacklightOff when IsBacklightMessage(subtitle) =>
                new(OsdCategory.Levels, IdBacklight, false, "\uED3A", OsdGlyphs.CustomGlyph.KeyboardBacklight, IsBacklightGroup: true),
            OsdKind.BacklightOff =>
                new(OsdCategory.Levels, IdBacklight, true, "\uED3A", OsdGlyphs.CustomGlyph.KeyboardBacklight, SliderPercent: 0, IsBacklightGroup: true),
            OsdKind.BacklightMid =>
                new(OsdCategory.Levels, IdBacklight, true, "\uED3A", OsdGlyphs.CustomGlyph.KeyboardBacklight, SliderPercent: ParseBacklightPercent(subtitle, 50), IsBacklightGroup: true),
            OsdKind.Backlight =>
                new(OsdCategory.Levels, IdBacklight, true, "\uED39", OsdGlyphs.CustomGlyph.KeyboardBacklight, SliderPercent: ParseBacklightPercent(subtitle, 100), IsBacklightGroup: true),
            OsdKind.BacklightAuto =>
                new(OsdCategory.Levels, IdBacklight, false, "\uED39", OsdGlyphs.CustomGlyph.KeyboardBacklight, IsBacklightGroup: true),

            // Lock Keys — custom padlock glyphs, icon-only (no label clutter)
            OsdKind.CapsLockOn => new(OsdCategory.Locks, IdCapsLock, false, "\uE752", OsdGlyphs.CustomGlyph.CapsLockOn, IconOnly: true),
            OsdKind.CapsLockOff => new(OsdCategory.Locks, IdCapsLock, false, "\uE752", OsdGlyphs.CustomGlyph.CapsLockOff, IconOnly: true),
            OsdKind.NumLockOn => new(OsdCategory.Locks, IdNumLock, false, "\uE75F", OsdGlyphs.CustomGlyph.NumLockOn, IconOnly: true),
            OsdKind.NumLockOff => new(OsdCategory.Locks, IdNumLock, false, "\uE75F", OsdGlyphs.CustomGlyph.NumLockOff, IconOnly: true),
            OsdKind.FnLockOn => new(OsdCategory.Locks, IdFnLock, false, "\uE72E", OsdGlyphs.CustomGlyph.FnLockOn),
            OsdKind.FnLockOff => new(OsdCategory.Locks, IdFnLock, false, "\uE785", OsdGlyphs.CustomGlyph.FnLockOff),
            OsdKind.WinKeyLockOn => new(OsdCategory.Locks, IdWinKeyLock, false, "\uE72E", OsdGlyphs.CustomGlyph.WinKeyLockOn, IconOnly: true),
            OsdKind.WinKeyLockOff => new(OsdCategory.Locks, IdWinKeyLock, false, "\uE785", OsdGlyphs.CustomGlyph.WinKeyLockOff, IconOnly: true),

            // Microphone — custom bold white mic & slashed mic + "Microphone is on/off"
            OsdKind.MicOn => new(OsdCategory.Toggles, IdMic, false, "\uE720", OsdGlyphs.CustomGlyph.MicOn),
            OsdKind.MicOff => new(OsdCategory.Toggles, IdMic, false, "\uEC54", OsdGlyphs.CustomGlyph.MicOff),

            // Touchpad, touchscreen, display toggles
            OsdKind.TouchpadOn => new(OsdCategory.Toggles, IdTouch, false, "\uEFA5"),
            OsdKind.TouchpadOff => new(OsdCategory.Toggles, IdTouch, false, "\uEFA5"),
            OsdKind.TouchscreenOn => new(OsdCategory.Toggles, IdTouch, false, "\uE815"),
            OsdKind.TouchscreenOff => new(OsdCategory.Toggles, IdTouch, false, "\uE815"),
            OsdKind.AutoBrightOn => new(OsdCategory.Toggles, IdTouch, false, "\uE793"),
            OsdKind.AutoBrightOff => new(OsdCategory.Toggles, IdTouch, false, "\uE793"),
            OsdKind.OwlOn => new(OsdCategory.Toggles, IdTouch, false, "\uE708"),
            OsdKind.OwlOff => new(OsdCategory.Toggles, IdTouch, false, "\uE708"),
            OsdKind.RefreshRate => new(OsdCategory.Toggles, IdTouch, false, "\uE7F4"),
            OsdKind.RefreshRateOff => new(OsdCategory.Toggles, IdTouch, false, "\uE7F4"),

            // Alerts / Warnings (pure white)
            OsdKind.Error => new(OsdCategory.Alerts, IdAlerts, false, "\uE7BA"),
            _ => new(OsdCategory.Alerts, IdAlerts, false, "\uE7BA"),
        };
    }

    public static OsdVisualSpec DescribeSpecial(OsdSpecialKind special) => special switch
    {
        OsdSpecialKind.ScrollLockOn => new(OsdCategory.Locks, IdScrollLock, false, "\uE72E", OsdGlyphs.CustomGlyph.ScrollLockOn, IconOnly: true),
        OsdSpecialKind.ScrollLockOff => new(OsdCategory.Locks, IdScrollLock, false, "\uE785", OsdGlyphs.CustomGlyph.ScrollLockOff, IconOnly: true),
        _ => new(OsdCategory.Locks, IdScrollLock, false, "\uE72E", OsdGlyphs.CustomGlyph.ScrollLockOn, IconOnly: true),
    };

    public static string FormatConciseLabel(OsdKind kind, string title, string? subtitle, ChargeBadge badge)
    {
        if (kind == OsdKind.FnLockOn)
            return ForkLoc.T("ext.osd.fnlock.on");
        if (kind == OsdKind.FnLockOff)
            return ForkLoc.T("ext.osd.fnlock.off");
        if (kind == OsdKind.BacklightAuto)
            return Loc.T("osd.auto");
        if (kind == OsdKind.BacklightOff && IsBacklightMessage(subtitle))
            return subtitle!.Trim();

        if (kind is OsdKind.Eco or OsdKind.Quiet or OsdKind.Balance or OsdKind.Auto or OsdKind.Turbo or OsdKind.Full)
            return (title ?? "").Trim();

        string t = (title ?? "").Trim();
        string? s = string.IsNullOrWhiteSpace(subtitle) ? null : subtitle!.Trim();

        string result = s is null || t.Contains(s, StringComparison.OrdinalIgnoreCase)
            ? t
            : $"{t} · {s}";

        if (badge == ChargeBadge.Slow) result += " (!)";
        else if (badge == ChargeBadge.NoPd) result += " (PD?)";
        return result;
    }

    private static bool IsBacklightMessage(string? subtitle)
    {
        if (string.IsNullOrWhiteSpace(subtitle)) return false;
        string s = subtitle.Trim();
        return !s.Contains('%') && !string.Equals(s, Loc.T("osd.off"), StringComparison.OrdinalIgnoreCase);
    }

    private static int ParseBacklightPercent(string? subtitle, int fallback)
    {
        if (string.IsNullOrWhiteSpace(subtitle)) return fallback;
        string s = subtitle.Trim();
        int pctIdx = s.IndexOf('%');
        if (pctIdx > 0 && int.TryParse(s[..pctIdx].Trim(), out int pct))
            return Math.Clamp(pct, 0, 100);
        return fallback;
    }
}

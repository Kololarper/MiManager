using XiControl.Localization;
using XiControl.Ui;
using XiControl.WinUI.Helpers;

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
    HorizontalPill,
    HorizontalSlider,
    CenterSquare,
    SidePill,
}

public enum OsdTone
{
    Primary,
    Amber,
    Red,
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
    bool IsSlider,
    string Glyph,
    OsdTone Tone,
    string? DefaultSuffix,
    int? SliderPercent = null,
    string? SliderText = null,
    FluentRegularIcon? CustomSvgIcon = null,
    bool IsBacklightGroup = false);

/// <summary>
/// Shared Windows 11 / Quick Settings glass OSD catalog with verified Microsoft <c>Segoe Fluent Icons</c>
/// codepoints, calm monochrome tones, concise label formatting, and unified geometry/timing tokens:
/// - Top / Bottom edge positions: compact 52 DIP horizontal pill (CornerRadius=12), snug to text;
///   238 × 52 DIP circle-thumb slider for Volume, Brightness, and Keyboard Backlight.
/// - Center position: clean 152 × 152 DIP square tile (CornerRadius=18), big 42 px glyph + concise label;
///   thick 112 × 8 DIP rounded filled pill bar (no circle thumb) for sliders.
/// - Legacy Left / Right positions: compact monochrome side-bezel pill (CornerRadius=12).
/// </summary>
public static class OsdPresentation
{
    public const int EdgeMarginDip = 14;

    // Compact horizontal pill (Top / Bottom)
    public const double PillHeightDip = 52;
    public const double PillMinWidthDip = 128;
    public const double PillMaxWidthDip = 380;
    public const double SliderPillWidthDip = 238;
    public const double PillTrackWidthDip = 136;
    public const double PillThumbSizeDip = 14;

    // Clean macOS/HyperOS-inspired square (Center)
    public const double SquareSizeDip = 152;
    public const double SquareBarWidthDip = 112;
    public const double SquareBarHeightDip = 8;

    // Shared motion tokens
    public const int EnterSlideMs = 200;
    public const int ExitSlideMs = 150;
    public const int EnterPopMs = 185;
    public const int ExitPopMs = 145;
    public const int MorphMs = 165;
    public const int InterruptEnterMs = 160;
    public const double PopFromScale = 0.95;
    public const double PopExitScale = 0.96;

    public static string CategoryId(OsdCategory cat) => cat switch
    {
        OsdCategory.Levels => "levels",
        OsdCategory.Locks => "locks",
        OsdCategory.Toggles => "toggles",
        OsdCategory.Modes => "modes",
        OsdCategory.Power => "power",
        OsdCategory.Alerts => "alerts",
        _ => "toggles",
    };

    public static bool IsTopRow(OsdPosition pos) =>
        pos is OsdPosition.TopLeft or OsdPosition.Top or OsdPosition.TopRight;

    public static bool IsBottomRow(OsdPosition pos) =>
        pos is OsdPosition.BottomLeft or OsdPosition.Bottom or OsdPosition.BottomRight;

    public static bool IsSide(OsdPosition pos) =>
        pos is OsdPosition.Left or OsdPosition.Right;

    public static OsdFamily ResolveFamily(OsdVisualSpec spec, OsdPosition globalPos)
    {
        if (globalPos == OsdPosition.Center)
            return OsdFamily.CenterSquare;

        if (IsSide(globalPos))
            return OsdFamily.SidePill;

        return spec.IsSlider ? OsdFamily.HorizontalSlider : OsdFamily.HorizontalPill;
    }

    public static OsdVisualSpec Describe(OsdKind kind, string? subtitle = null)
    {
        string on = Loc.T("osd.on");
        string off = Loc.T("osd.off");
        string auto = Loc.T("osd.auto");

        // Verified Microsoft Segoe Fluent Icons codepoints + pure Windows 11 monochrome palette
        return kind switch
        {
            // Power / Battery
            OsdKind.Charging => new(OsdCategory.Power, false, "\uEA93", OsdTone.Primary, null),
            OsdKind.ChargingLimited => new(OsdCategory.Power, false, "\uF432", OsdTone.Primary, null),
            OsdKind.OnBattery => new(OsdCategory.Power, false, "\uE83F", OsdTone.Primary, null),
            OsdKind.CareOn => new(OsdCategory.Power, false, "\uF432", OsdTone.Primary, on),
            OsdKind.CareOff => new(OsdCategory.Power, false, "\uE83F", OsdTone.Muted, off),
            OsdKind.Travel => new(OsdCategory.Power, false, "\uE709", OsdTone.Primary, on),
            OsdKind.TravelOff => new(OsdCategory.Power, false, "\uE709", OsdTone.Muted, off),

            // Performance modes (pure monochrome)
            OsdKind.Eco => new(OsdCategory.Modes, false, "\uE8BE", OsdTone.Primary, null),
            OsdKind.Quiet => new(OsdCategory.Modes, false, "\uE708", OsdTone.Primary, null),
            OsdKind.Balance => new(OsdCategory.Modes, false, "\uEC49", OsdTone.Primary, null),
            OsdKind.Auto => new(OsdCategory.Modes, false, "\uEC49", OsdTone.Primary, null),
            OsdKind.Turbo => new(OsdCategory.Modes, false, "\uE945", OsdTone.Primary, null),
            OsdKind.Full => new(OsdCategory.Modes, false, "\uEC4A", OsdTone.Primary, null),

            // Keyboard Backlight — unified 20×20 shared-skeleton SVG family (zero jump across Off/Low/High/Auto/Eco)
            OsdKind.BacklightOff when IsBacklightMessage(subtitle) => new(OsdCategory.Levels, false, "\uED3A", OsdTone.Muted, null, CustomSvgIcon: FluentRegularIcon.KeyboardBacklightOff, IsBacklightGroup: true),
            OsdKind.BacklightOff => new(OsdCategory.Levels, true, "\uED3A", OsdTone.Muted, off, SliderPercent: 0, SliderText: off, CustomSvgIcon: FluentRegularIcon.KeyboardBacklightOff, IsBacklightGroup: true),
            OsdKind.BacklightMid => new(OsdCategory.Levels, true, "\uED3A", OsdTone.Primary, null, SliderPercent: ParseBacklightPercent(subtitle, 50), SliderText: FormatBacklightLabel(subtitle, "50%"), CustomSvgIcon: FluentRegularIcon.KeyboardBacklightLow, IsBacklightGroup: true),
            OsdKind.Backlight => new(OsdCategory.Levels, true, "\uED39", OsdTone.Primary, null, SliderPercent: ParseBacklightPercent(subtitle, 100), SliderText: FormatBacklightLabel(subtitle, "100%"), CustomSvgIcon: FluentRegularIcon.KeyboardBacklightHigh, IsBacklightGroup: true),
            OsdKind.BacklightAuto => new(OsdCategory.Levels, false, "\uED39", OsdTone.Primary, auto, CustomSvgIcon: FluentRegularIcon.KeyboardBacklightAuto, IsBacklightGroup: true),

            // Lock Keys (verified UpArrowShiftKey, Dialpad, Lock, Unlock)
            OsdKind.CapsLockOn => new(OsdCategory.Locks, false, "\uE752", OsdTone.Primary, on),
            OsdKind.CapsLockOff => new(OsdCategory.Locks, false, "\uE752", OsdTone.Muted, off),
            OsdKind.NumLockOn => new(OsdCategory.Locks, false, "\uE75F", OsdTone.Primary, on),
            OsdKind.NumLockOff => new(OsdCategory.Locks, false, "\uE75F", OsdTone.Muted, off),
            OsdKind.FnLockOn => new(OsdCategory.Locks, false, "\uE72E", OsdTone.Primary, on),
            OsdKind.FnLockOff => new(OsdCategory.Locks, false, "\uE785", OsdTone.Muted, off),
            OsdKind.WinKeyLockOn => new(OsdCategory.Locks, false, "\uE72E", OsdTone.Primary, null),
            OsdKind.WinKeyLockOff => new(OsdCategory.Locks, false, "\uE785", OsdTone.Muted, null),

            // Hardware Toggles (official MicOff U+EC54, Touchpad U+EFA5, Touch U+E815, Light U+E793)
            OsdKind.MicOn => new(OsdCategory.Toggles, false, "\uE720", OsdTone.Primary, null),
            OsdKind.MicOff => new(OsdCategory.Toggles, false, "\uEC54", OsdTone.Red, null),
            OsdKind.TouchpadOn => new(OsdCategory.Toggles, false, "\uEFA5", OsdTone.Primary, null),
            OsdKind.TouchpadOff => new(OsdCategory.Toggles, false, "\uEFA5", OsdTone.Muted, null),
            OsdKind.TouchscreenOn => new(OsdCategory.Toggles, false, "\uE815", OsdTone.Primary, null),
            OsdKind.TouchscreenOff => new(OsdCategory.Toggles, false, "\uE815", OsdTone.Muted, null),
            OsdKind.AutoBrightOn => new(OsdCategory.Toggles, false, "\uE793", OsdTone.Primary, null),
            OsdKind.AutoBrightOff => new(OsdCategory.Toggles, false, "\uE793", OsdTone.Muted, null),
            OsdKind.OwlOn => new(OsdCategory.Toggles, false, "\uE708", OsdTone.Primary, null),
            OsdKind.OwlOff => new(OsdCategory.Toggles, false, "\uE708", OsdTone.Muted, null),
            OsdKind.RefreshRate => new(OsdCategory.Toggles, false, "\uE7F4", OsdTone.Primary, null),
            OsdKind.RefreshRateOff => new(OsdCategory.Toggles, false, "\uE7F4", OsdTone.Muted, null),

            // Alerts / Warnings (official Warning U+E7BA)
            OsdKind.Error => new(OsdCategory.Alerts, false, "\uE7BA", OsdTone.Red, null),
            _ => new(OsdCategory.Alerts, false, "\uE7BA", OsdTone.Primary, null),
        };
    }

    public static OsdVisualSpec DescribeSpecial(OsdSpecialKind special)
    {
        string on = Loc.T("osd.on");
        string off = Loc.T("osd.off");
        return special switch
        {
            OsdSpecialKind.ScrollLockOn => new(OsdCategory.Locks, false, "\uE72E", OsdTone.Primary, on),
            OsdSpecialKind.ScrollLockOff => new(OsdCategory.Locks, false, "\uE785", OsdTone.Muted, off),
            _ => new(OsdCategory.Locks, false, "\uE72E", OsdTone.Primary, null),
        };
    }

    /// <summary>
    /// Formats short, natural single-line labels matching user spec:
    /// "Caps Lock On", "Mic Muted", "Touchpad Off", "Balanced", "Charging · 65 W".
    /// </summary>
    public static string FormatConciseLabel(OsdKind kind, string title, string? subtitle, ChargeBadge badge)
    {
        string t = (title ?? "").Trim();
        string? s = string.IsNullOrWhiteSpace(subtitle) ? null : subtitle!.Trim();

        // Single-word mode names & Auto backlight read cleanest without extra prefix/subtitle noise
        if (kind is OsdKind.Eco or OsdKind.Quiet or OsdKind.Balance or OsdKind.Auto or OsdKind.Turbo or OsdKind.Full)
            return t;
        if (kind == OsdKind.BacklightAuto)
            return Loc.T("osd.auto");
        if (kind == OsdKind.BacklightOff && IsBacklightMessage(s))
            return s!;

        string? result;
        if (s is null)
        {
            result = t;
        }
        else if (t.Contains(s, StringComparison.OrdinalIgnoreCase))
        {
            result = t;
        }
        else if (kind is OsdKind.CapsLockOn or OsdKind.CapsLockOff or OsdKind.NumLockOn or OsdKind.NumLockOff or OsdKind.FnLockOn or OsdKind.FnLockOff)
        {
            result = $"{t} {s}";
        }
        else if (kind is OsdKind.Charging or OsdKind.ChargingLimited or OsdKind.OnBattery)
        {
            result = $"{t} · {s}";
        }
        else
        {
            result = $"{t} · {s}";
        }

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

    private static string FormatBacklightLabel(string? subtitle, string fallback) =>
        subtitle?.Trim() is { Length: > 0 } s && s.Contains('%') ? s : fallback;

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

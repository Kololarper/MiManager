namespace MiManager.WinUI.Views.Osd;

/// <summary>
/// Maps OSD custom glyphs to editable SVG asset files under <c>Assets\Osd\*.svg</c>.
/// </summary>
public static class OsdGlyphs
{
    public enum CustomGlyph
    {
        None,

        // Keyboard Backlight (5)
        Backlight0,
        Backlight1,
        Backlight2,
        BacklightAuto,
        BacklightEco,

        // Lock Keys (10)
        CapsLockOn,
        CapsLockOff,
        NumLockOn,
        NumLockOff,
        ScrollLockOn,
        ScrollLockOff,
        FnLockOn,
        FnLockOff,
        WinKeyLockOn,
        WinKeyLockOff,

        // Input & Display Toggles (12)
        MicOn,
        MicOff,
        TouchpadOn,
        TouchpadOff,
        TouchscreenOn,
        TouchscreenOff,
        AutoBrightOn,
        AutoBrightOff,
        OwlOn,
        OwlOff,
        HzOn,
        HzOff,

        // Performance Modes (6)
        ModeEco,
        ModeQuiet,
        ModeBalance,
        ModeAuto,
        ModeTurbo,
        ModeFull,

        // Power & Charging (7)
        PowerCharging,
        PowerChargingLimited,
        PowerOnBattery,
        PowerCareOn,
        PowerCareOff,
        PowerTravelOn,
        PowerTravelOff,

        // Alerts & Charger Warnings (3)
        AlertError,
        AlertChargerSlow,
        AlertChargerNoPd,
    }

    public static string? GetAssetFileName(CustomGlyph glyph) => glyph switch
    {
        // Keyboard Backlight
        CustomGlyph.Backlight0 => "backlight-0.svg",
        CustomGlyph.Backlight1 => "backlight-1.svg",
        CustomGlyph.Backlight2 => "backlight-2.svg",
        CustomGlyph.BacklightAuto => "backlight-auto.svg",
        CustomGlyph.BacklightEco => "backlight-eco.svg",

        // Lock Keys
        CustomGlyph.CapsLockOn => "capslock-on.svg",
        CustomGlyph.CapsLockOff => "capslock-off.svg",
        CustomGlyph.NumLockOn => "numlock-on.svg",
        CustomGlyph.NumLockOff => "numlock-off.svg",
        CustomGlyph.ScrollLockOn => "scrolllock-on.svg",
        CustomGlyph.ScrollLockOff => "scrolllock-off.svg",
        CustomGlyph.FnLockOn => "fnlock-on.svg",
        CustomGlyph.FnLockOff => "fnlock-off.svg",
        CustomGlyph.WinKeyLockOn => "winkeylock-on.svg",
        CustomGlyph.WinKeyLockOff => "winkeylock-off.svg",

        // Input & Display Toggles
        CustomGlyph.MicOn => "mic-on.svg",
        CustomGlyph.MicOff => "mic-off.svg",
        CustomGlyph.TouchpadOn => "touchpad-on.svg",
        CustomGlyph.TouchpadOff => "touchpad-off.svg",
        CustomGlyph.TouchscreenOn => "touchscreen-on.svg",
        CustomGlyph.TouchscreenOff => "touchscreen-off.svg",
        CustomGlyph.AutoBrightOn => "autobright-on.svg",
        CustomGlyph.AutoBrightOff => "autobright-off.svg",
        CustomGlyph.OwlOn => "owl-on.svg",
        CustomGlyph.OwlOff => "owl-off.svg",
        CustomGlyph.HzOn => "hz-on.svg",
        CustomGlyph.HzOff => "hz-off.svg",

        // Performance Modes
        CustomGlyph.ModeEco => "mode-eco.svg",
        CustomGlyph.ModeQuiet => "mode-quiet.svg",
        CustomGlyph.ModeBalance => "mode-balance.svg",
        CustomGlyph.ModeAuto => "mode-auto.svg",
        CustomGlyph.ModeTurbo => "mode-turbo.svg",
        CustomGlyph.ModeFull => "mode-full.svg",

        // Power & Charging
        CustomGlyph.PowerCharging => "power-charging.svg",
        CustomGlyph.PowerChargingLimited => "power-charging-limited.svg",
        CustomGlyph.PowerOnBattery => "power-on-battery.svg",
        CustomGlyph.PowerCareOn => "power-care-on.svg",
        CustomGlyph.PowerCareOff => "power-care-off.svg",
        CustomGlyph.PowerTravelOn => "power-travel-on.svg",
        CustomGlyph.PowerTravelOff => "power-travel-off.svg",

        // Alerts & Charger Warnings
        CustomGlyph.AlertError => "alert-error.svg",
        CustomGlyph.AlertChargerSlow => "alert-charger-slow.svg",
        CustomGlyph.AlertChargerNoPd => "alert-charger-nopd.svg",

        _ => null,
    };
}

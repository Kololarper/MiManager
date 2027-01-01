namespace XiControl.WinUI.Views.Osd;

/// <summary>
/// Maps OSD custom glyphs to editable SVG asset files under <c>Assets\Osd\*.svg</c>.
/// </summary>
public static class OsdGlyphs
{
    public enum CustomGlyph
    {
        None,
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
        MicOn,
        MicOff,
        KeyboardBacklight,
    }

    public static string? GetAssetFileName(CustomGlyph glyph) => glyph switch
    {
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
        CustomGlyph.MicOn => "mic-on.svg",
        CustomGlyph.MicOff => "mic-off.svg",
        CustomGlyph.KeyboardBacklight => "keyboard-backlight.svg",
        _ => null,
    };
}

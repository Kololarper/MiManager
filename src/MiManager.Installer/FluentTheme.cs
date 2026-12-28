using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace MiManager.Installer;

internal static class FluentTheme
{
    public static bool IsDarkTheme { get; private set; }

    public static void ApplyCurrentTheme(Application app)
    {
        bool dark = !ReadAppsUseLightTheme();
        IsDarkTheme = dark;
        var accent = ReadSystemAccentColor();

        var res = app.Resources;
        res["AccentColor"] = accent;
        res["AccentBrush"] = new SolidColorBrush(accent);
        res["AccentHoverBrush"] = new SolidColorBrush(AdjustBrightness(accent, dark ? 1.12 : 0.90));
        res["AccentPressedBrush"] = new SolidColorBrush(AdjustBrightness(accent, dark ? 0.88 : 0.80));
        res["AccentTextBrush"] = new SolidColorBrush(IsLightColor(accent) ? Color.FromRgb(0x14, 0x14, 0x14) : Colors.White);

        if (dark)
        {
            res["WindowFallbackBackgroundBrush"] = Brush(0x20, 0x20, 0x20);
            res["CardWindowBackgroundBrush"] = Brush(0x20, 0x20, 0x20);
            res["CardWindowBorderBrush"] = Brush(0xFF, 0xFF, 0xFF, 0x22);
            res["CardShadowOpacity"] = 0.42;
            res["CardBackgroundBrush"] = Brush(0x2B, 0x2B, 0x2B, 0xD8);
            res["CardBorderBrush"] = Brush(0xFF, 0xFF, 0xFF, 0x18);
            res["SubtleSurfaceBrush"] = Brush(0x34, 0x34, 0x34, 0xCC);
            res["SubtleSurfaceHoverBrush"] = Brush(0x40, 0x40, 0x40, 0xE6);
            res["SubtleSurfacePressedBrush"] = Brush(0x2A, 0x2A, 0x2A, 0xE6);
            res["CaptionIconHoverBgBrush"] = Brush(0xFF, 0xFF, 0xFF, 0x14);
            res["CaptionIconPressedBgBrush"] = Brush(0xFF, 0xFF, 0xFF, 0x0C);
            res["CaptionCloseHoverBgBrush"] = Brush(0xC4, 0x2B, 0x1C);
            res["TextPrimaryBrush"] = Brush(0xFF, 0xFF, 0xFF);
            res["TextSecondaryBrush"] = Brush(0xC2, 0xC2, 0xC2);
            res["SubtleLinkMutedBrush"] = Brush(0x9E, 0x9E, 0x9E);
            res["TextDisabledBrush"] = Brush(0x78, 0x78, 0x78);
            res["ControlDisabledBackgroundBrush"] = Brush(0x2C, 0x2C, 0x2C, 0x90);
            res["ControlDisabledBorderBrush"] = Brush(0xFF, 0xFF, 0xFF, 0x10);
            res["DangerTextBrush"] = Brush(0xFF, 0x99, 0xA4);
            res["DangerBorderBrush"] = Brush(0xFF, 0x99, 0xA4, 0x45);
            res["WarningTextBrush"] = Brush(0xFC, 0xC4, 0x49);
            res["BadgeNeutralBgBrush"] = Brush(0x3A, 0x3A, 0x3A);
            res["BadgeSuccessBgBrush"] = Brush(0x1E, 0x46, 0x20);
            res["BadgeSuccessFgBrush"] = Brush(0x8E, 0xE6, 0x96);
            res["BadgeWarningBgBrush"] = Brush(0x4A, 0x38, 0x12);
            res["BadgeWarningFgBrush"] = Brush(0xFF, 0xD1, 0x66);
            res["InfoSuccessBgBrush"] = Brush(0x1F, 0x3B, 0x24, 0xEC);
            res["InfoSuccessBorderBrush"] = Brush(0x52, 0xC4, 0x6B, 0x55);
            res["InfoWarningBgBrush"] = Brush(0x43, 0x35, 0x19, 0xEC);
            res["InfoWarningBorderBrush"] = Brush(0xFC, 0xC4, 0x49, 0x55);
            res["InfoErrorBgBrush"] = Brush(0x44, 0x27, 0x26, 0xEC);
            res["InfoErrorBorderBrush"] = Brush(0xFF, 0x7A, 0x7A, 0x60);
        }
        else
        {
            res["WindowFallbackBackgroundBrush"] = Brush(0xF3, 0xF3, 0xF3);
            res["CardWindowBackgroundBrush"] = Brush(0xF9, 0xF9, 0xF9);
            res["CardWindowBorderBrush"] = Brush(0x00, 0x00, 0x00, 0x1A);
            res["CardShadowOpacity"] = 0.22;
            res["CardBackgroundBrush"] = Brush(0xFF, 0xFF, 0xFF, 0xCC);
            res["CardBorderBrush"] = Brush(0x00, 0x00, 0x00, 0x14);
            res["SubtleSurfaceBrush"] = Brush(0xFF, 0xFF, 0xFF, 0xE8);
            res["SubtleSurfaceHoverBrush"] = Brush(0xF5, 0xF5, 0xF5, 0xFF);
            res["SubtleSurfacePressedBrush"] = Brush(0xE8, 0xE8, 0xE8, 0xFF);
            res["CaptionIconHoverBgBrush"] = Brush(0x00, 0x00, 0x00, 0x0D);
            res["CaptionIconPressedBgBrush"] = Brush(0x00, 0x00, 0x00, 0x18);
            res["CaptionCloseHoverBgBrush"] = Brush(0xC4, 0x2B, 0x1C);
            res["TextPrimaryBrush"] = Brush(0x1B, 0x1B, 0x1B);
            res["TextSecondaryBrush"] = Brush(0x5E, 0x5E, 0x5E);
            res["SubtleLinkMutedBrush"] = Brush(0x6E, 0x6E, 0x6E);
            res["TextDisabledBrush"] = Brush(0x9E, 0x9E, 0x9E);
            res["ControlDisabledBackgroundBrush"] = Brush(0xE6, 0xE6, 0xE6, 0x90);
            res["ControlDisabledBorderBrush"] = Brush(0x00, 0x00, 0x00, 0x10);
            res["DangerTextBrush"] = Brush(0xC4, 0x2B, 0x1C);
            res["DangerBorderBrush"] = Brush(0xC4, 0x2B, 0x1C, 0x40);
            res["WarningTextBrush"] = Brush(0x9D, 0x5D, 0x00);
            res["BadgeNeutralBgBrush"] = Brush(0xE5, 0xE5, 0xE5);
            res["BadgeSuccessBgBrush"] = Brush(0xDF, 0xF6, 0xDD);
            res["BadgeSuccessFgBrush"] = Brush(0x0F, 0x7B, 0x0F);
            res["BadgeWarningBgBrush"] = Brush(0xFF, 0xF4, 0xCE);
            res["BadgeWarningFgBrush"] = Brush(0x9D, 0x5D, 0x00);
            res["InfoSuccessBgBrush"] = Brush(0xDF, 0xF6, 0xDD);
            res["InfoSuccessBorderBrush"] = Brush(0x10, 0x7C, 0x10, 0x45);
            res["InfoWarningBgBrush"] = Brush(0xFF, 0xF4, 0xCE);
            res["InfoWarningBorderBrush"] = Brush(0x9D, 0x5D, 0x00, 0x45);
            res["InfoErrorBgBrush"] = Brush(0xFD, 0xE7, 0xE9);
            res["InfoErrorBorderBrush"] = Brush(0xC4, 0x2B, 0x1C, 0x45);
        }
    }

    private static SolidColorBrush Brush(byte r, byte g, byte b, byte a = 0xFF)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }

    private static bool ReadAppsUseLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v)
                return v != 0;
        }
        catch { }
        return true;
    }

    private static Color ReadSystemAccentColor()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\DWM");
            if (key?.GetValue("AccentColor") is int abgr)
            {
                byte r = (byte)(abgr & 0xFF);
                byte g = (byte)((abgr >> 8) & 0xFF);
                byte b = (byte)((abgr >> 16) & 0xFF);
                return Color.FromRgb(r, g, b);
            }
        }
        catch { }
        return Color.FromRgb(0x00, 0x67, 0xC0); // Windows 11 default Fluent Blue
    }

    private static Color AdjustBrightness(Color c, double factor)
    {
        byte Clamp(double v) => (byte)Math.Max(0, Math.Min(255, Math.Round(v)));
        return Color.FromRgb(Clamp(c.R * factor), Clamp(c.G * factor), Clamp(c.B * factor));
    }

    private static bool IsLightColor(Color c)
    {
        double luminance = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
        return luminance > 0.62;
    }
}

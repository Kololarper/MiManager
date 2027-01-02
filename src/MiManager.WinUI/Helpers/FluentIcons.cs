using System.Collections.Concurrent;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using MiManager.Diagnostics;
using MiManager.Extensions;

namespace MiManager.WinUI.Helpers;

/// <summary>
/// Fluent Color icons used for the Settings navigation sidebar categories.
/// </summary>
public enum FluentColorIcon
{
    Home,
    Battery,
    Performance,
    Display,
    Touchpad,
    Keys,
    Personalization,
    Osd,
    System,
    Developer,
    About,
}

/// <summary>
/// Monochromatic Fluent Regular 20px icons used across individual Settings pages and actions.
/// </summary>
public enum FluentRegularIcon
{
    Airplane,
    Alert,
    Apps,
    ArrowReset,
    ArrowSync,
    Battery8,
    BatteryCharge,
    BatteryCheckmark,
    BatterySaver,
    BatteryWarning,
    BotSparkle,
    BrightnessHigh,
    Broom,
    Checkmark,
    Clock,
    Color,
    CursorClick,
    DarkTheme,
    Desktop,
    DesktopPulse,
    DesktopSync,
    DeveloperBoard,
    Dismiss,
    DocumentText,
    Edit,
    Eye,
    FlashAuto,
    Folder,
    Gauge,
    Gesture,
    Globe,
    Heart,
    Info,
    KeyCommand,
    Keyboard,
    KeyboardBacklightAuto,
    KeyboardBacklightHigh,
    KeyboardBacklightLow,
    KeyboardBacklightOff,
    Laptop,
    LeafTwo,
    Lightbulb,
    LockClosed,
    MiButton,
    MoreHorizontal,
    NumberSymbol,
    Owl,
    PaintBrush,
    PanelBottom,
    PhoneVibrate,
    Play,
    PlugConnected,
    Power,
    Pulse,
    ReOrderDotsVertical,
    Rocket,
    Scales,
    Screenshot,
    Settings,
    Share,
    ShieldCheckmark,
    SlideSize,
    Sparkle,
    Tablet,
    TapDouble,
    TapSingle,
    Temperature,
    Timer,
    TopSpeed,
    WeatherMoon,
    WeatherSunny,
    WrenchScrewdriver,
}

/// <summary>
/// Centralized registry and WinUI 3 element factory for official Microsoft Fluent System Icons.
/// Color icons render via cached <see cref="SvgImageSource"/> inside <see cref="ImageIcon"/>;
/// Regular icons render as theme-reactive vector <see cref="PathIcon"/> instances from official 20px SVGs.
/// </summary>
public static class FluentIcons
{
    private const double BaseRegularViewBoxSize = 20.0;

    private static readonly Dictionary<FluentColorIcon, SvgImageSource> ColorSourceCache = new();
    private static readonly ConcurrentDictionary<FluentRegularIcon, string?> RegularPathCache = new();

    public static string GetColorFileName(FluentColorIcon icon) => icon switch
    {
        FluentColorIcon.Home => "home.svg",
        FluentColorIcon.Battery => "battery.svg",
        FluentColorIcon.Performance => "performance.svg",
        FluentColorIcon.Display => "display.svg",
        FluentColorIcon.Touchpad => "touchpad.svg",
        FluentColorIcon.Keys => "keys.svg",
        FluentColorIcon.Personalization => "personalization.svg",
        FluentColorIcon.Osd => "osd.svg",
        FluentColorIcon.System => "system.svg",
        FluentColorIcon.Developer => "developer.svg",
        FluentColorIcon.About => "about.svg",
        _ => throw new ArgumentOutOfRangeException(nameof(icon), icon, null),
    };

    public static string GetRegularFileName(FluentRegularIcon icon) => icon switch
    {
        FluentRegularIcon.Airplane => "airplane.svg",
        FluentRegularIcon.Alert => "alert.svg",
        FluentRegularIcon.Apps => "apps.svg",
        FluentRegularIcon.ArrowReset => "arrow_reset.svg",
        FluentRegularIcon.ArrowSync => "arrow_sync.svg",
        FluentRegularIcon.Battery8 => "battery_8.svg",
        FluentRegularIcon.BatteryCharge => "battery_charge.svg",
        FluentRegularIcon.BatteryCheckmark => "battery_checkmark.svg",
        FluentRegularIcon.BatterySaver => "battery_saver.svg",
        FluentRegularIcon.BatteryWarning => "battery_warning.svg",
        FluentRegularIcon.BotSparkle => "bot_sparkle.svg",
        FluentRegularIcon.BrightnessHigh => "brightness_high.svg",
        FluentRegularIcon.Broom => "broom.svg",
        FluentRegularIcon.Checkmark => "checkmark.svg",
        FluentRegularIcon.Clock => "clock.svg",
        FluentRegularIcon.Color => "color.svg",
        FluentRegularIcon.CursorClick => "cursor_click.svg",
        FluentRegularIcon.DarkTheme => "dark_theme.svg",
        FluentRegularIcon.Desktop => "desktop.svg",
        FluentRegularIcon.DesktopPulse => "desktop_pulse.svg",
        FluentRegularIcon.DesktopSync => "desktop_sync.svg",
        FluentRegularIcon.DeveloperBoard => "developer_board.svg",
        FluentRegularIcon.Dismiss => "dismiss.svg",
        FluentRegularIcon.DocumentText => "document_text.svg",
        FluentRegularIcon.Edit => "edit.svg",
        FluentRegularIcon.Eye => "eye.svg",
        FluentRegularIcon.FlashAuto => "flash_auto.svg",
        FluentRegularIcon.Folder => "folder.svg",
        FluentRegularIcon.Gauge => "gauge.svg",
        FluentRegularIcon.Gesture => "gesture.svg",
        FluentRegularIcon.Globe => "globe.svg",
        FluentRegularIcon.Heart => "heart.svg",
        FluentRegularIcon.Info => "info.svg",
        FluentRegularIcon.KeyCommand => "key_command.svg",
        FluentRegularIcon.Keyboard => "keyboard.svg",
        FluentRegularIcon.KeyboardBacklightAuto => "keyboard_backlight_auto.svg",
        FluentRegularIcon.KeyboardBacklightHigh => "keyboard_backlight_high.svg",
        FluentRegularIcon.KeyboardBacklightLow => "keyboard_backlight_low.svg",
        FluentRegularIcon.KeyboardBacklightOff => "keyboard_backlight_off.svg",
        FluentRegularIcon.Laptop => "laptop.svg",
        FluentRegularIcon.LeafTwo => "leaf_two.svg",
        FluentRegularIcon.Lightbulb => "lightbulb.svg",
        FluentRegularIcon.LockClosed => "lock_closed.svg",
        FluentRegularIcon.MiButton => "mi_button.svg",
        FluentRegularIcon.MoreHorizontal => "more_horizontal.svg",
        FluentRegularIcon.NumberSymbol => "number_symbol.svg",
        FluentRegularIcon.Owl => "owl.svg",
        FluentRegularIcon.PaintBrush => "paint_brush.svg",
        FluentRegularIcon.PanelBottom => "panel_bottom.svg",
        FluentRegularIcon.PhoneVibrate => "phone_vibrate.svg",
        FluentRegularIcon.Play => "play.svg",
        FluentRegularIcon.PlugConnected => "plug_connected.svg",
        FluentRegularIcon.Power => "power.svg",
        FluentRegularIcon.Pulse => "pulse.svg",
        FluentRegularIcon.ReOrderDotsVertical => "re_order_dots_vertical.svg",
        FluentRegularIcon.Rocket => "rocket.svg",
        FluentRegularIcon.Scales => "scales.svg",
        FluentRegularIcon.Screenshot => "screenshot.svg",
        FluentRegularIcon.Settings => "settings.svg",
        FluentRegularIcon.Share => "share.svg",
        FluentRegularIcon.ShieldCheckmark => "shield_checkmark.svg",
        FluentRegularIcon.SlideSize => "slide_size.svg",
        FluentRegularIcon.Sparkle => "sparkle.svg",
        FluentRegularIcon.Tablet => "tablet.svg",
        FluentRegularIcon.TapDouble => "tap_double.svg",
        FluentRegularIcon.TapSingle => "tap_single.svg",
        FluentRegularIcon.Temperature => "temperature.svg",
        FluentRegularIcon.Timer => "timer.svg",
        FluentRegularIcon.TopSpeed => "top_speed.svg",
        FluentRegularIcon.WeatherMoon => "weather_moon.svg",
        FluentRegularIcon.WeatherSunny => "weather_sunny.svg",
        FluentRegularIcon.WrenchScrewdriver => "wrench_screwdriver.svg",
        _ => throw new ArgumentOutOfRangeException(nameof(icon), icon, null),
    };

    /// <summary>
    /// Clears cached <see cref="SvgImageSource"/> instances so reclaimed windows release rasterized icon surfaces.
    /// Must be called on the UI thread.
    /// </summary>
    public static void ClearColorSourceCache() => ColorSourceCache.Clear();

    /// <summary>
    /// Creates a full-color Fluent icon element for main Settings navigation categories.
    /// </summary>
    public static IconElement CreateColorIcon(FluentColorIcon icon, double size = 20)
    {
        if (!ColorSourceCache.TryGetValue(icon, out var source))
        {
            string fullPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Icons", "Color", GetColorFileName(icon));
            if (File.Exists(fullPath))
            {
                try
                {
                    source = new SvgImageSource(new Uri(fullPath))
                    {
                        RasterizePixelWidth = 64,
                        RasterizePixelHeight = 64,
                    };
                    ColorSourceCache[icon] = source;
                }
                catch (Exception ex)
                {
                    AppLog.Ex($"FluentIcons.CreateColorIcon({icon})", ex);
                    source = null;
                }
            }
        }

        if (source is not null)
        {
            return new ImageIcon
            {
                Source = source,
                Width = size,
                Height = size,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        return CreateRegularIcon(FallbackRegular(icon), size);
    }

    /// <summary>Returns cached normalized XAML path markup (<c>20×20</c> coordinate space) for a Regular SVG icon.</summary>
    public static string? GetRegularPathData(FluentRegularIcon icon) =>
        RegularPathCache.GetOrAdd(icon, static key =>
        {
            string fullPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Icons", "Regular", GetRegularFileName(key));
            if (!File.Exists(fullPath))
                return null;
            try
            {
                return FluentSvgPathExtractor.TryExtractXamlPathData(File.ReadAllText(fullPath));
            }
            catch (Exception ex)
            {
                AppLog.Ex($"FluentIcons.LoadRegularPath({key})", ex);
                return null;
            }
        });

    /// <summary>
    /// Creates a crisp monochromatic Fluent Regular <see cref="PathIcon"/> that automatically
    /// follows the enclosing foreground / Windows 11 theme brushes.
    /// </summary>
    public static IconElement CreateRegularIcon(
        FluentRegularIcon icon,
        double size = 20,
        Brush? foreground = null,
        double opacity = 1.0)
    {
        string? pathData = GetRegularPathData(icon);

        if (!string.IsNullOrEmpty(pathData))
        {
            try
            {
                var geometry = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), pathData);
                if (Math.Abs(size - BaseRegularViewBoxSize) > 0.01)
                {
                    double scale = size / BaseRegularViewBoxSize;
                    geometry.Transform = new ScaleTransform { ScaleX = scale, ScaleY = scale };
                }

                var pathIcon = new PathIcon
                {
                    Data = geometry,
                    Width = size,
                    Height = size,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Opacity = opacity,
                };
                if (foreground is not null)
                    pathIcon.Foreground = foreground;
                return pathIcon;
            }
            catch (Exception ex)
            {
                AppLog.Ex($"FluentIcons.CreateRegularIcon({icon})", ex);
            }
        }

        var fallback = new FontIcon
        {
            Glyph = "\uE946",
            FontSize = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = opacity,
        };
        if (foreground is not null)
            fallback.Foreground = foreground;
        return fallback;
    }

    private static FluentRegularIcon FallbackRegular(FluentColorIcon icon) => icon switch
    {
        FluentColorIcon.Home => FluentRegularIcon.Apps,
        FluentColorIcon.Battery => FluentRegularIcon.BatteryCharge,
        FluentColorIcon.Performance => FluentRegularIcon.Gauge,
        FluentColorIcon.Display => FluentRegularIcon.Laptop,
        FluentColorIcon.Touchpad => FluentRegularIcon.TapSingle,
        FluentColorIcon.Keys => FluentRegularIcon.Keyboard,
        FluentColorIcon.Personalization => FluentRegularIcon.PaintBrush,
        FluentColorIcon.Osd => FluentRegularIcon.Alert,
        FluentColorIcon.System => FluentRegularIcon.WrenchScrewdriver,
        FluentColorIcon.About => FluentRegularIcon.Info,
        _ => FluentRegularIcon.Info,
    };
}

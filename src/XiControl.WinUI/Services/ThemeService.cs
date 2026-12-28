using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.UI.ViewManagement;
using XiControl.SystemIntegration;
using XiControl.Ui;
using XiControl.WinUI.Helpers;

namespace XiControl.WinUI.Services;

/// <summary>
/// Manages live Light / Dark / System theme synchronization across WinUI 3 windows,
/// DWM immersive dark mode backdrops (Mica / Acrylic), title bar caption buttons, and Windows accent colors.
/// Reads the real logged-in session user's theme (<see cref="Theme.IsDark"/>) so elevated UAC / Administrator Protection
/// never breaks "Follow Windows" mode.
/// </summary>
public static class ThemeService
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    private static readonly object AccentLock = new();
    private static readonly UISettings? UiSettings = CreateUiSettings();
    private static Windows.UI.Color? _cachedDarkAccent;
    private static Windows.UI.Color? _cachedLightAccent;

    public static event Action? AppThemeChanged;

    private static UISettings? CreateUiSettings()
    {
        try
        {
            var s = new UISettings();
            s.ColorValuesChanged += (_, _) =>
            {
                InvalidateAccentCache();
                UiDispatcher.Post(NotifyAppThemeChanged);
            };
            return s;
        }
        catch
        {
            return null;
        }
    }

    public static void InvalidateAccentCache()
    {
        lock (AccentLock)
        {
            _cachedDarkAccent = null;
            _cachedLightAccent = null;
        }
    }

    public static void NotifyAppThemeChanged() => AppThemeChanged?.Invoke();

    public static bool ResolveAppIsDark(string? appTheme) => appTheme?.ToLowerInvariant() switch
    {
        "dark" => true,
        "light" => false,
        _ => Theme.IsDark(),
    };

    public static bool ResolveFlyoutIsDark(string? flyoutTheme) => flyoutTheme?.ToLowerInvariant() switch
    {
        "light" => false,
        "system" => Theme.IsDark(),
        _ => true,
    };

    public static Windows.UI.Color GetWindowsAccentColor(bool isDark)
    {
        lock (AccentLock)
        {
            var cached = isDark ? _cachedDarkAccent : _cachedLightAccent;
            if (cached is { } hit)
                return hit;

            Windows.UI.Color col;
            try
            {
                var settings = UiSettings ?? new UISettings();
                col = settings.GetColorValue(isDark ? UIColorType.AccentLight2 : UIColorType.AccentDark1);
            }
            catch
            {
                col = isDark
                    ? Windows.UI.Color.FromArgb(255, 96, 205, 255)
                    : Windows.UI.Color.FromArgb(255, 0, 95, 184);
            }

            if (isDark) _cachedDarkAccent = col;
            else _cachedLightAccent = col;
            return col;
        }
    }

    public static void ApplyToWindow(Window window, FrameworkElement root, AppWindow appWindow, bool isDark, bool updateTitleBarButtons = false)
    {
        root.RequestedTheme = isDark ? ElementTheme.Dark : ElementTheme.Light;

        nint hwnd = WindowInterop.GetHwnd(window);
        int darkFlag = isDark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkFlag, sizeof(int));

        if (updateTitleBarButtons && AppWindowTitleBar.IsCustomizationSupported())
        {
            var tb = appWindow.TitleBar;
            tb.BackgroundColor = Colors.Transparent;
            tb.InactiveBackgroundColor = Colors.Transparent;
            tb.ButtonBackgroundColor = Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Colors.Transparent;

            if (isDark)
            {
                tb.ButtonForegroundColor = Windows.UI.Color.FromArgb(255, 240, 240, 240);
                tb.ButtonHoverForegroundColor = Colors.White;
                tb.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(28, 255, 255, 255);
                tb.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(18, 255, 255, 255);
                tb.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(140, 200, 200, 200);
            }
            else
            {
                tb.ButtonForegroundColor = Windows.UI.Color.FromArgb(255, 26, 26, 26);
                tb.ButtonHoverForegroundColor = Colors.Black;
                tb.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(18, 0, 0, 0);
                tb.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(30, 0, 0, 0);
                tb.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(140, 90, 90, 90);
            }
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);
}

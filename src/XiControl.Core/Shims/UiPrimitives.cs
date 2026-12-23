using System.Runtime.InteropServices;

namespace XiControl.Ui;

public enum EdgeLevel { Brightness, Volume }

public enum OsdKind
{
    Charging, ChargingLimited, OnBattery,
    Eco, Quiet, Auto, Turbo, Full, Balance,
    CareOn, CareOff,
    MicOn, MicOff,
    Backlight, BacklightMid, BacklightOff, BacklightAuto,
    FnLockOn, FnLockOff,
    CapsLockOn, CapsLockOff,
    NumLockOn, NumLockOff,
    WinKeyLockOn, WinKeyLockOff,
    RefreshRate, RefreshRateOff,
    Travel, TravelOff,
    TouchpadOn, TouchpadOff,
    TouchscreenOn, TouchscreenOff,
    AutoBrightOn, AutoBrightOff,
    OwlOn, OwlOff,
    Error,
}

public enum ChargeBadge { None, Slow, NoPd }

public enum OsdPosition
{
    TopLeft, Top, TopRight,
    Left, Center, Right,
    BottomLeft, Bottom, BottomRight,
}

public enum LockOsd { CapsLock, NumLock, FnLock, WinKeyLock }

public enum StartStrategy { None, Restore, Pin, Profiles }

public static class Theme
{
    private const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static bool IsDark()
    {
        try
        {
            using var k = Config.SessionUser.OpenUserKey(Personalize);
            if (k?.GetValue("AppsUseLightTheme") is int v) return v == 0;
        }
        catch { /* default light */ }
        return false;
    }

    public static bool TaskbarIsLight()
    {
        try
        {
            using var k = Config.SessionUser.OpenUserKey(Personalize);
            if (k?.GetValue("SystemUsesLightTheme") is int v) return v != 0;
        }
        catch { /* default dark */ }
        return false;
    }
}

public static class FlyoutPalette
{
    public static bool Dark { get; private set; } = true;

    public static void Apply(string? flyoutTheme) => Dark = flyoutTheme switch
    {
        "light" => false,
        "system" => Theme.IsDark(),
        _ => true,
    };

    public static Color Card => Dark ? Color.FromArgb(28, 28, 30) : Color.FromArgb(243, 243, 245);
    public static Color Border => Dark ? Color.FromArgb(70, 70, 74) : Color.FromArgb(200, 200, 205);
    public static Color Text => Dark ? Color.FromArgb(238, 238, 238) : Color.FromArgb(26, 26, 26);
    public static Color Dim => Dark ? Color.FromArgb(170, 170, 175) : Color.FromArgb(96, 96, 102);
    public static Color Cell => Dark ? Color.FromArgb(42, 42, 45) : Color.FromArgb(232, 232, 236);
    public static Color CellHover => Dark ? Color.FromArgb(52, 52, 56) : Color.FromArgb(222, 222, 227);
    public static Color PlotBg => Dark ? Color.FromArgb(38, 38, 41) : Color.FromArgb(233, 233, 237);
    public static Color PlotGrid => Dark ? Color.FromArgb(50, 50, 54) : Color.FromArgb(216, 216, 221);

    public static Color Green => Color.FromArgb(52, 199, 89);
    public static Color Blue => Color.FromArgb(90, 170, 255);
    public static Color Orange => Color.FromArgb(255, 149, 0);
    public static Color Red => Color.FromArgb(255, 82, 82);
}

public static class OsdPlacement
{
    public const int Margin = 24;
    private const double MiddleBand = 0.60;

    public static Point Locate(Rectangle wa, Size osd, OsdPosition pos, int margin)
    {
        int col = (int)pos % 3, row = (int)pos / 3;

        int x = col switch
        {
            0 => wa.Left + margin,
            2 => wa.Right - osd.Width - margin,
            _ => wa.Left + (wa.Width - osd.Width) / 2,
        };

        int y = row switch
        {
            0 => wa.Top + margin,
            2 => wa.Bottom - osd.Height - margin,
            _ => wa.Top + (int)(wa.Height * MiddleBand),
        };

        if (row == 1) y = Math.Min(y, wa.Bottom - osd.Height - margin);

        return new Point(Math.Max(wa.Left, x), Math.Max(wa.Top, y));
    }

    /// <summary>
    /// Win32 replacement for Screen.FromHandle / Screen.FromPoint: returns the working area
    /// and DPI scale of the monitor containing the active window (or cursor fallback).
    /// </summary>
    public static (Rectangle WorkArea, uint Dpi) TargetWorkArea()
    {
        try
        {
            nint hMonitor = 0;
            nint fg = GetForegroundWindow();
            if (fg != 0)
                hMonitor = MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST);
            if (hMonitor == 0 && GetCursorPos(out var pt))
                hMonitor = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);

            if (hMonitor != 0)
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfoW(hMonitor, ref info))
                {
                    uint dpiX = 96;
                    _ = GetDpiForMonitor(hMonitor, 0, out dpiX, out _);
                    var rc = info.rcWork;
                    return (new Rectangle(rc.Left, rc.Top, rc.Right - rc.Left, rc.Bottom - rc.Top), dpiX == 0 ? 96u : dpiX);
                }
            }
        }
        catch (Exception ex) { Log.Ex("OsdPlacement.TargetWorkArea", ex); }
        return (new Rectangle(0, 0, 1920, 1080), 96u);
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(nint hMonitor, ref MONITORINFO lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint hmonitor, int dpiType, out uint dpiX, out uint dpiY);
}

public static class OsdOpacity
{
    public const int MaxPercent = 80;
    public const double FullFadeStep = 0.08;
    public static int Clamp(int percent) => Math.Clamp(percent, 0, MaxPercent);
    public static double Base(int percent) => 1.0 - Clamp(percent) / 100.0;
    public static double FadeStep(double baseOpacity) => FullFadeStep * baseOpacity;
}

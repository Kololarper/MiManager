using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;
using MiManager.Extensions;

namespace MiManager.WinUI.Helpers;

/// <summary>
/// Win32 + AppWindow interop helpers for Windows 11 flyouts, OSDs, DWM attributes, and taskbar monitor geometry.
/// </summary>
public static class WindowInterop
{
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const long WS_POPUP = 0x80000000L;
    private const long WS_CAPTION = 0x00C00000L;
    private const long WS_THICKFRAME = 0x00040000L;
    private const long WS_MINIMIZEBOX = 0x00020000L;
    private const long WS_MAXIMIZEBOX = 0x00010000L;
    private const long WS_SYSMENU = 0x00080000L;

    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_TOPMOST = 0x00000008L;
    private const long WS_EX_APPWINDOW = 0x00040000L;
    private const long WS_EX_LAYERED = 0x00080000L;
    private const long WS_EX_TRANSPARENT = 0x00000020L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;
    private const uint LWA_ALPHA = 0x00000002u;

    private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const uint DWMWA_COLOR_NONE = 0xFFFFFFFEu;
    private const int DWMWCP_ROUND = 2;

    private static readonly nint HWND_TOPMOST = -1;
    private static readonly nint HWND_NOTOPMOST = -2;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_NOCOPYBITS = 0x0100;
    private const uint SWP_NOOWNERZORDER = 0x0200;

    public readonly record struct MonitorBounds(
        nint MonitorHandle,
        System.Drawing.Rectangle Monitor,
        System.Drawing.Rectangle WorkArea,
        double Scale);

    public static nint GetHwnd(Window window) => WindowNative.GetWindowHandle(window);

    public static AppWindow GetAppWindow(Window window)
    {
        nint hwnd = GetHwnd(window);
        WindowId id = Win32Interop.GetWindowIdFromWindow(hwnd);
        return AppWindow.GetFromWindowId(id);
    }

    public static double GetDpiScale(Window window)
    {
        uint dpi = GetDpiForWindow(GetHwnd(window));
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    /// <summary>
    /// Configures a WinUI 3 window as a borderless rounded Windows 11 flyout/OSD, disabling DWM's built-in
    /// fade transition so our VSync <see cref="HwndSlideAnimator"/> controls window motion cleanly.
    /// </summary>
    public static void MakeBorderlessFlyout(Window window, bool noActivate = false, bool hideDwmBorder = false, bool clickThrough = false)
    {
        nint hwnd = GetHwnd(window);
        var appWin = GetAppWindow(window);
        appWin.IsShownInSwitchers = false;

        if (appWin.Presenter is OverlappedPresenter p)
        {
            p.IsResizable = false;
            p.IsMaximizable = false;
            p.IsMinimizable = false;
            p.IsAlwaysOnTop = true;
            p.SetBorderAndTitleBar(false, false);
        }

        long style = GetWindowLongPtrW(hwnd, GWL_STYLE);
        style &= ~(WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU);
        style |= WS_POPUP;
        SetWindowLongPtrW(hwnd, GWL_STYLE, (nint)style);

        long exStyle = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
        exStyle &= ~WS_EX_APPWINDOW;
        exStyle |= WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
        if (noActivate) exStyle |= WS_EX_NOACTIVATE;
        if (clickThrough) exStyle |= WS_EX_TRANSPARENT | WS_EX_LAYERED;
        SetWindowLongPtrW(hwnd, GWL_EXSTYLE, (nint)exStyle);
        if (clickThrough)
            _ = SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);

        int corner = DWMWCP_ROUND;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

        if (hideDwmBorder)
        {
            uint noBorder = DWMWA_COLOR_NONE;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref noBorder, sizeof(uint));
        }

        int disableDwmFade = 1;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref disableDwmFade, sizeof(int));

        _ = SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    public static void SetAlwaysOnTop(Window window, bool alwaysOnTop)
    {
        nint hwnd = GetHwnd(window);
        var appWin = GetAppWindow(window);
        if (appWin.Presenter is OverlappedPresenter p)
            p.IsAlwaysOnTop = alwaysOnTop;

        long exStyle = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
        if (alwaysOnTop) exStyle |= WS_EX_TOPMOST;
        else exStyle &= ~WS_EX_TOPMOST;
        SetWindowLongPtrW(hwnd, GWL_EXSTYLE, (nint)exStyle);

        _ = SetWindowPos(hwnd, alwaysOnTop ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    public static void SetClickThrough(Window window, bool clickThrough)
    {
        nint hwnd = GetHwnd(window);
        long exStyle = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
        if (clickThrough)
        {
            exStyle |= WS_EX_TRANSPARENT | WS_EX_LAYERED;
            SetWindowLongPtrW(hwnd, GWL_EXSTYLE, (nint)exStyle);
            _ = SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
        }
        else
        {
            exStyle &= ~WS_EX_TRANSPARENT;
            SetWindowLongPtrW(hwnd, GWL_EXSTYLE, (nint)exStyle);
        }
    }

    public static void MoveFast(nint hwnd, int x, int y)
    {
        _ = SetWindowPos(hwnd, 0, x, y, 0, 0,
            SWP_NOSIZE | SWP_NOZORDER | SWP_NOOWNERZORDER | SWP_NOACTIVATE);
    }

    public static void ResizeAndMoveFast(nint hwnd, int x, int y, int widthPx, int heightPx)
    {
        _ = SetWindowPos(hwnd, 0, x, y, widthPx, heightPx,
            SWP_NOZORDER | SWP_NOOWNERZORDER | SWP_NOACTIVATE | SWP_NOCOPYBITS);
    }

    public static void SetWindowAlpha(nint hwnd, byte alpha)
    {
        long exStyle = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
        bool hasLayered = (exStyle & WS_EX_LAYERED) != 0;
        if (alpha < 255)
        {
            if (!hasLayered)
                SetWindowLongPtrW(hwnd, GWL_EXSTYLE, (nint)(exStyle | WS_EX_LAYERED));
            _ = SetLayeredWindowAttributes(hwnd, 0, alpha, LWA_ALPHA);
        }
        else if (hasLayered)
        {
            _ = SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
        }
    }

    public static void MoveAndResizeFast(nint hwnd, int x, int y, int widthPx, int heightPx, bool behindTaskbar = false, nint hMon = 0)
    {
        nint insertAfter = behindTaskbar ? ResolveTaskbarInsertAfter(hMon) : HWND_TOPMOST;
        _ = SetWindowPos(hwnd, insertAfter, x, y, widthPx, heightPx,
            SWP_NOOWNERZORDER | SWP_NOACTIVATE);
    }

    /// <summary>
    /// Tucks a topmost flyout/OSD window immediately behind the Windows 11 taskbar (<c>Shell_TrayWnd</c> /
    /// <c>Shell_SecondaryTrayWnd</c>) while keeping it above all normal desktop apps, so bottom slide-in and
    /// slide-out animations emerge cleanly from behind the taskbar instead of drawing over taskbar icons.
    /// </summary>
    public static void PlaceBehindTaskbar(nint hwnd, nint hMon = 0)
    {
        nint insertAfter = ResolveTaskbarInsertAfter(hMon);
        _ = SetWindowPos(hwnd, insertAfter, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOOWNERZORDER | SWP_NOACTIVATE);
    }

    private static nint ResolveTaskbarInsertAfter(nint hMon)
    {
        nint primaryTray = FindWindowW("Shell_TrayWnd", null);
        if (IsTopmostTaskbarOnMonitor(primaryTray, hMon))
            return primaryTray;

        if (hMon != 0)
        {
            nint sec = 0;
            while ((sec = FindWindowExW(0, sec, "Shell_SecondaryTrayWnd", null)) != 0)
            {
                if (IsTopmostTaskbarOnMonitor(sec, hMon))
                    return sec;
            }
        }

        if (primaryTray != 0 && IsTopmostWindow(primaryTray))
            return primaryTray;

        return HWND_TOPMOST;
    }

    private static bool IsTopmostTaskbarOnMonitor(nint trayHwnd, nint hMon)
    {
        if (trayHwnd == 0 || !IsWindowVisible(trayHwnd) || !IsTopmostWindow(trayHwnd))
            return false;
        if (hMon == 0)
            return true;
        return MonitorFromWindow(trayHwnd, 0 /* MONITOR_DEFAULTTONULL */) == hMon;
    }

    private static bool IsTopmostWindow(nint hwnd) =>
        (GetWindowLongPtrW(hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;

    /// <summary>Returns full monitor bounds, work area (excluding taskbar), and DPI scale for the monitor at cursor or foreground window.</summary>
    public static MonitorBounds GetActiveMonitorBounds(bool preferCursorMonitor)
    {
        nint hMon = 0;
        if (!preferCursorMonitor)
        {
            nint fg = GetForegroundWindow();
            if (fg != 0) hMon = MonitorFromWindow(fg, 2 /* MONITOR_DEFAULTTONEAREST */);
        }
        if (hMon == 0)
        {
            GetCursorPos(out var cursor);
            hMon = MonitorFromPoint(cursor, 2 /* MONITOR_DEFAULTTONEAREST */);
        }

        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (hMon != 0 && GetMonitorInfoW(hMon, ref mi))
        {
            uint dpiX = 96;
            _ = GetDpiForMonitor(hMon, 0, out dpiX, out _);
            double scale = dpiX > 0 ? dpiX / 96.0 : 1.0;

            var mon = new System.Drawing.Rectangle(
                mi.rcMonitor.Left, mi.rcMonitor.Top,
                mi.rcMonitor.Right - mi.rcMonitor.Left,
                mi.rcMonitor.Bottom - mi.rcMonitor.Top);
            var wa = new System.Drawing.Rectangle(
                mi.rcWork.Left, mi.rcWork.Top,
                mi.rcWork.Right - mi.rcWork.Left,
                mi.rcWork.Bottom - mi.rcWork.Top);
            return new MonitorBounds(hMon, mon, wa, scale);
        }

        return new MonitorBounds(
            0,
            new System.Drawing.Rectangle(0, 0, 1920, 1080),
            new System.Drawing.Rectangle(0, 0, 1920, 1032),
            1.0);
    }

    /// <summary>Returns monitor bounds for the primary display (used when OSD monitor mode is "primary").</summary>
    public static MonitorBounds GetPrimaryMonitorBounds()
    {
        nint hMon = MonitorFromPoint(new POINT { X = 0, Y = 0 }, 1 /* MONITOR_DEFAULTTOPRIMARY */);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (hMon != 0 && GetMonitorInfoW(hMon, ref mi))
        {
            uint dpiX = 96;
            _ = GetDpiForMonitor(hMon, 0, out dpiX, out _);
            double scale = dpiX > 0 ? dpiX / 96.0 : 1.0;
            var mon = new System.Drawing.Rectangle(
                mi.rcMonitor.Left, mi.rcMonitor.Top,
                mi.rcMonitor.Right - mi.rcMonitor.Left,
                mi.rcMonitor.Bottom - mi.rcMonitor.Top);
            var wa = new System.Drawing.Rectangle(
                mi.rcWork.Left, mi.rcWork.Top,
                mi.rcWork.Right - mi.rcWork.Left,
                mi.rcWork.Bottom - mi.rcWork.Top);
            return new MonitorBounds(hMon, mon, wa, scale);
        }
        return GetActiveMonitorBounds(preferCursorMonitor: false);
    }

    public static MonitorBounds GetOsdMonitorBounds(string? monitorMode) =>
        string.Equals(monitorMode, "primary", StringComparison.OrdinalIgnoreCase)
            ? GetPrimaryMonitorBounds()
            : GetActiveMonitorBounds(preferCursorMonitor: false);

    /// <summary>Computes target (resting) and hidden (off-bottom / behind taskbar) coordinates for the Quick Settings flyout.</summary>
    public static (int X, int RestY, int HiddenY, int WidthPx, int HeightPx, nint MonitorHandle) ComputeQuickFlyoutPlacement(
        double widthDip, double heightDip, int marginDip = 12)
    {
        var b = GetActiveMonitorBounds(preferCursorMonitor: true);
        int wPx = (int)Math.Round(widthDip * b.Scale);
        int hPx = (int)Math.Round(heightDip * b.Scale);
        int marginPx = (int)Math.Round(marginDip * b.Scale);

        var wa = b.WorkArea;
        var mon = b.Monitor;

        int x = wa.Right - wPx - marginPx;
        if (wa.Left > mon.Left) // left-docked taskbar
            x = wa.Left + marginPx;

        if (wa.Top > mon.Top) // top-docked taskbar: slide down from top edge
        {
            int restY = wa.Top + marginPx;
            int hiddenY = mon.Top - hPx + 1;
            return (x, restY, hiddenY, wPx, hPx, b.MonitorHandle);
        }
        else // standard bottom taskbar (or auto-hide bottom): slide straight up from behind taskbar / bottom screen edge
        {
            int restY = wa.Bottom - hPx - marginPx;
            int hiddenY = mon.Bottom - 1;
            return (x, restY, hiddenY, wPx, hPx, b.MonitorHandle);
        }
    }

    public static (int X, int Y) ClampToVisibleMonitor(int x, int y, int widthPx, int heightPx)
    {
        var rect = new RECT { Left = x, Top = y, Right = x + Math.Max(1, widthPx), Bottom = y + Math.Max(1, heightPx) };
        nint hMon = MonitorFromRect(ref rect, 2 /* MONITOR_DEFAULTTONEAREST */);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (hMon != 0 && GetMonitorInfoW(hMon, ref mi))
        {
            return DisplayGeometry.ClampToWorkArea(
                x, y, widthPx, heightPx,
                mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom);
        }

        var fallback = GetActiveMonitorBounds(preferCursorMonitor: false).WorkArea;
        return DisplayGeometry.ClampToWorkArea(
            x, y, widthPx, heightPx,
            fallback.Left, fallback.Top, fallback.Right, fallback.Bottom);
    }

    public static bool TryGetWindowRectPx(nint hwnd, out int x, out int y, out int widthPx, out int heightPx)
    {
        x = y = widthPx = heightPx = 0;
        if (hwnd == 0 || !GetWindowRect(hwnd, out var rc))
            return false;

        int w = rc.Right - rc.Left;
        int h = rc.Bottom - rc.Top;
        if (w <= 0 || h <= 0)
            return false;

        x = rc.Left;
        y = rc.Top;
        widthPx = w;
        heightPx = h;
        return true;
    }

    public static void BringToFront(Window window)
    {
        nint hwnd = GetHwnd(window);
        _ = ShowWindow(hwnd, 5 /* SW_SHOW */);
        _ = SetForegroundWindow(hwnd);
    }

    public static void ShowMessageBox(string text, string caption, bool isError = true)
    {
        // Split first paragraph as main instruction for modern Windows TaskDialog presentation.
        string main = caption;
        string body = text;
        int split = text.IndexOf("\n\n", StringComparison.Ordinal);
        if (split > 0)
        {
            main = text[..split].Trim();
            body = text[(split + 2)..].Trim();
        }

        try
        {
            nint icon = isError ? new nint(-2) /* TD_ERROR_ICON */ : new nint(-3) /* TD_INFORMATION_ICON */;
            int rc = TaskDialog(0, 0, caption, main, body, 1 /* TDCBF_OK_BUTTON */, icon, out _);
            if (rc == 0) return;
        }
        catch { /* fall back to MessageBoxW */ }

        uint flags = 0x00000000u | (isError ? 0x00000010u : 0x00000040u);
        _ = MessageBoxW(0, text, caption, flags);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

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

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowExW(nint hWndParent, nint hWndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromRect(ref RECT lprc, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(nint hMonitor, ref MONITORINFO lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtrW(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(nint hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref uint attrValue, int attrSize);

    [DllImport("comctl32.dll", CharSet = CharSet.Unicode)]
    private static extern int TaskDialog(
        nint hwndOwner,
        nint hInstance,
        string pszWindowTitle,
        string pszMainInstruction,
        string pszContent,
        int dwCommonButtons,
        nint pszIcon,
        out int pnButton);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint hWnd, string lpText, string lpCaption, uint uType);
}

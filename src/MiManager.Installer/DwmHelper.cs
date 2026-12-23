using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace MiManager.Installer;

internal static class DwmHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaSystemBackdropType = 38;

    private const int DwmwcpRound = 2;
    private const int DwmSbtMainWindow = 2; // Mica

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left, Right, Top, Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins pMarInset);

    public static bool SupportsMica =>
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);

    public static void ApplyWindows11Frame(Window window, bool isDark)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        int dark = isDark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));

        int round = DwmwcpRound;
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int));

        if (SupportsMica)
        {
            if (HwndSource.FromHwnd(hwnd) is { CompositionTarget: not null } src)
                src.CompositionTarget.BackgroundColor = Colors.Transparent;

            var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            _ = DwmExtendFrameIntoClientArea(hwnd, ref margins);

            int mica = DwmSbtMainWindow;
            if (DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref mica, sizeof(int)) == 0)
            {
                window.Background = Brushes.Transparent;
                return;
            }
        }

        // Clean Fluent solid fallback on Windows 10 / 21H2
        window.Background = (Brush)Application.Current.Resources["WindowFallbackBackgroundBrush"];
    }
}

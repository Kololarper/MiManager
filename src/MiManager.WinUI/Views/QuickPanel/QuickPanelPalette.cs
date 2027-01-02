using Microsoft.UI;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MiManager.WinUI.Services;

namespace MiManager.WinUI.Views.QuickPanel;

/// <summary>
/// Windows 11 Fluent palette &amp; elevation-border factory for Quick Settings.
/// Uses subtle top-lit elevation gradient strokes matching WinUI 3 <c>ControlElevationBorderBrush</c>
/// and <c>AccentControlElevationBorderBrush</c>.
/// </summary>
internal sealed class QuickPanelPalette
{
    private string? _appliedThemeKey;

    public bool IsDark { get; private set; } = true;
    public Windows.UI.Color AccentColor { get; private set; }

    public SolidColorBrush PrimaryText { get; private set; } = new(Colors.White);
    public SolidColorBrush SecondaryText { get; private set; } = new(Colors.Gray);
    public SolidColorBrush InactivePillBg { get; private set; } = new(Colors.Transparent);
    public SolidColorBrush DisabledPillBg { get; private set; } = new(Colors.Transparent);
    public Brush InactivePillBorder { get; private set; } = new SolidColorBrush(Colors.Transparent);
    public Brush AccentPillBorder { get; private set; } = new SolidColorBrush(Colors.Transparent);
    public SolidColorBrush Accent { get; private set; } = new(Colors.DodgerBlue);
    public SolidColorBrush AccentForeground { get; private set; } = new(Colors.White);
    public SolidColorBrush AccentHoverBg { get; private set; } = new(Colors.DodgerBlue);
    public SolidColorBrush AccentPressedBg { get; private set; } = new(Colors.DodgerBlue);
    public SolidColorBrush PillHoverBg { get; private set; } = new(Colors.Transparent);
    public SolidColorBrush PillPressedBg { get; private set; } = new(Colors.Transparent);
    public SolidColorBrush SubtleHoverBg { get; private set; } = new(Colors.Transparent);
    public SolidColorBrush SubtlePressedBg { get; private set; } = new(Colors.Transparent);
    public SolidColorBrush SplitDivider { get; private set; } = new(Colors.Transparent);
    public SolidColorBrush AccentSplitDivider { get; private set; } = new(Colors.Transparent);
    public SolidColorBrush AccentFill { get; private set; } = new(Colors.Transparent);
    public SolidColorBrush DangerBorder { get; private set; } = new(Colors.Red);
    public SolidColorBrush DangerFill { get; private set; } = new(Colors.Transparent);
    public SolidColorBrush EditHoverBg { get; private set; } = new(Colors.Transparent);
    public SolidColorBrush EditHoverBorder { get; private set; } = new(Colors.Transparent);
    public SolidColorBrush EditBadgeBg { get; private set; } = new(Colors.Black);
    public SolidColorBrush EditBadgeBorder { get; private set; } = new(Colors.Gray);
    public SolidColorBrush Transparent { get; } = new(Colors.Transparent);

    public bool EnsureUpdated(string? flyoutTheme, bool force = false)
    {
        bool nextDark = ThemeService.ResolveFlyoutIsDark(flyoutTheme);
        var accentCol = ThemeService.GetWindowsAccentColor(nextDark);
        string nextKey = $"{nextDark}|{accentCol.A},{accentCol.R},{accentCol.G},{accentCol.B}";
        if (!force && nextKey == _appliedThemeKey)
            return false;

        _appliedThemeKey = nextKey;
        IsDark = nextDark;
        AccentColor = accentCol;

        PrimaryText = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(255, 255, 255, 255)
            : Windows.UI.Color.FromArgb(255, 26, 26, 28));
        SecondaryText = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(199, 255, 255, 255)
            : Windows.UI.Color.FromArgb(158, 0, 0, 0));

        // Matches WinUI 3 ControlFillColorDefault / Disabled over transient acrylic
        InactivePillBg = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(16, 255, 255, 255)
            : Windows.UI.Color.FromArgb(179, 255, 255, 255));
        PillHoverBg = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(24, 255, 255, 255)
            : Windows.UI.Color.FromArgb(130, 249, 249, 249));
        PillPressedBg = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(10, 255, 255, 255)
            : Windows.UI.Color.FromArgb(80, 249, 249, 249));
        DisabledPillBg = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(10, 255, 255, 255)
            : Windows.UI.Color.FromArgb(77, 249, 249, 249));

        SubtleHoverBg = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(16, 255, 255, 255)
            : Windows.UI.Color.FromArgb(12, 0, 0, 0));
        SubtlePressedBg = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(10, 255, 255, 255)
            : Windows.UI.Color.FromArgb(8, 0, 0, 0));

        // Top-lit elevation gradient matching Windows 11 ControlElevationBorderBrush
        InactivePillBorder = CreateElevationBrush(
            IsDark ? Windows.UI.Color.FromArgb(24, 255, 255, 255) : Windows.UI.Color.FromArgb(15, 0, 0, 0),
            IsDark ? Windows.UI.Color.FromArgb(18, 255, 255, 255) : Windows.UI.Color.FromArgb(41, 0, 0, 0));

        bool darkOnAccent = (0.299 * accentCol.R + 0.587 * accentCol.G + 0.114 * accentCol.B) > 145;
        Accent = new SolidColorBrush(accentCol);
        AccentForeground = new SolidColorBrush(darkOnAccent ? Colors.Black : Colors.White);
        AccentHoverBg = new SolidColorBrush(Windows.UI.Color.FromArgb(230, accentCol.R, accentCol.G, accentCol.B));
        AccentPressedBg = new SolidColorBrush(Windows.UI.Color.FromArgb(204, accentCol.R, accentCol.G, accentCol.B));
        AccentPillBorder = CreateElevationBrush(
            Windows.UI.Color.FromArgb(20, 255, 255, 255),
            Windows.UI.Color.FromArgb(IsDark ? (byte)36 : (byte)102, 0, 0, 0));

        SplitDivider = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(24, 255, 255, 255)
            : Windows.UI.Color.FromArgb(20, 0, 0, 0));
        AccentSplitDivider = new SolidColorBrush(darkOnAccent
            ? Windows.UI.Color.FromArgb(42, 0, 0, 0)
            : Windows.UI.Color.FromArgb(52, 255, 255, 255));

        AccentFill = new SolidColorBrush(Windows.UI.Color.FromArgb(30, accentCol.R, accentCol.G, accentCol.B));
        DangerBorder = new SolidColorBrush(Windows.UI.Color.FromArgb(220, 224, 72, 72));
        DangerFill = new SolidColorBrush(Windows.UI.Color.FromArgb(IsDark ? (byte)38 : (byte)26, 224, 72, 72));

        EditHoverBg = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(14, 255, 255, 255)
            : Windows.UI.Color.FromArgb(12, 0, 0, 0));
        EditHoverBorder = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(36, 255, 255, 255)
            : Windows.UI.Color.FromArgb(24, 0, 0, 0));
        EditBadgeBg = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(240, 48, 48, 52)
            : Windows.UI.Color.FromArgb(248, 245, 245, 248));
        EditBadgeBorder = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(64, 255, 255, 255)
            : Windows.UI.Color.FromArgb(42, 0, 0, 0));

        return true;
    }

    private static LinearGradientBrush CreateElevationBrush(Windows.UI.Color topColor, Windows.UI.Color bottomColor) =>
        new()
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(0, 1),
            GradientStops =
            {
                new GradientStop { Color = topColor, Offset = 0.0 },
                new GradientStop { Color = topColor, Offset = 0.85 },
                new GradientStop { Color = bottomColor, Offset = 1.0 },
            },
        };

    public SolidColorBrush CreateRootBackground() => Transparent;

    public SolidColorBrush CreateRootBorderBrush() => new(IsDark
        ? Windows.UI.Color.FromArgb(28, 255, 255, 255)
        : Windows.UI.Color.FromArgb(20, 0, 0, 0));

    public SolidColorBrush CreateDividerBrush() => new(IsDark
        ? Windows.UI.Color.FromArgb(20, 255, 255, 255)
        : Windows.UI.Color.FromArgb(16, 0, 0, 0));

    public SolidColorBrush CreateAvailableTrayBackground() => new(IsDark
        ? Windows.UI.Color.FromArgb(22, 0, 0, 0)
        : Windows.UI.Color.FromArgb(10, 0, 0, 0));

    public SolidColorBrush CreateFooterBackground() => new(IsDark
        ? Windows.UI.Color.FromArgb(32, 0, 0, 0)
        : Windows.UI.Color.FromArgb(14, 0, 0, 0));

    public SolidColorBrush CreateSliderTrackBg() => new(IsDark
        ? Windows.UI.Color.FromArgb(139, 255, 255, 255)
        : Windows.UI.Color.FromArgb(114, 0, 0, 0));

    public SolidColorBrush CreateSliderThumbSurface() => new(IsDark
        ? Windows.UI.Color.FromArgb(255, 69, 69, 69)
        : Windows.UI.Color.FromArgb(255, 255, 255, 255));

    public SolidColorBrush CreateSliderThumbBorder() => new(IsDark
        ? Windows.UI.Color.FromArgb(46, 255, 255, 255)
        : Windows.UI.Color.FromArgb(36, 0, 0, 0));

    public SolidColorBrush CreateDragGhostBackground() => new(IsDark
        ? Windows.UI.Color.FromArgb(238, 36, 36, 40)
        : Windows.UI.Color.FromArgb(245, 250, 250, 252));

    public void ApplyPillButtonStates(Button btn, bool active, bool isEnabled)
    {
        if (!isEnabled)
        {
            btn.Resources["ButtonBackgroundDisabled"] = DisabledPillBg;
            btn.Resources["ButtonBorderBrushDisabled"] = InactivePillBorder;
            btn.Resources["ButtonForegroundDisabled"] = PrimaryText;
            return;
        }

        if (active)
        {
            btn.Resources["ButtonBackgroundPointerOver"] = AccentHoverBg;
            btn.Resources["ButtonBackgroundPressed"] = AccentPressedBg;
            btn.Resources["ButtonBorderBrushPointerOver"] = AccentPillBorder;
            btn.Resources["ButtonBorderBrushPressed"] = AccentPillBorder;
            btn.Resources["ButtonForegroundPointerOver"] = AccentForeground;
            btn.Resources["ButtonForegroundPressed"] = AccentForeground;
        }
        else
        {
            btn.Resources["ButtonBackgroundPointerOver"] = PillHoverBg;
            btn.Resources["ButtonBackgroundPressed"] = PillPressedBg;
            btn.Resources["ButtonBorderBrushPointerOver"] = InactivePillBorder;
            btn.Resources["ButtonBorderBrushPressed"] = InactivePillBorder;
            btn.Resources["ButtonForegroundPointerOver"] = PrimaryText;
            btn.Resources["ButtonForegroundPressed"] = PrimaryText;
        }
    }

    public void ApplySubtleButtonStates(Button btn)
    {
        btn.Resources["ButtonBackgroundPointerOver"] = SubtleHoverBg;
        btn.Resources["ButtonBackgroundPressed"] = SubtlePressedBg;
        btn.Resources["ButtonBorderBrushPointerOver"] = Transparent;
        btn.Resources["ButtonBorderBrushPressed"] = Transparent;
        btn.Resources["ButtonForegroundPointerOver"] = PrimaryText;
        btn.Resources["ButtonForegroundPressed"] = PrimaryText;
    }
}

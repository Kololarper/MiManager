using Microsoft.UI;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.QuickPanel;

/// <summary>
/// Theme-reactive brush palette and button visual-state wiring for Quick Settings.
/// Isolates all ARGB brush definitions from <see cref="QuickPanelWindow"/>.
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
    public SolidColorBrush InactivePillBorder { get; private set; } = new(Colors.Transparent);
    public SolidColorBrush Accent { get; private set; } = new(Colors.DodgerBlue);
    public SolidColorBrush AccentForeground { get; private set; } = new(Colors.White);
    public SolidColorBrush AccentHoverBg { get; private set; } = new(Colors.DodgerBlue);
    public SolidColorBrush AccentPressedBg { get; private set; } = new(Colors.DodgerBlue);
    public SolidColorBrush PillHoverBg { get; private set; } = new(Colors.Transparent);
    public SolidColorBrush PillPressedBg { get; private set; } = new(Colors.Transparent);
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
            ? Windows.UI.Color.FromArgb(255, 243, 243, 243)
            : Windows.UI.Color.FromArgb(255, 24, 24, 26));
        SecondaryText = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(195, 208, 208, 214)
            : Windows.UI.Color.FromArgb(195, 86, 86, 92));
        InactivePillBg = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(26, 255, 255, 255)
            : Windows.UI.Color.FromArgb(185, 255, 255, 255));
        DisabledPillBg = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(10, 255, 255, 255)
            : Windows.UI.Color.FromArgb(75, 255, 255, 255));
        InactivePillBorder = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(26, 255, 255, 255)
            : Windows.UI.Color.FromArgb(24, 0, 0, 0));

        bool darkOnAccent = (0.299 * accentCol.R + 0.587 * accentCol.G + 0.114 * accentCol.B) > 145;
        Accent = new SolidColorBrush(accentCol);
        AccentForeground = new SolidColorBrush(darkOnAccent ? Colors.Black : Colors.White);
        AccentHoverBg = new SolidColorBrush(Windows.UI.Color.FromArgb(232, accentCol.R, accentCol.G, accentCol.B));
        AccentPressedBg = new SolidColorBrush(Windows.UI.Color.FromArgb(204, accentCol.R, accentCol.G, accentCol.B));
        PillHoverBg = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(34, 255, 255, 255)
            : Windows.UI.Color.FromArgb(215, 255, 255, 255));
        PillPressedBg = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(14, 255, 255, 255)
            : Windows.UI.Color.FromArgb(120, 255, 255, 255));
        AccentFill = new SolidColorBrush(Windows.UI.Color.FromArgb(30, accentCol.R, accentCol.G, accentCol.B));
        DangerBorder = new SolidColorBrush(Windows.UI.Color.FromArgb(220, 224, 72, 72));
        DangerFill = new SolidColorBrush(Windows.UI.Color.FromArgb(IsDark ? (byte)38 : (byte)26, 224, 72, 72));

        EditHoverBg = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(16, 255, 255, 255)
            : Windows.UI.Color.FromArgb(14, 0, 0, 0));
        EditHoverBorder = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(34, 255, 255, 255)
            : Windows.UI.Color.FromArgb(26, 0, 0, 0));
        EditBadgeBg = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(235, 52, 52, 56)
            : Windows.UI.Color.FromArgb(245, 240, 240, 244));
        EditBadgeBorder = new SolidColorBrush(IsDark
            ? Windows.UI.Color.FromArgb(72, 255, 255, 255)
            : Windows.UI.Color.FromArgb(48, 0, 0, 0));

        return true;
    }

    public SolidColorBrush CreateRootBackground() => new(IsDark
        ? Windows.UI.Color.FromArgb(56, 28, 28, 32)
        : Windows.UI.Color.FromArgb(72, 249, 249, 252));

    public SolidColorBrush CreateRootBorderBrush() => new(IsDark
        ? Windows.UI.Color.FromArgb(52, 255, 255, 255)
        : Windows.UI.Color.FromArgb(30, 0, 0, 0));

    public SolidColorBrush CreateDividerBrush() => new(IsDark
        ? Windows.UI.Color.FromArgb(30, 255, 255, 255)
        : Windows.UI.Color.FromArgb(22, 0, 0, 0));

    public SolidColorBrush CreateAvailableTrayBackground() => new(IsDark
        ? Windows.UI.Color.FromArgb(32, 0, 0, 0)
        : Windows.UI.Color.FromArgb(14, 0, 0, 0));

    public SolidColorBrush CreateFooterBackground() => new(IsDark
        ? Windows.UI.Color.FromArgb(72, 16, 16, 20)
        : Windows.UI.Color.FromArgb(26, 0, 0, 0));

    public SolidColorBrush CreateDragGhostBackground() => new(IsDark
        ? Windows.UI.Color.FromArgb(240, 38, 38, 42)
        : Windows.UI.Color.FromArgb(245, 252, 252, 255));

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
            btn.Resources["ButtonBorderBrushPointerOver"] = Accent;
            btn.Resources["ButtonBorderBrushPressed"] = Accent;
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
}

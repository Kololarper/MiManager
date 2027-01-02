using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MiManager.WinUI.Helpers;

namespace MiManager.WinUI.Views.QuickPanel.Controls;

/// <summary>
/// Windows 11 Quick Settings split tile (48 DIP pill with primary toggle on the left,
/// crisp 1 px divider, and chevron button on the right opening an inline sub-page).
/// </summary>
internal sealed class QuickSplitTileControl : StackPanel
{
    public string ModuleId { get; }
    public string SubPageId { get; }
    public Border PillFrame { get; }
    public Button PrimaryButton { get; }
    public Button ChevronButton { get; }
    public IconElement Icon { get; }
    public TextBlock Caption { get; }

    private readonly QuickPanelPalette _palette;
    private readonly Border _divider;
    private readonly FontIcon _chevronIcon;
    private readonly Func<bool>? _suppressClick;

    public QuickSplitTileControl(
        string moduleId,
        string subPageId,
        FluentRegularIcon icon,
        string label,
        string chevronTooltip,
        bool isActive,
        bool isEnabled,
        bool chevronEnabled,
        QuickPanelPalette palette,
        Action onToggle,
        Action onOpenSubPage,
        Func<bool>? suppressClick = null,
        bool bindClick = true)
    {
        ModuleId = moduleId;
        SubPageId = subPageId;
        _palette = palette;
        _suppressClick = suppressClick;

        Spacing = 6;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        Background = palette.Transparent;

        Icon = FluentIcons.CreateRegularIcon(icon, 17, isActive ? palette.AccentForeground : palette.PrimaryText, isEnabled ? 1.0 : 0.42);

        PrimaryButton = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(5, 0, 0, 5),
            BorderThickness = new Thickness(0),
            Background = palette.Transparent,
            UseSystemFocusVisuals = true,
            Content = Icon,
            Tag = moduleId,
        };

        _divider = new Border
        {
            Width = 1,
            Margin = new Thickness(0, 10, 0, 10),
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
        };

        _chevronIcon = new FontIcon
        {
            Glyph = "\uE76C",
            FontSize = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        ChevronButton = new Button
        {
            Width = 28,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(0, 5, 5, 0),
            BorderThickness = new Thickness(0),
            Background = palette.Transparent,
            UseSystemFocusVisuals = true,
            Content = _chevronIcon,
            Tag = moduleId,
        };

        if (bindClick)
        {
            PrimaryButton.Click += (_, _) =>
            {
                if (!PrimaryButton.IsEnabled) return;
                if (_suppressClick?.Invoke() == true) return;
                onToggle();
            };
            ChevronButton.Click += (_, _) =>
            {
                if (!ChevronButton.IsEnabled) return;
                if (_suppressClick?.Invoke() == true) return;
                onOpenSubPage();
            };
        }

        var splitGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = new GridLength(1) },
                new ColumnDefinition { Width = new GridLength(28) },
            },
        };
        Grid.SetColumn(PrimaryButton, 0);
        Grid.SetColumn(_divider, 1);
        Grid.SetColumn(ChevronButton, 2);
        splitGrid.Children.Add(PrimaryButton);
        splitGrid.Children.Add(_divider);
        splitGrid.Children.Add(ChevronButton);

        PillFrame = new Border
        {
            Height = 48,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = splitGrid,
        };
        QuickPanelMotion.AttachPressSquash(PrimaryButton, 0.97f);
        QuickPanelMotion.AttachPressSquash(ChevronButton, 0.93f);

        Caption = new TextBlock
        {
            Text = label,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 12,
            LineHeight = 16,
            LineStackingStrategy = LineStackingStrategy.MaxHeight,
            MinHeight = 32,
            MaxLines = 2,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(1, 0, 1, 0),
        };

        Children.Add(PillFrame);
        Children.Add(Caption);

        ToolTipService.SetToolTip(ChevronButton, chevronTooltip);
        AutomationProperties.SetName(ChevronButton, chevronTooltip);

        UpdateState(label, isActive, isEnabled, chevronEnabled);
    }

    public void UpdateState(string label, bool isActive, bool isEnabled, bool chevronEnabled = true)
    {
        var fg = isActive ? _palette.AccentForeground : _palette.PrimaryText;
        PillFrame.Background = !isEnabled ? _palette.DisabledPillBg : isActive ? _palette.Accent : _palette.InactivePillBg;
        PillFrame.BorderBrush = !isEnabled ? _palette.InactivePillBorder : isActive ? _palette.AccentPillBorder : _palette.InactivePillBorder;

        _divider.Background = isActive && isEnabled ? _palette.AccentSplitDivider : _palette.SplitDivider;

        PrimaryButton.IsEnabled = isEnabled;
        PrimaryButton.IsHitTestVisible = isEnabled;
        PrimaryButton.Background = _palette.Transparent;
        PrimaryButton.Foreground = fg;
        Icon.Foreground = fg;
        Icon.Opacity = isEnabled ? 1.0 : 0.42;

        ChevronButton.IsEnabled = chevronEnabled;
        ChevronButton.IsHitTestVisible = chevronEnabled;
        ChevronButton.Background = _palette.Transparent;
        _chevronIcon.Foreground = isActive && isEnabled ? _palette.AccentForeground : _palette.PrimaryText;
        _chevronIcon.Opacity = chevronEnabled ? (isActive ? 0.92 : 0.78) : 0.35;

        ApplySplitHalfStates(PrimaryButton, isActive, isEnabled);
        ApplySplitHalfStates(ChevronButton, isActive && isEnabled, chevronEnabled);

        Caption.Text = label;
        Caption.Foreground = _palette.PrimaryText;
        Caption.Opacity = isEnabled ? 0.94 : 0.42;

        ToolTipService.SetToolTip(PrimaryButton, label);
        AutomationProperties.SetName(PrimaryButton, label);
        AutomationProperties.SetItemStatus(PrimaryButton, !isEnabled ? "Unavailable" : isActive ? "On" : "Off");
    }

    private void ApplySplitHalfStates(Button btn, bool active, bool isEnabled)
    {
        if (!isEnabled)
        {
            btn.Resources["ButtonBackgroundDisabled"] = _palette.Transparent;
            btn.Resources["ButtonBorderBrushDisabled"] = _palette.Transparent;
            btn.Resources["ButtonForegroundDisabled"] = _palette.PrimaryText;
            return;
        }

        // Subtle translucent overlay tint over the shared PillFrame fill so split halves never show seam artifacts.
        var hover = active
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(24, 255, 255, 255))
            : _palette.SubtleHoverBg;
        var pressed = active
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(30, 0, 0, 0))
            : _palette.SubtlePressedBg;
        var fg = active ? _palette.AccentForeground : _palette.PrimaryText;

        btn.Resources["ButtonBackgroundPointerOver"] = hover;
        btn.Resources["ButtonBackgroundPressed"] = pressed;
        btn.Resources["ButtonBorderBrushPointerOver"] = _palette.Transparent;
        btn.Resources["ButtonBorderBrushPressed"] = _palette.Transparent;
        btn.Resources["ButtonForegroundPointerOver"] = fg;
        btn.Resources["ButtonForegroundPressed"] = fg;
    }
}

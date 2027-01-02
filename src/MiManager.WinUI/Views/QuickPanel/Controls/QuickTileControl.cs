using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MiManager.WinUI.Helpers;

namespace MiManager.WinUI.Views.QuickPanel.Controls;

/// <summary>
/// Windows 11 Quick Settings single-action pill tile (48 DIP pill, top-lit elevation stroke,
/// monochromatic Fluent Regular vector icon, 2-line uniform caption, GPU press-squash feedback).
/// </summary>
internal sealed class QuickTileControl : StackPanel
{
    public string ModuleId { get; }
    public Button Pill { get; }
    public IconElement Icon { get; }
    public TextBlock Caption { get; }

    private readonly QuickPanelPalette _palette;
    private readonly Action _onClick;
    private readonly Func<bool>? _suppressClick;

    public QuickTileControl(
        string moduleId,
        FluentRegularIcon icon,
        string label,
        bool isActive,
        bool isEnabled,
        QuickPanelPalette palette,
        Action onClick,
        Func<bool>? suppressClick = null,
        bool bindClick = true)
    {
        ModuleId = moduleId;
        _palette = palette;
        _onClick = onClick;
        _suppressClick = suppressClick;

        Spacing = 6;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        Background = palette.Transparent;

        Icon = FluentIcons.CreateRegularIcon(icon, 17, isActive ? palette.AccentForeground : palette.PrimaryText, isEnabled ? 1.0 : 0.42);

        Pill = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 48,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            IsEnabled = isEnabled,
            IsHitTestVisible = isEnabled,
            UseSystemFocusVisuals = true,
            Content = Icon,
            Tag = moduleId,
        };
        QuickPanelMotion.AttachPressSquash(Pill, 0.965f);

        if (bindClick)
        {
            Pill.Click += (_, _) =>
            {
                if (!Pill.IsEnabled) return;
                if (_suppressClick?.Invoke() == true) return;
                _onClick();
            };
        }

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

        Children.Add(Pill);
        Children.Add(Caption);

        UpdateState(label, isActive, isEnabled);
    }

    public void UpdateState(string label, bool isActive, bool isEnabled)
    {
        var fg = isActive ? _palette.AccentForeground : _palette.PrimaryText;
        Pill.IsEnabled = isEnabled;
        Pill.IsHitTestVisible = isEnabled;
        Pill.Background = !isEnabled ? _palette.DisabledPillBg : isActive ? _palette.Accent : _palette.InactivePillBg;
        Pill.BorderBrush = !isEnabled ? _palette.InactivePillBorder : isActive ? _palette.AccentPillBorder : _palette.InactivePillBorder;
        Pill.Foreground = fg;
        Icon.Foreground = fg;
        Icon.Opacity = isEnabled ? 1.0 : 0.42;

        Caption.Text = label;
        Caption.Foreground = _palette.PrimaryText;
        Caption.Opacity = isEnabled ? 0.94 : 0.42;

        _palette.ApplyPillButtonStates(Pill, isActive, isEnabled);
        ToolTipService.SetToolTip(Pill, label);
        AutomationProperties.SetName(Pill, label);
        AutomationProperties.SetItemStatus(Pill, !isEnabled ? "Unavailable" : isActive ? "On" : "Off");
    }
}

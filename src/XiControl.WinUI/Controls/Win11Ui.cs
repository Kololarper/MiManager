using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using XiControl.Localization;
using XiControl.WinUI.Helpers;

namespace XiControl.WinUI.Controls;

/// <summary>
/// Factory for theme-reactive Windows 11 Settings UI elements backed by real XAML <c>{ThemeResource}</c> templates.
/// </summary>
public static class Win11Ui
{
    public static StackPanel CreatePageStack(string title, string? subtitle = null, bool showHeader = true)
    {
        var stack = new StackPanel
        {
            Spacing = 4,
            Margin = new Thickness(0, 0, 0, 36),
            MaxWidth = 1000,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        if (showHeader)
            stack.Children.Add(new PageHeaderControl(title, subtitle));
        return stack;
    }

    public static TextBlock SectionHeader(string title) => new()
    {
        Text = title,
        FontSize = 14,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(2, 20, 0, 6),
    };

    /// <summary>
    /// Subtle Windows 11 contextual caption below cards (used for informational notes without noisy blue InfoBar walls).
    /// Relies on inherited theme foreground + opacity so Dark/Light switching always stays live.
    /// </summary>
    public static TextBlock Caption(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Opacity = 0.70,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(4, 3, 4, 8),
    };

    /// <summary>
    /// Inline status/warning/error callout bar reserved strictly for actionable warnings, errors, or success states.
    /// </summary>
    public static InfoBar Note(string message, InfoBarSeverity severity = InfoBarSeverity.Informational, UIElement? actionButton = null)
    {
        var bar = new InfoBar
        {
            IsOpen = true,
            IsClosable = false,
            Severity = severity,
            Message = message,
            Margin = new Thickness(0, 4, 0, 4),
        };
        if (actionButton is ButtonBase btn)
            bar.ActionButton = btn;
        return bar;
    }

    public static SettingsCardControl Card(string title, string? description = null, UIElement? rightControl = null, string? glyph = null)
        => new(title, description, rightControl, glyph, isSubtleChild: false);

    public static SettingsCardControl Card(string title, string? description, UIElement? rightControl, FluentRegularIcon icon)
        => new(title, description, rightControl, glyph: null, isSubtleChild: false, customIcon: FluentIcons.CreateRegularIcon(icon, 20));

    public static SettingsCardControl NavCard(
        string title,
        string? description,
        string? glyph,
        Action onClick,
        UIElement? rightBadge = null)
        => new(title, description, rightBadge, glyph, isSubtleChild: false, onClick: onClick, actionGlyph: "\uE76C");

    public static SettingsCardControl NavCard(
        string title,
        string? description,
        FluentRegularIcon icon,
        Action onClick,
        UIElement? rightBadge = null)
        => new(title, description, rightBadge, glyph: null, isSubtleChild: false, onClick: onClick, actionGlyph: "\uE76C", customIcon: FluentIcons.CreateRegularIcon(icon, 20));

    public static SettingsCardControl ChildCard(string title, string? description = null, UIElement? rightControl = null)
        => new(title, description, rightControl, glyph: null, isSubtleChild: true);

    public static SettingsExpanderControl ExpanderCard(
        string title,
        string? description,
        UIElement? headerRight,
        IEnumerable<UIElement> children,
        string? glyph = null,
        bool isExpanded = false)
        => new(title, description, headerRight, children, glyph, isExpanded);

    public static SettingsExpanderControl ExpanderCard(
        string title,
        string? description,
        UIElement? headerRight,
        IEnumerable<UIElement> children,
        FluentRegularIcon icon,
        bool isExpanded = false)
        => new(title, description, headerRight, children, glyph: null, isExpanded: isExpanded, customIcon: FluentIcons.CreateRegularIcon(icon, 20));

    public const string ManualOverrideTooltip = "Hardware capability manually overridden. This feature may not function on your device.";

    /// <summary>
    /// Creates the small yellow warning triangle shown whenever a capability is manually overridden
    /// (whether forced enabled or forced disabled).
    /// </summary>
    public static FontIcon CreateOverrideWarningIcon()
    {
        var icon = new FontIcon
        {
            Glyph = "\uE7BA",
            FontSize = 14,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE0, 0xA8, 0x00)),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(icon, ManualOverrideTooltip);
        return icon;
    }

    /// <summary>
    /// Decorates a setting control according to its detected <see cref="XiControl.SystemIntegration.FeatureSupportState"/>
    /// and optional Developer Options override flag:
    /// - Overridden: small yellow warning triangle with tooltip (for both Force enabled and Force disabled).
    /// - Supported (not overridden): unchanged.
    /// - Unknown: neutral blue/grey info icon (not a warning triangle); control remains usable.
    /// - Unsupported: disabled/muted with an explanatory tooltip.
    /// </summary>
    public static UIElement WithCapabilityIndicator(
        UIElement control,
        XiControl.SystemIntegration.FeatureSupportState state,
        string? unsupportedReason = null,
        bool isOverridden = false)
    {
        if (state == XiControl.SystemIntegration.FeatureSupportState.Supported && !isOverridden)
            return control;

        if (state == XiControl.SystemIntegration.FeatureSupportState.Unsupported)
        {
            if (control is Control c)
                c.IsEnabled = false;
            control.Opacity = 0.55;
            string reason = isOverridden
                ? ManualOverrideTooltip
                : (string.IsNullOrWhiteSpace(unsupportedReason)
                    ? "Not supported by this laptop's hardware or firmware."
                    : unsupportedReason);
            ToolTipService.SetToolTip(control, reason);
            UIElement glyph;
            if (isOverridden)
            {
                glyph = CreateOverrideWarningIcon();
            }
            else
            {
                var unavailIcon = new FontIcon
                {
                    Glyph = "\uE711",
                    FontSize = 12,
                    Opacity = 0.65,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                ToolTipService.SetToolTip(unavailIcon, reason);
                glyph = unavailIcon;
            }
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(glyph);
            row.Children.Add(control);
            return row;
        }

        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (isOverridden)
        {
            panel.Children.Add(CreateOverrideWarningIcon());
        }
        else
        {
            // Unknown: small neutral blue/grey info symbol; never disable the control.
            var infoIcon = new FontIcon
            {
                Glyph = "\uE946",
                FontSize = 14,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x6B, 0x8B, 0xA4)),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTipService.SetToolTip(infoIcon, "Hardware support could not be confirmed. This feature remains available.");
            panel.Children.Add(infoIcon);
        }
        panel.Children.Add(control);
        return panel;
    }

    public static ToggleSwitch Switch(bool isOn, Action<bool> onToggled, bool isEnabled = true)
    {
        var ts = new ToggleSwitch
        {
            OnContent = Loc.T("osd.on"),
            OffContent = Loc.T("osd.off"),
            MinWidth = 0,
            IsOn = isOn,
            IsEnabled = isEnabled,
        };
        bool suppress = false;
        ts.Toggled += (_, _) =>
        {
            if (suppress) return;
            onToggled(ts.IsOn);
        };
        ts.Tag = (Action<bool>)(val => { suppress = true; ts.IsOn = val; suppress = false; });
        return ts;
    }

    public static TextBlock ValueText(string text, bool selectable = false) => new()
    {
        Text = text,
        FontSize = 13.5,
        FontWeight = FontWeights.SemiBold,
        Opacity = 0.85,
        IsTextSelectionEnabled = selectable,
        VerticalAlignment = VerticalAlignment.Center,
    };
}

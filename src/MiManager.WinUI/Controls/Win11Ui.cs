using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using MiManager.Localization;
using MiManager.WinUI.Helpers;

namespace MiManager.WinUI.Controls;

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

    public const double ComboStandardWidth = 180.0;
    public const double ComboWideWidth = 240.0;

    /// <summary>
    /// Subtle Windows 11 contextual caption below cards (used for informational notes without noisy blue InfoBar walls).
    /// Uses calibrated <c>TextFillColorSecondaryBrush</c> so Dark/Light switching always matches native Settings.
    /// </summary>
    public static TextBlock Caption(string text)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, 3, 4, 8),
        };
        if (TryGetThemeBrush("TextFillColorSecondaryBrush") is Brush secondary)
            tb.Foreground = secondary;
        else
            tb.Opacity = 0.72;
        tb.ActualThemeChanged += (_, _) =>
        {
            if (TryGetThemeBrush("TextFillColorSecondaryBrush") is Brush next)
                tb.Foreground = next;
        };
        return tb;
    }

    public static Brush? TryGetThemeBrush(string key) =>
        Application.Current?.Resources.TryGetValue(key, out var val) == true && val is Brush b ? b : null;

    public static Style? TryGetStyle(string key) =>
        Application.Current?.Resources.TryGetValue(key, out var val) == true && val is Style s ? s : null;

    public static void ApplyStyle(FrameworkElement element, string key)
    {
        if (TryGetStyle(key) is Style style)
            element.Style = style;
    }

    /// <summary>1px horizontal divider styled with <c>DividerStrokeColorDefaultBrush</c>.</summary>
    public static Border RowDivider()
    {
        var border = new Border();
        ApplyStyle(border, "SettingsRowDividerStyle");
        return border;
    }

    /// <summary>Transparent inline group panel inside an expander, separated by a 1px top divider.</summary>
    public static Border InlineExpanderPanel(UIElement child)
    {
        var border = new Border { Child = child };
        ApplyStyle(border, "SettingsInlinePanelStyle");
        return border;
    }

    /// <summary>Transparent category/group header inside an expander, separated by a 1px top divider.</summary>
    public static Border ExpanderSubHeader(string text)
    {
        var tb = new TextBlock { Text = text };
        ApplyStyle(tb, "SettingsExpanderSubHeaderTextStyle");
        var border = new Border { Child = tb };
        ApplyStyle(border, "SettingsExpanderSubHeaderBorderStyle");
        return border;
    }

    /// <summary>
    /// Ensures any <see cref="ToggleSwitch"/> placed in a Settings card or expander displays its
    /// localized On/Off text on the LEFT of the pill so the pill stays locked flush to the right edge.
    /// Also handles <see cref="WithCapabilityIndicator"/> wrappers seamlessly.
    /// </summary>
    public static UIElement? NormalizeRightControl(UIElement? control)
    {
        if (control is ToggleSwitch directTs)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            row.Children.Add(CreateSwitchStateLabel(directTs));
            row.Children.Add(directTs);
            return row;
        }

        if (control is StackPanel sp)
        {
            for (int i = 0; i < sp.Children.Count; i++)
            {
                if (sp.Children[i] is ToggleSwitch innerTs && sp.Tag is not "SwitchLabeled")
                {
                    sp.Tag = "SwitchLabeled";
                    sp.HorizontalAlignment = HorizontalAlignment.Right;
                    sp.Children.Insert(i, CreateSwitchStateLabel(innerTs));
                    break;
                }
            }
        }

        return control;
    }

    private static TextBlock CreateSwitchStateLabel(ToggleSwitch ts)
    {
        var label = new TextBlock
        {
            Text = Loc.T(ts.IsOn ? "osd.on" : "osd.off"),
            FontSize = 13,
            TextAlignment = TextAlignment.Right,
            MinWidth = 28,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = ts.IsEnabled ? 1.0 : 0.45,
        };

        void SyncLabel()
        {
            label.Text = Loc.T(ts.IsOn ? "osd.on" : "osd.off");
            label.Opacity = ts.IsEnabled ? 1.0 : 0.45;
            if (TryGetThemeBrush(ts.IsOn ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush") is Brush b)
                label.Foreground = b;
        }

        SyncLabel();
        ts.Toggled += (_, _) => SyncLabel();
        ts.IsEnabledChanged += (_, _) => SyncLabel();
        label.ActualThemeChanged += (_, _) => SyncLabel();
        return label;
    }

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

    /// <summary>
    /// Full-width Windows 11 Settings card that opens an external <c>ms-settings:</c> page,
    /// using the <c>OpenInNewWindow</c> (<c>\uE8A7</c>) glyph on the right instead of an internal chevron.
    /// </summary>
    public static SettingsCardControl ExternalLinkCard(
        string title,
        string? description,
        FluentRegularIcon icon,
        Action onClick)
        => new(title, description, rightControl: null, glyph: null, isSubtleChild: false, onClick: onClick, actionGlyph: "\uE8A7", customIcon: FluentIcons.CreateRegularIcon(icon, 20));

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
            Foreground = TryGetThemeBrush("SystemFillColorCautionBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(icon, ManualOverrideTooltip);
        return icon;
    }

    /// <summary>
    /// Decorates a setting control according to its detected <see cref="MiManager.SystemIntegration.FeatureSupportState"/>
    /// and optional Developer Options override flag:
    /// - Overridden: small yellow warning triangle with tooltip (for both Force enabled and Force disabled).
    /// - Supported (not overridden): unchanged.
    /// - Unknown: neutral blue/grey info icon (not a warning triangle); control remains usable.
    /// - Unsupported: disabled/muted with an explanatory tooltip.
    /// </summary>
    public static UIElement WithCapabilityIndicator(
        UIElement control,
        MiManager.SystemIntegration.FeatureSupportState state,
        string? unsupportedReason = null,
        bool isOverridden = false)
    {
        if (state == MiManager.SystemIntegration.FeatureSupportState.Supported && !isOverridden)
            return control;

        if (state == MiManager.SystemIntegration.FeatureSupportState.Unsupported)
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
                Foreground = TryGetThemeBrush("TextFillColorSecondaryBrush"),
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
            OnContent = "",
            OffContent = "",
            MinWidth = 40,
            Width = 40,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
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

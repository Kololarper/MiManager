using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace XiControl.WinUI.Controls;

public sealed partial class SettingsExpanderControl : UserControl
{
    private bool _expanded;

    public SettingsExpanderControl(
        string title,
        string? description,
        UIElement? headerRight,
        IEnumerable<UIElement> children,
        string? glyph = null,
        bool isExpanded = false,
        UIElement? customIcon = null)
    {
        InitializeComponent();

        TitleText.Text = title;
        if (!string.IsNullOrWhiteSpace(description))
        {
            DescriptionText.Text = description;
            DescriptionText.Visibility = Visibility.Visible;
        }

        if (customIcon is not null)
        {
            HeaderCustomIconPresenter.Content = customIcon;
            HeaderCustomIconPresenter.Visibility = Visibility.Visible;
        }
        else if (!string.IsNullOrEmpty(glyph))
        {
            HeaderIcon.Glyph = glyph;
            HeaderIcon.Visibility = Visibility.Visible;
        }

        if (headerRight is not null)
        {
            HeaderRightPresenter.Content = headerRight;
        }

        foreach (var child in children)
        {
            ItemsPanel.Children.Add(child);
        }

        SetExpanded(isExpanded);
    }

    public void SetExpanded(bool expanded)
    {
        _expanded = expanded;
        ItemsBorder.Visibility = _expanded ? Visibility.Visible : Visibility.Collapsed;
        ChevronIcon.Glyph = _expanded ? "\uE70E" : "\uE70D";
    }

    private void OnHeaderTapped(object sender, TappedRoutedEventArgs e)
    {
        SetExpanded(!_expanded);
    }

    private void OnRightControlTapped(object sender, TappedRoutedEventArgs e)
    {
        // Prevent clicking a ToggleSwitch or Button in the header from toggling the expander
        e.Handled = true;
    }

    private void OnChevronClicked(object sender, RoutedEventArgs e)
    {
        SetExpanded(!_expanded);
    }
}

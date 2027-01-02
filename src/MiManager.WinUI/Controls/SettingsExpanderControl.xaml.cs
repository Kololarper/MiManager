using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace MiManager.WinUI.Controls;

public sealed partial class SettingsExpanderControl : UserControl
{
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush TransparentBrush = new(Microsoft.UI.Colors.Transparent);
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
            HeaderRightPresenter.Content = Win11Ui.NormalizeRightControl(headerRight);
        }

        int idx = 0;
        foreach (var child in children)
        {
            // ItemsBorder already draws the 1px top divider beneath HeaderBar; suppress a duplicate border on item 0.
            if (idx == 0)
            {
                if (child is SettingsCardControl firstCard)
                    firstCard.SetTopDividerVisible(false);
                else if (child is Border firstBorder)
                    firstBorder.BorderThickness = new Thickness(0);
            }
            ItemsPanel.Children.Add(child);
            idx++;
        }

        SetExpanded(isExpanded);
    }

    public void SetDescription(string? description)
    {
        bool hasDesc = !string.IsNullOrWhiteSpace(description);
        DescriptionText.Text = hasDesc ? description! : "";
        DescriptionText.Visibility = hasDesc ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetExpanded(bool expanded)
    {
        _expanded = expanded;
        ItemsBorder.Visibility = _expanded ? Visibility.Visible : Visibility.Collapsed;
        ChevronIcon.Glyph = _expanded ? "\uE70E" : "\uE70D";
    }

    private void OnHeaderPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (Win11Ui.TryGetThemeBrush("SubtleFillColorSecondaryBrush") is Microsoft.UI.Xaml.Media.Brush b)
            HeaderBar.Background = b;
    }

    private void OnHeaderPointerExited(object sender, PointerRoutedEventArgs e)
    {
        HeaderBar.Background = TransparentBrush;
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

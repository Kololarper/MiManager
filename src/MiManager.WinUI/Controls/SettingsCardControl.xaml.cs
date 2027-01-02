using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MiManager.WinUI.Controls;

public sealed partial class SettingsCardControl : UserControl
{
    private readonly Action? _onClick;

    public SettingsCardControl(
        string title,
        string? description = null,
        UIElement? rightControl = null,
        string? glyph = null,
        bool isSubtleChild = false,
        Action? onClick = null,
        string? actionGlyph = "\uE76C",
        UIElement? customIcon = null)
    {
        _onClick = onClick;
        InitializeComponent();

        if (onClick is not null)
        {
            CardRoot.Visibility = Visibility.Collapsed;
            CardButton.Visibility = Visibility.Visible;

            BtnTitleText.Text = title;
            if (!string.IsNullOrWhiteSpace(description))
            {
                BtnDescriptionText.Text = description;
                BtnDescriptionText.Visibility = Visibility.Visible;
            }
            if (customIcon is not null)
            {
                BtnCustomIconPresenter.Content = customIcon;
                BtnCustomIconPresenter.Visibility = Visibility.Visible;
            }
            else if (!string.IsNullOrEmpty(glyph))
            {
                BtnIcon.Glyph = glyph;
                BtnIcon.Visibility = Visibility.Visible;
            }
            if (rightControl is not null)
            {
                BtnRightPresenter.Content = Win11Ui.NormalizeRightControl(rightControl);
            }
            ActionChevron.Glyph = string.IsNullOrEmpty(actionGlyph) ? "\uE76C" : actionGlyph;

            if (isSubtleChild)
            {
                Win11Ui.ApplyStyle(CardButton, "SettingsChildButtonStyle");
            }
            return;
        }

        TitleText.Text = title;

        if (!string.IsNullOrWhiteSpace(description))
        {
            DescriptionText.Text = description;
            DescriptionText.Visibility = Visibility.Visible;
        }

        if (customIcon is not null)
        {
            CustomIconPresenter.Content = customIcon;
            CustomIconPresenter.Visibility = Visibility.Visible;
        }
        else if (!string.IsNullOrEmpty(glyph))
        {
            CardIcon.Glyph = glyph;
            CardIcon.Visibility = Visibility.Visible;
        }

        if (rightControl is not null)
        {
            RightPresenter.Content = Win11Ui.NormalizeRightControl(rightControl);
        }

        if (isSubtleChild)
        {
            Win11Ui.ApplyStyle(CardRoot, "SettingsChildRowStyle");
        }
    }

    public void SetTopDividerVisible(bool visible)
    {
        if (_onClick is not null)
        {
            if (visible) CardButton.ClearValue(Control.BorderThicknessProperty);
            else CardButton.BorderThickness = new Thickness(0);
        }
        else
        {
            if (visible) CardRoot.ClearValue(Border.BorderThicknessProperty);
            else CardRoot.BorderThickness = new Thickness(0);
        }
    }

    public SettingsCardControl SetTitle(string title)
    {
        if (_onClick is not null)
            BtnTitleText.Text = title;
        else
            TitleText.Text = title;
        return this;
    }

    public SettingsCardControl SetDescription(string? description)
    {
        bool hasDesc = !string.IsNullOrWhiteSpace(description);
        if (_onClick is not null)
        {
            BtnDescriptionText.Text = hasDesc ? description! : "";
            BtnDescriptionText.Visibility = hasDesc ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            DescriptionText.Text = hasDesc ? description! : "";
            DescriptionText.Visibility = hasDesc ? Visibility.Visible : Visibility.Collapsed;
        }
        return this;
    }

    public SettingsCardControl SetCustomIcon(UIElement icon)
    {
        if (_onClick is not null)
        {
            BtnIcon.Visibility = Visibility.Collapsed;
            BtnCustomIconPresenter.Content = icon;
            BtnCustomIconPresenter.Visibility = Visibility.Visible;
        }
        else
        {
            CardIcon.Visibility = Visibility.Collapsed;
            CustomIconPresenter.Content = icon;
            CustomIconPresenter.Visibility = Visibility.Visible;
        }
        return this;
    }

    private void OnCardButtonClick(object sender, RoutedEventArgs e) => _onClick?.Invoke();
}

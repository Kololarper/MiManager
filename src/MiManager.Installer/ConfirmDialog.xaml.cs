using System.Windows;

namespace MiManager.Installer;

public partial class ConfirmDialog : Window
{
    public bool IsChecked => OptionCheckBox.IsChecked == true;

    public ConfirmDialog(
        string title,
        string message,
        string confirmLabel,
        bool isDanger = false,
        string? checkBoxLabel = null,
        bool checkBoxDefault = false)
    {
        InitializeComponent();

        Title = title;
        TitleText.Text = title;
        BodyText.Text = message;
        ConfirmBtn.Content = confirmLabel;

        if (isDanger)
            ConfirmBtn.Style = (Style)Application.Current.Resources["FluentDangerButtonStyle"];

        if (!string.IsNullOrWhiteSpace(checkBoxLabel))
        {
            OptionCheckBox.Content = checkBoxLabel;
            OptionCheckBox.IsChecked = checkBoxDefault;
            OptionCheckBox.Visibility = Visibility.Visible;
        }

        SourceInitialized += (_, _) => DwmHelper.ApplyWindows11Frame(this, FluentTheme.IsDarkTheme);
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}

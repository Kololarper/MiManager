using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace XiControl.WinUI.Controls;

public sealed partial class PageHeaderControl : UserControl
{
    public PageHeaderControl(string title, string? subtitle = null)
    {
        InitializeComponent();
        HeaderTitle.Text = title;
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            HeaderSubtitle.Text = subtitle;
            HeaderSubtitle.Visibility = Visibility.Visible;
        }
    }
}

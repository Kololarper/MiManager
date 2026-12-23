using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace XiControl.WinUI.Controls;

public sealed partial class SegmentedSwitchControl : UserControl
{
    private readonly Action<bool> _onSelectedFirst;
    private bool _firstSelected;

    public SegmentedSwitchControl(string firstLabel, string secondLabel, bool firstSelected, Action<bool> onSelectedFirst)
    {
        InitializeComponent();
        _onSelectedFirst = onSelectedFirst;
        FirstButton.Content = firstLabel;
        SecondButton.Content = secondLabel;
        UpdateState(firstSelected);
    }

    private void UpdateState(bool first)
    {
        _firstSelected = first;
        FirstButton.IsChecked = first;
        SecondButton.IsChecked = !first;
        FirstButton.FontWeight = first ? FontWeights.SemiBold : FontWeights.Normal;
        SecondButton.FontWeight = !first ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void OnFirstClicked(object sender, RoutedEventArgs e)
    {
        if (_firstSelected) { FirstButton.IsChecked = true; return; }
        UpdateState(true);
        _onSelectedFirst(true);
    }

    private void OnSecondClicked(object sender, RoutedEventArgs e)
    {
        if (!_firstSelected) { SecondButton.IsChecked = true; return; }
        UpdateState(false);
        _onSelectedFirst(false);
    }
}

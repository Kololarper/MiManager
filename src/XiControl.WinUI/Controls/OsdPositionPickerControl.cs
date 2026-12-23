using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using XiControl.Localization;
using XiControl.Ui;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Controls;

/// <summary>
/// Theme-reactive interactive 3×3 Windows 11 screen position picker for OSD notifications.
/// </summary>
public sealed class OsdPositionPickerControl : Grid
{
    private readonly Action<OsdPosition> _onChanged;
    private readonly Button[] _cells = new Button[9];
    private OsdPosition _selected;

    public OsdPositionPickerControl(OsdPosition initial, Action<OsdPosition> onChanged)
    {
        _selected = initial;
        _onChanged = onChanged;
        ColumnSpacing = 4;
        RowSpacing = 4;

        for (int i = 0; i < 3; i++)
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(25) });
        }

        for (int i = 0; i < 9; i++)
        {
            var pos = (OsdPosition)i;
            var btn = new Button
            {
                Width = 38,
                Height = 25,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(4),
            };
            ToolTipService.SetToolTip(btn, Loc.T("settings.osd.position." + pos.ToString().ToLowerInvariant()));
            btn.Click += (_, _) =>
            {
                if (_selected == pos) return;
                _selected = pos;
                UpdateVisuals();
                _onChanged(pos);
            };
            Grid.SetRow(btn, i / 3);
            Grid.SetColumn(btn, i % 3);
            _cells[i] = btn;
            Children.Add(btn);
        }

        ActualThemeChanged += (_, _) => UpdateVisuals();
        UpdateVisuals();
    }

    private void UpdateVisuals()
    {
        bool isDark = ActualTheme != ElementTheme.Light;
        var accentCol = ThemeService.GetWindowsAccentColor(isDark);
        var accentBrush = new SolidColorBrush(accentCol);
        var pillBrush = new SolidColorBrush(isDark ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White);

        for (int i = 0; i < 9; i++)
        {
            bool sel = i == (int)_selected;
            _cells[i].ClearValue(Control.BackgroundProperty);
            if (sel)
            {
                _cells[i].Background = accentBrush;
                _cells[i].Content = new Border
                {
                    Width = 16,
                    Height = 9,
                    CornerRadius = new CornerRadius(2),
                    Background = pillBrush,
                    Opacity = 0.85,
                };
            }
            else
            {
                _cells[i].Content = null;
            }
        }
    }
}

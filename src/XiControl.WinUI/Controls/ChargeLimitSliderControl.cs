using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Controls;

/// <summary>
/// Full-width Windows 11 Fluent Design snapped charge-limit selector.
/// Displays evenly spaced predefined stops (e.g. 40%, 50%, 60%, 70%, 80%) with
/// percentage labels above, circular stop indicators along a single horizontal track,
/// an accent fill bar, and a draggable snapping thumb.
/// </summary>
public sealed class ChargeLimitSliderControl : UserControl
{
    private readonly double _sidePad;
    private readonly double _trackY;
    private readonly double _trackHeight;
    private readonly double _dotSize;
    private readonly double _thumbSize;
    private readonly double _thumbInnerSize;
    private readonly double _controlHeight;
    private readonly double _labelFontSize;
    private readonly double _labelSelectedFontSize;
    private readonly double _labelTop;

    private readonly int[] _presets;
    private readonly Action<int> _onCommitted;
    private readonly Action<int>? _onPreviewChanged;
    private readonly Func<bool> _resolveIsDark;

    private readonly Canvas _canvas;
    private readonly Border _trackBg;
    private readonly Border _trackFill;
    private readonly Border _thumb;
    private readonly Ellipse _thumbInner;
    private readonly ScaleTransform _thumbInnerScale;
    private readonly TranslateTransform _thumbTranslate;
    private readonly List<(TextBlock Label, Ellipse Dot, double X)> _stops = [];

    private int _selectedIndex;
    private int _previewIndex;
    private double _thumbX;
    private bool _dragging;
    private bool _hovered;
    private bool _enabled = true;
    private Storyboard? _snapSb;

    public int SelectedPercent => _presets[_selectedIndex];

    public ChargeLimitSliderControl(
        IReadOnlyList<int> presets,
        int initialPercent,
        bool isEnabled,
        Func<bool> resolveIsDark,
        Action<int> onCommitted,
        Action<int>? onPreviewChanged = null,
        bool compact = false)
    {
        _sidePad = compact ? 14.0 : 24.0;
        _trackY = compact ? 38.0 : 50.0;
        _trackHeight = compact ? 4.0 : 5.0;
        _dotSize = compact ? 10.0 : 12.0;
        _thumbSize = compact ? 20.0 : 24.0;
        _thumbInnerSize = compact ? 10.0 : 12.0;
        _controlHeight = compact ? 54.0 : 72.0;
        _labelFontSize = compact ? 11.5 : 13.0;
        _labelSelectedFontSize = compact ? 12.0 : 14.0;
        _labelTop = compact ? 4.0 : 6.0;

        _presets = presets.Count > 0
            ? [.. presets.Distinct().Order()]
            : [40, 50, 60, 70, 80];
        _resolveIsDark = resolveIsDark;
        _onCommitted = onCommitted;
        _onPreviewChanged = onPreviewChanged;

        _selectedIndex = FindNearestIndex(initialPercent);
        _previewIndex = _selectedIndex;
        _enabled = isEnabled;

        HorizontalAlignment = HorizontalAlignment.Stretch;
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        Background = new SolidColorBrush(Colors.Transparent);

        _canvas = new Canvas
        {
            Height = _controlHeight,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Colors.Transparent),
        };

        _trackBg = new Border
        {
            Height = _trackHeight,
            CornerRadius = new CornerRadius(_trackHeight / 2),
        };
        Canvas.SetTop(_trackBg, _trackY - _trackHeight / 2);
        _canvas.Children.Add(_trackBg);

        _trackFill = new Border
        {
            Height = _trackHeight,
            CornerRadius = new CornerRadius(_trackHeight / 2),
        };
        Canvas.SetTop(_trackFill, _trackY - _trackHeight / 2);
        _canvas.Children.Add(_trackFill);

        for (int i = 0; i < _presets.Length; i++)
        {
            var label = new TextBlock
            {
                Text = $"{_presets[i]}%",
                FontSize = _labelFontSize,
                TextAlignment = TextAlignment.Center,
                Width = 44,
                IsHitTestVisible = false,
            };
            Canvas.SetTop(label, _labelTop);
            _canvas.Children.Add(label);

            var dot = new Ellipse
            {
                Width = _dotSize,
                Height = _dotSize,
                StrokeThickness = 2,
                IsHitTestVisible = false,
            };
            Canvas.SetTop(dot, _trackY - _dotSize / 2);
            _canvas.Children.Add(dot);

            _stops.Add((label, dot, 0));
        }

        _thumbInnerScale = new ScaleTransform { ScaleX = 1.0, ScaleY = 1.0 };
        _thumbInner = new Ellipse
        {
            Width = _thumbInnerSize,
            Height = _thumbInnerSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RenderTransform = _thumbInnerScale,
        };

        _thumbTranslate = new TranslateTransform();
        _thumb = new Border
        {
            Width = _thumbSize,
            Height = _thumbSize,
            CornerRadius = new CornerRadius(_thumbSize / 2),
            BorderThickness = new Thickness(1.5),
            Child = _thumbInner,
            RenderTransform = _thumbTranslate,
            IsHitTestVisible = false,
        };
        Canvas.SetTop(_thumb, _trackY - _thumbSize / 2);
        Canvas.SetLeft(_thumb, -_thumbSize / 2);
        _canvas.Children.Add(_thumb);

        Content = _canvas;
        Opacity = _enabled ? 1.0 : 0.45;
        ProtectedCursor = InputSystemCursor.Create(_enabled ? InputSystemCursorShape.Hand : InputSystemCursorShape.Arrow);

        SizeChanged += (_, _) => LayoutStops(animate: false);
        Loaded += (_, _) =>
        {
            LayoutStops(animate: false);
            ThemeService.AppThemeChanged += OnThemeChanged;
        };
        Unloaded += (_, _) =>
        {
            ThemeService.AppThemeChanged -= OnThemeChanged;
            _snapSb?.Stop();
        };

        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCanceled += OnPointerCanceled;
        PointerEntered += OnPointerEntered;
        PointerExited += OnPointerExited;
        KeyDown += OnKeyDown;

        ApplyVisualColors();
    }

    public void SetEnabled(bool enabled)
    {
        if (_enabled == enabled) return;
        _enabled = enabled;
        Opacity = enabled ? 1.0 : 0.45;
        ProtectedCursor = InputSystemCursor.Create(enabled ? InputSystemCursorShape.Hand : InputSystemCursorShape.Arrow);
        if (!enabled && _dragging)
        {
            _dragging = false;
            SnapToIndex(_selectedIndex, commit: false);
        }
        ApplyVisualColors();
    }

    public void SetValue(int percent, bool animate = true)
    {
        int idx = FindNearestIndex(percent);
        if (idx == _selectedIndex && idx == _previewIndex) return;
        _selectedIndex = idx;
        _previewIndex = idx;
        if (_dragging) return;
        if (animate && _canvas.ActualWidth > _sidePad * 2)
            SnapToIndex(idx, commit: false);
        else
            LayoutStops(animate: false);
    }

    public void RefreshTheme() => ApplyVisualColors();

    private void OnThemeChanged() => DispatcherQueue.TryEnqueue(ApplyVisualColors);

    private int FindNearestIndex(int percent)
    {
        int best = 0;
        int bestDiff = int.MaxValue;
        for (int i = 0; i < _presets.Length; i++)
        {
            int diff = Math.Abs(_presets[i] - percent);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = i;
            }
        }
        return best;
    }

    private double MinX => _sidePad;
    private double MaxX => Math.Max(_sidePad, _canvas.ActualWidth - _sidePad);

    private double StopXForIndex(int index)
    {
        if (_presets.Length <= 1) return _canvas.ActualWidth / 2;
        double span = MaxX - MinX;
        return MinX + span * index / (_presets.Length - 1);
    }

    private int NearestIndexForX(double x)
    {
        if (_presets.Length <= 1) return 0;
        double clamped = Math.Clamp(x, MinX, MaxX);
        double ratio = (clamped - MinX) / Math.Max(1.0, MaxX - MinX);
        return Math.Clamp((int)Math.Round(ratio * (_presets.Length - 1)), 0, _presets.Length - 1);
    }

    private void LayoutStops(bool animate)
    {
        double w = _canvas.ActualWidth;
        if (w <= 1) return;

        double span = Math.Max(0, MaxX - MinX);
        Canvas.SetLeft(_trackBg, MinX);
        _trackBg.Width = span;
        Canvas.SetLeft(_trackFill, MinX);

        for (int i = 0; i < _stops.Count; i++)
        {
            double x = StopXForIndex(i);
            var (label, dot, _) = _stops[i];
            Canvas.SetLeft(label, x - label.Width / 2);
            Canvas.SetLeft(dot, x - _dotSize / 2);
            _stops[i] = (label, dot, x);
        }

        double targetX = StopXForIndex(_previewIndex);
        if (animate)
            AnimateThumbTo(targetX);
        else
            SetThumbPosition(targetX);

        ApplyVisualColors();
    }

    private void SetThumbPosition(double x)
    {
        _snapSb?.Stop();
        _thumbX = x;
        _thumbTranslate.X = x;
        _trackFill.Width = Math.Max(0, x - MinX);
    }

    private void AnimateThumbTo(double targetX)
    {
        _snapSb?.Stop();
        var sb = new Storyboard();
        var ease = new ExponentialEase { Exponent = 4.2, EasingMode = EasingMode.EaseOut };
        var dur = new Duration(TimeSpan.FromMilliseconds(125));

        var tx = new DoubleAnimation { To = targetX, Duration = dur, EasingFunction = ease };
        Storyboard.SetTarget(tx, _thumbTranslate);
        Storyboard.SetTargetProperty(tx, "X");
        sb.Children.Add(tx);

        var fw = new DoubleAnimation
        {
            To = Math.Max(0, targetX - MinX),
            Duration = dur,
            EasingFunction = ease,
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(fw, _trackFill);
        Storyboard.SetTargetProperty(fw, "Width");
        sb.Children.Add(fw);

        _thumbX = targetX;
        _snapSb = sb;
        sb.Begin();
    }

    private void UpdateThumbScale()
    {
        double scale = !_enabled ? 1.0 : _dragging ? 0.90 : _hovered ? 1.18 : 1.0;
        var sb = new Storyboard();
        var ease = new ExponentialEase { Exponent = 3.5, EasingMode = EasingMode.EaseOut };
        var dur = new Duration(TimeSpan.FromMilliseconds(110));

        var sx = new DoubleAnimation { To = scale, Duration = dur, EasingFunction = ease };
        Storyboard.SetTarget(sx, _thumbInnerScale);
        Storyboard.SetTargetProperty(sx, "ScaleX");
        sb.Children.Add(sx);

        var sy = new DoubleAnimation { To = scale, Duration = dur, EasingFunction = ease };
        Storyboard.SetTarget(sy, _thumbInnerScale);
        Storyboard.SetTargetProperty(sy, "ScaleY");
        sb.Children.Add(sy);
        sb.Begin();
    }

    private void ApplyVisualColors()
    {
        bool dark = _resolveIsDark();
        var accent = ThemeService.GetWindowsAccentColor(dark);

        var accentBrush = new SolidColorBrush(accent);
        var trackBgBrush = new SolidColorBrush(dark
            ? Windows.UI.Color.FromArgb(68, 255, 255, 255)
            : Windows.UI.Color.FromArgb(52, 0, 0, 0));
        var surfaceBrush = new SolidColorBrush(dark
            ? Windows.UI.Color.FromArgb(255, 69, 69, 69)
            : Windows.UI.Color.FromArgb(255, 255, 255, 255));
        var thumbBorderBrush = new SolidColorBrush(dark
            ? Windows.UI.Color.FromArgb(55, 255, 255, 255)
            : Windows.UI.Color.FromArgb(40, 0, 0, 0));
        var primaryText = new SolidColorBrush(dark
            ? Windows.UI.Color.FromArgb(255, 255, 255, 255)
            : Windows.UI.Color.FromArgb(255, 26, 26, 26));
        var mutedText = new SolidColorBrush(dark
            ? Windows.UI.Color.FromArgb(165, 255, 255, 255)
            : Windows.UI.Color.FromArgb(165, 0, 0, 0));
        var inactiveDotFill = new SolidColorBrush(dark
            ? Windows.UI.Color.FromArgb(255, 45, 45, 45)
            : Windows.UI.Color.FromArgb(255, 245, 245, 245));
        var inactiveDotStroke = new SolidColorBrush(dark
            ? Windows.UI.Color.FromArgb(115, 255, 255, 255)
            : Windows.UI.Color.FromArgb(95, 0, 0, 0));

        _trackBg.Background = trackBgBrush;
        _trackFill.Background = accentBrush;
        _thumb.Background = surfaceBrush;
        _thumb.BorderBrush = _dragging || _hovered ? accentBrush : thumbBorderBrush;
        _thumbInner.Fill = accentBrush;

        for (int i = 0; i < _stops.Count; i++)
        {
            var (label, dot, _) = _stops[i];
            bool isSelected = i == _previewIndex;
            bool isPassed = i < _previewIndex;

            label.FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal;
            label.FontSize = isSelected ? _labelSelectedFontSize : _labelFontSize;
            label.Foreground = isSelected ? accentBrush : (isPassed ? primaryText : mutedText);

            if (isSelected)
            {
                dot.Opacity = 0;
            }
            else if (isPassed)
            {
                dot.Opacity = 1;
                dot.Fill = accentBrush;
                dot.Stroke = accentBrush;
            }
            else
            {
                dot.Opacity = 1;
                dot.Fill = inactiveDotFill;
                dot.Stroke = inactiveDotStroke;
            }
        }
    }

    private void SnapToIndex(int index, bool commit)
    {
        index = Math.Clamp(index, 0, _presets.Length - 1);
        _previewIndex = index;
        bool changed = index != _selectedIndex;
        _selectedIndex = index;

        AnimateThumbTo(StopXForIndex(index));
        ApplyVisualColors();

        if (commit && changed)
            _onCommitted(_presets[index]);
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_enabled) return;
        Focus(FocusState.Pointer);
        _dragging = true;
        CapturePointer(e.Pointer);
        double x = Math.Clamp(e.GetCurrentPoint(_canvas).Position.X, MinX, MaxX);
        SetThumbPosition(x);
        int nearest = NearestIndexForX(x);
        if (nearest != _previewIndex)
        {
            _previewIndex = nearest;
            ApplyVisualColors();
            _onPreviewChanged?.Invoke(_presets[nearest]);
        }
        UpdateThumbScale();
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_enabled || !_dragging) return;
        double x = Math.Clamp(e.GetCurrentPoint(_canvas).Position.X, MinX, MaxX);
        SetThumbPosition(x);
        int nearest = NearestIndexForX(x);
        if (nearest != _previewIndex)
        {
            _previewIndex = nearest;
            ApplyVisualColors();
            _onPreviewChanged?.Invoke(_presets[nearest]);
        }
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ReleasePointerCapture(e.Pointer);
        int nearest = NearestIndexForX(Math.Clamp(e.GetCurrentPoint(_canvas).Position.X, MinX, MaxX));
        SnapToIndex(nearest, commit: true);
        UpdateThumbScale();
        e.Handled = true;
    }

    private void OnPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ReleasePointerCapture(e.Pointer);
        SnapToIndex(_selectedIndex, commit: false);
        UpdateThumbScale();
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _hovered = true;
        ApplyVisualColors();
        UpdateThumbScale();
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _hovered = false;
        ApplyVisualColors();
        UpdateThumbScale();
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!_enabled) return;
        int next = e.Key switch
        {
            VirtualKey.Left or VirtualKey.Down => Math.Max(0, _selectedIndex - 1),
            VirtualKey.Right or VirtualKey.Up => Math.Min(_presets.Length - 1, _selectedIndex + 1),
            VirtualKey.Home => 0,
            VirtualKey.End => _presets.Length - 1,
            _ => -1,
        };
        if (next >= 0 && next != _selectedIndex)
        {
            SnapToIndex(next, commit: true);
            _onPreviewChanged?.Invoke(_presets[next]);
            e.Handled = true;
        }
    }
}

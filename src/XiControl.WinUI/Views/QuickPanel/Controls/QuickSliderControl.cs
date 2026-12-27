using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;
using XiControl.WinUI.Helpers;

namespace XiControl.WinUI.Views.QuickPanel.Controls;

/// <summary>
/// Native Windows 11 <c>Win+A</c> Quick Settings horizontal slider:
/// 32×32 icon/action button + full-width 4 px rounded track + double-ring Fluent thumb +
/// unclipped floating percentage tooltip while hovering/dragging (zero permanent numeric column).
/// Includes keyboard editing and UI Automation <see cref="IRangeValueProvider"/> support.
/// </summary>
internal sealed class QuickSliderControl : Grid
{
    private const double TrackHeight = 4.0;
    private const double ThumbOuterSize = 20.0;
    private const double ThumbInnerSize = 10.0;
    private const double TrackAreaHeight = 32.0;
    private const double SidePad = 10.0;

    private readonly QuickPanelPalette _palette;
    private readonly Action<int>? _onValueChanged;
    private readonly Func<int, bool, string> _formatTooltip;
    private readonly Canvas _trackCanvas;
    private readonly Border _trackBg;
    private readonly Border _trackFill;
    private readonly Border _thumb;
    private readonly Ellipse _thumbInner;
    private readonly TranslateTransform _thumbTranslate;
    private readonly Popup _tipPopup;
    private readonly Border _tipBorder;
    private readonly TextBlock _tipText;
    private readonly Button? _iconButton;
    private readonly FontIcon? _dynamicGlyphIcon;
    private readonly IconElement? _vectorIcon;

    private int _value;
    private bool _muted;
    private bool _hovered;
    private bool _dragging;

    public int Value => _value;
    public bool IsMuted => _muted;

    public QuickSliderControl(
        QuickPanelPalette palette,
        string accessibleName,
        int initialValue,
        bool isMuted,
        FluentRegularIcon? staticIcon,
        string? dynamicGlyph,
        Action? onIconClicked,
        Action<int>? onValueChanged,
        Func<int, bool, string>? formatTooltip = null)
    {
        _palette = palette;
        _onValueChanged = onValueChanged;
        _formatTooltip = formatTooltip ?? ((v, m) => m ? "Muted" : $"{v}%");
        _value = Math.Clamp(initialValue, 0, 100);
        _muted = isMuted;

        ColumnSpacing = 8;
        Height = 34;
        Background = palette.Transparent;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        if (staticIcon is { } fi)
            _vectorIcon = FluentIcons.CreateRegularIcon(fi, 16, palette.PrimaryText);
        else
            _dynamicGlyphIcon = new FontIcon { Glyph = dynamicGlyph ?? "\uE995", FontSize = 16, Foreground = palette.PrimaryText };

        UIElement iconContent = (UIElement?)_vectorIcon ?? _dynamicGlyphIcon!;

        if (onIconClicked is not null)
        {
            _iconButton = new Button
            {
                Width = 32,
                Height = 32,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                Background = palette.Transparent,
                BorderThickness = new Thickness(0),
                UseSystemFocusVisuals = true,
                Content = iconContent,
            };
            palette.ApplySubtleButtonStates(_iconButton);
            QuickPanelMotion.AttachPressSquash(_iconButton, 0.92f);
            _iconButton.Click += (_, _) => onIconClicked();
            AutomationProperties.SetName(_iconButton, accessibleName);
            Children.Add(_iconButton);
        }
        else
        {
            var iconWrap = new Border
            {
                Width = 32,
                Height = 32,
                Background = palette.Transparent,
                Child = iconContent,
            };
            Children.Add(iconWrap);
        }

        _trackCanvas = new HandCursorCanvas
        {
            Height = TrackAreaHeight,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            Background = palette.Transparent,
            IsTabStop = true,
            UseSystemFocusVisuals = true,
        };
        AutomationProperties.SetName(_trackCanvas, accessibleName);

        _trackBg = new Border
        {
            Height = TrackHeight,
            CornerRadius = new CornerRadius(TrackHeight / 2),
            IsHitTestVisible = false,
        };
        Canvas.SetTop(_trackBg, (TrackAreaHeight - TrackHeight) * 0.5);
        _trackCanvas.Children.Add(_trackBg);

        _trackFill = new Border
        {
            Height = TrackHeight,
            CornerRadius = new CornerRadius(TrackHeight / 2),
            IsHitTestVisible = false,
        };
        Canvas.SetTop(_trackFill, (TrackAreaHeight - TrackHeight) * 0.5);
        _trackCanvas.Children.Add(_trackFill);

        _thumbInner = new Ellipse
        {
            Width = ThumbInnerSize,
            Height = ThumbInnerSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _thumbTranslate = new TranslateTransform();
        _thumb = new Border
        {
            Width = ThumbOuterSize,
            Height = ThumbOuterSize,
            CornerRadius = new CornerRadius(ThumbOuterSize / 2),
            BorderThickness = new Thickness(1),
            Child = _thumbInner,
            RenderTransform = _thumbTranslate,
            IsHitTestVisible = false,
        };
        Canvas.SetTop(_thumb, (TrackAreaHeight - ThumbOuterSize) * 0.5);
        Canvas.SetLeft(_thumb, -ThumbOuterSize * 0.5);
        _trackCanvas.Children.Add(_thumb);

        _tipText = new TextBlock
        {
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center,
        };
        _tipBorder = new Border
        {
            Padding = new Thickness(8, 4, 8, 4),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Child = _tipText,
        };
        _tipPopup = new Popup
        {
            IsLightDismissEnabled = false,
            ShouldConstrainToRootBounds = true,
            Child = _tipBorder,
        };
        _trackCanvas.Children.Add(_tipPopup);

        Grid.SetColumn(_trackCanvas, 1);
        Children.Add(_trackCanvas);

        _trackCanvas.SizeChanged += (_, _) => LayoutVisuals();
        _trackCanvas.PointerEntered += (_, _) =>
        {
            _hovered = true;
            UpdateThumbAndTip();
        };
        _trackCanvas.PointerExited += (_, _) =>
        {
            _hovered = false;
            UpdateThumbAndTip();
        };
        _trackCanvas.PointerPressed += OnTrackPointerPressed;
        _trackCanvas.PointerMoved += OnTrackPointerMoved;
        _trackCanvas.PointerReleased += OnTrackPointerReleased;
        _trackCanvas.PointerCanceled += OnTrackPointerCanceled;
        _trackCanvas.PointerCaptureLost += (_, _) =>
        {
            if (_dragging)
            {
                _dragging = false;
                UpdateThumbAndTip();
            }
        };
        _trackCanvas.KeyDown += OnTrackKeyDown;
        _trackCanvas.PointerWheelChanged += OnTrackPointerWheelChanged;
        Unloaded += (_, _) => _tipPopup.IsOpen = false;

        ApplyTheme();
        LayoutVisuals();
    }

    public void ApplyTheme()
    {
        if (_vectorIcon is not null) _vectorIcon.Foreground = _palette.PrimaryText;
        if (_dynamicGlyphIcon is not null) _dynamicGlyphIcon.Foreground = _palette.PrimaryText;
        if (_iconButton is not null) _palette.ApplySubtleButtonStates(_iconButton);

        _trackBg.Background = _palette.CreateSliderTrackBg();
        _thumb.Background = _palette.CreateSliderThumbSurface();
        _thumb.BorderBrush = _palette.CreateSliderThumbBorder();
        _tipBorder.Background = _palette.CreateDragGhostBackground();
        _tipBorder.BorderBrush = _palette.InactivePillBorder;
        _tipText.Foreground = _palette.PrimaryText;

        UpdateFillBrush();
    }

    public void SetState(int value, bool isMuted = false, string? dynamicGlyph = null)
    {
        int clamped = Math.Clamp(value, 0, 100);
        if (dynamicGlyph is not null && _dynamicGlyphIcon is not null)
            _dynamicGlyphIcon.Glyph = dynamicGlyph;

        _muted = isMuted;
        if (!_dragging)
            _value = clamped;

        UpdateFillBrush();
        LayoutVisuals();
        if (_tipPopup.IsOpen)
            UpdateTooltipPositionAndText();
    }

    public void SetValueFromAutomation(int value) => ApplyUserValue(value, fireCallback: true);

    private void UpdateFillBrush()
    {
        var fill = _muted ? _palette.SecondaryText : _palette.Accent;
        _trackFill.Background = fill;
        _thumbInner.Fill = fill;
    }

    private double MinX => SidePad;
    private double MaxX => Math.Max(SidePad, _trackCanvas.ActualWidth - SidePad);

    private double XForValue(int val)
    {
        double span = Math.Max(0, MaxX - MinX);
        return MinX + span * (Math.Clamp(val, 0, 100) / 100.0);
    }

    private int ValueForX(double x)
    {
        double span = Math.Max(1.0, MaxX - MinX);
        double ratio = Math.Clamp((x - MinX) / span, 0.0, 1.0);
        return (int)Math.Round(ratio * 100.0);
    }

    private void LayoutVisuals()
    {
        double w = _trackCanvas.ActualWidth;
        if (w <= 1) return;

        double span = Math.Max(0, MaxX - MinX);
        Canvas.SetLeft(_trackBg, MinX);
        _trackBg.Width = span;
        Canvas.SetLeft(_trackFill, MinX);

        double x = XForValue(_value);
        _thumbTranslate.X = x;
        _trackFill.Width = Math.Max(0, x - MinX);
        AutomationProperties.SetItemStatus(_trackCanvas, _formatTooltip(_value, _muted));
    }

    private void UpdateThumbAndTip()
    {
        float scale = _dragging ? 0.85f : _hovered ? 1.2f : 1.0f;
        QuickPanelMotion.AnimateScale(_thumbInner, scale, _dragging ? 90 : 120);

        bool showTip = (_hovered || _dragging) && _trackCanvas.ActualWidth > 1 && IsLoaded;
        if (showTip)
        {
            UpdateTooltipPositionAndText();
            _tipPopup.IsOpen = true;
        }
        else
        {
            _tipPopup.IsOpen = false;
        }
    }

    private void UpdateTooltipPositionAndText()
    {
        _tipText.Text = _formatTooltip(_value, _muted);
        _tipBorder.Measure(new Windows.Foundation.Size(120, 40));
        double tipW = _tipBorder.DesiredSize.Width > 0 ? _tipBorder.DesiredSize.Width : 38;
        double tipH = _tipBorder.DesiredSize.Height > 0 ? _tipBorder.DesiredSize.Height : 24;
        double x = XForValue(_value);
        double maxOffset = Math.Max(0, _trackCanvas.ActualWidth - tipW);
        _tipPopup.HorizontalOffset = Math.Clamp(x - tipW * 0.5, -4, maxOffset + 4);
        _tipPopup.VerticalOffset = -tipH - 2;
    }

    private void ApplyUserValue(int val, bool fireCallback)
    {
        int clamped = Math.Clamp(val, 0, 100);
        if (clamped == _value) return;
        _value = clamped;
        LayoutVisuals();
        if (_tipPopup.IsOpen)
            UpdateTooltipPositionAndText();
        if (fireCallback)
            _onValueChanged?.Invoke(_value);
    }

    private void OnTrackPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(_trackCanvas);
        if (!pt.Properties.IsLeftButtonPressed) return;
        _trackCanvas.Focus(FocusState.Pointer);
        _dragging = true;
        _trackCanvas.CapturePointer(e.Pointer);
        ApplyUserValue(ValueForX(pt.Position.X), fireCallback: true);
        UpdateThumbAndTip();
        e.Handled = true;
    }

    private void OnTrackPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        ApplyUserValue(ValueForX(e.GetCurrentPoint(_trackCanvas).Position.X), fireCallback: true);
        e.Handled = true;
    }

    private void OnTrackPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        try { _trackCanvas.ReleasePointerCapture(e.Pointer); } catch { /* ignore */ }
        ApplyUserValue(ValueForX(e.GetCurrentPoint(_trackCanvas).Position.X), fireCallback: true);
        UpdateThumbAndTip();
        e.Handled = true;
    }

    private void OnTrackPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        try { _trackCanvas.ReleasePointerCapture(e.Pointer); } catch { /* ignore */ }
        UpdateThumbAndTip();
    }

    private void OnTrackPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        int delta = e.GetCurrentPoint(_trackCanvas).Properties.MouseWheelDelta;
        if (delta == 0) return;
        bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        int step = shift ? 5 : 2;
        ApplyUserValue(_value + (delta > 0 ? step : -step), fireCallback: true);
        if (_hovered && _trackCanvas.ActualWidth > 1 && IsLoaded)
        {
            UpdateTooltipPositionAndText();
            _tipPopup.IsOpen = true;
        }
        e.Handled = true;
    }

    private void OnTrackKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        int step = shift ? 1 : 2;
        int? next = e.Key switch
        {
            VirtualKey.Left or VirtualKey.Down => _value - step,
            VirtualKey.Right or VirtualKey.Up => _value + step,
            VirtualKey.PageDown => _value - 10,
            VirtualKey.PageUp => _value + 10,
            VirtualKey.Home => 0,
            VirtualKey.End => 100,
            _ => null,
        };
        if (next is int target)
        {
            ApplyUserValue(target, fireCallback: true);
            e.Handled = true;
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new QuickSliderAutomationPeer(this);

    private sealed class HandCursorCanvas : Canvas
    {
        public HandCursorCanvas() => ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
    }

    private sealed class QuickSliderAutomationPeer(QuickSliderControl owner)
        : FrameworkElementAutomationPeer(owner), IRangeValueProvider
    {
        protected override string GetClassNameCore() => nameof(QuickSliderControl);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
        protected override object? GetPatternCore(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.RangeValue ? this : base.GetPatternCore(patternInterface);

        public bool IsReadOnly => false;
        public double LargeChange => 10;
        public double Maximum => 100;
        public double Minimum => 0;
        public double SmallChange => 2;
        public double Value => owner.Value;
        public void SetValue(double value) => owner.SetValueFromAutomation((int)Math.Round(value));
    }
}

using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using XiControl.Config;
using XiControl.Contracts;
using XiControl.Localization;
using XiControl.SystemIntegration;

namespace XiControl.WinUI.Controls;

/// <summary>
/// Theme-reactive interactive WinUI 3 XAML Canvas editor for the log-scale Auto-Brightness curve (AC &amp; Battery).
/// </summary>
public sealed class CurveEditorControl : UserControl
{
    private const int Samples = 64;
    private const double HitRadius = 11;
    private const double PadL = 42, PadR = 18, PadT = 16, PadB = 28;
    private static readonly float[] Decades = [1, 10, 100, 1000, 10_000];
    private static readonly int[] Percents = [0, 50, 100];
    private static double MaxLog => Math.Log10(1 + CurveEdit.MaxLux);

    private HardwareConfigSnapshot _config;
    private float _currentLux;
    private readonly Action<bool, IReadOnlyList<BrightnessPoint>> _onCommitCurve;
    private readonly Canvas _canvas;
    private readonly Border _container;

    private bool _ac;
    private List<BrightnessPoint> _pts;
    private int _dragIdx = -1;
    private int _selectedIdx = -1;
    private bool _dirty;
    private long _lastTapTick;
    private Windows.Foundation.Point _lastTapPos;
    private float _lastDrawnLux = float.NaN;
    private double _lastDrawnLuxX = double.NaN;
    private int _pointsVersion;
    private int _lastDrawnPointsVersion = -1;
    private BrightnessPoint[]? _lastOtherPts;

    public CurveEditorControl(
        HardwareConfigSnapshot config,
        float initialLux,
        bool ac,
        Action<bool, IReadOnlyList<BrightnessPoint>> onCommitCurve)
    {
        _config = config;
        _currentLux = initialLux;
        _ac = ac;
        _onCommitCurve = onCommitCurve;
        _pts = [.. CurveFor(config, ac).Select(p => p.ToModel())];

        Height = 200;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        IsTabStop = true;

        _canvas = new Canvas
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = new SolidColorBrush(Colors.Transparent),
        };
        _container = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Child = _canvas,
        };
        Content = _container;

        SizeChanged += (_, _) => Redraw();
        ActualThemeChanged += (_, _) => Redraw();
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        RightTapped += OnRightTapped;
    }

    private static System.Collections.Immutable.ImmutableArray<BrightnessCurvePointDto> CurveFor(HardwareConfigSnapshot cfg, bool ac) =>
        ac ? cfg.BrightnessCurveAc : cfg.BrightnessCurveBattery;

    public void SetSource(bool ac)
    {
        if (_dirty) Commit();
        _ac = ac;
        _pts = [.. CurveFor(_config, ac).Select(p => p.ToModel())];
        _pointsVersion++;
        _dragIdx = _selectedIdx = -1;
        Redraw();
    }

    public void UpdateLiveState(HardwareConfigSnapshot config, float currentLux)
    {
        _config = config;
        _currentLux = currentLux;
        bool ptsChanged = false;
        if (_dragIdx < 0 && !_dirty)
        {
            var latest = CurveFor(_config, _ac).Select(p => p.ToModel()).ToArray();
            if (!PointsEqual(_pts, latest))
            {
                _pts = [.. latest];
                _pointsVersion++;
                ptsChanged = true;
            }
        }

        bool hasLux = !float.IsNaN(_currentLux) && _currentLux >= 0;
        bool hadLux = !float.IsNaN(_lastDrawnLux) && _lastDrawnLux >= 0;
        double nextLuxX = hasLux && ActualWidth >= 80 ? ToX(Math.Min(_currentLux, CurveEdit.MaxLux)) : double.NaN;

        bool luxMoved = hasLux != hadLux ||
                        (hasLux && (double.IsNaN(_lastDrawnLuxX) || Math.Abs(nextLuxX - _lastDrawnLuxX) >= 0.75));

        if (!ptsChanged && !luxMoved && _lastDrawnPointsVersion == _pointsVersion)
            return;

        Redraw();
    }

    private static bool PointsEqual(List<BrightnessPoint> current, BrightnessPoint[] incoming)
    {
        if (current.Count != incoming.Length) return false;
        for (int i = 0; i < incoming.Length; i++)
        {
            if (MathF.Abs(current[i].Lux - incoming[i].Lux) > 0.05f ||
                current[i].Percent != incoming[i].Percent)
            {
                return false;
            }
        }
        return true;
    }

    private double Gap => Math.Max(0.01, _config.AutoBrightnessHysteresis);

    private (double Left, double Top, double Width, double Height, double Right, double Bottom) PlotRect()
    {
        double w = Math.Max(80, ActualWidth - PadL - PadR);
        double h = Math.Max(50, ActualHeight - PadT - PadB);
        return (PadL, PadT, w, h, PadL + w, PadT + h);
    }

    private double ToX(float lux)
    {
        var p = PlotRect();
        return p.Left + (Math.Log10(1 + Math.Max(0, lux)) / MaxLog) * p.Width;
    }

    private double ToY(int percent)
    {
        var p = PlotRect();
        return p.Bottom - (percent / 100.0) * p.Height;
    }

    private float LuxAt(double x)
    {
        var p = PlotRect();
        double norm = Math.Clamp((x - p.Left) / p.Width, 0, 1);
        return (float)Math.Round(Math.Pow(10, MaxLog * norm) - 1, 1);
    }

    private int PercentAt(double y)
    {
        var p = PlotRect();
        return (int)Math.Round(Math.Clamp((p.Bottom - y) / p.Height, 0, 1) * 100);
    }

    private int HitTest(Windows.Foundation.Point pt)
    {
        for (int i = 0; i < _pts.Count; i++)
        {
            double dx = ToX(_pts[i].Lux) - pt.X;
            double dy = ToY(_pts[i].Percent) - pt.Y;
            if (dx * dx + dy * dy <= HitRadius * HitRadius)
                return i;
        }
        return -1;
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        Focus(FocusState.Pointer);
        var props = e.GetCurrentPoint(_canvas).Properties;
        var pos = e.GetCurrentPoint(_canvas).Position;
        int hit = HitTest(pos);

        if (props.IsLeftButtonPressed)
        {
            long now = Environment.TickCount64;
            bool isDouble = now - _lastTapTick < 350 &&
                            Math.Abs(pos.X - _lastTapPos.X) < 12 &&
                            Math.Abs(pos.Y - _lastTapPos.Y) < 12;
            _lastTapTick = now;
            _lastTapPos = pos;

            if (isDouble && hit < 0)
            {
                if (CurveEdit.Add(_pts, LuxAt(pos.X), PercentAt(pos.Y), Gap) is { } grown)
                {
                    _pts = grown;
                    Commit();
                    Redraw();
                }
                e.Handled = true;
                return;
            }

            if (hit >= 0)
            {
                _dragIdx = _selectedIdx = hit;
                CapturePointer(e.Pointer);
                Redraw();
                e.Handled = true;
            }
        }
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dragIdx < 0) return;
        var pos = e.GetCurrentPoint(_canvas).Position;
        _pts = CurveEdit.Move(_pts, _dragIdx, LuxAt(pos.X), PercentAt(pos.Y), Gap);
        _dirty = true;
        Redraw();
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_dragIdx >= 0)
        {
            _dragIdx = -1;
            ReleasePointerCapture(e.Pointer);
            Commit();
            Redraw();
            e.Handled = true;
        }
    }

    private void OnRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var pos = e.GetPosition(_canvas);
        int hit = HitTest(pos);
        if (hit >= 0 && CurveEdit.Remove(_pts, hit) is { } left)
        {
            _pts = left;
            _selectedIdx = -1;
            Commit();
            Redraw();
            e.Handled = true;
        }
    }

    private void Commit()
    {
        _dirty = false;
        _pointsVersion++;
        _onCommitCurve(_ac, _pts);
    }

    public void Redraw()
    {
        _canvas.Children.Clear();
        if (ActualWidth < 80 || ActualHeight < 60) return;

        float curLux = _currentLux;
        _lastDrawnLux = curLux;
        _lastDrawnLuxX = (!float.IsNaN(curLux) && curLux >= 0) ? ToX(Math.Min(curLux, CurveEdit.MaxLux)) : double.NaN;
        _lastDrawnPointsVersion = _pointsVersion;

        bool dark = ActualTheme != ElementTheme.Light;
        _container.Background = new SolidColorBrush(dark
            ? Windows.UI.Color.FromArgb(18, 255, 255, 255)
            : Windows.UI.Color.FromArgb(210, 255, 255, 255));
        _container.BorderBrush = new SolidColorBrush(dark
            ? Windows.UI.Color.FromArgb(30, 255, 255, 255)
            : Windows.UI.Color.FromArgb(28, 0, 0, 0));

        var plot = PlotRect();
        var gridBrush = new SolidColorBrush(dark
            ? Windows.UI.Color.FromArgb(35, 255, 255, 255)
            : Windows.UI.Color.FromArgb(26, 0, 0, 0));
        var labelBrush = new SolidColorBrush(dark
            ? Windows.UI.Color.FromArgb(185, 210, 210, 215)
            : Windows.UI.Color.FromArgb(190, 75, 75, 82));

        var activeColor = _ac
            ? (dark ? Windows.UI.Color.FromArgb(255, 96, 205, 255) : Windows.UI.Color.FromArgb(255, 0, 103, 192))
            : (dark ? Windows.UI.Color.FromArgb(255, 255, 152, 0) : Windows.UI.Color.FromArgb(255, 216, 110, 0));
        var ghostColor = _ac
            ? Windows.UI.Color.FromArgb(85, 230, 130, 0)
            : Windows.UI.Color.FromArgb(85, 40, 140, 230);

        foreach (int pct in Percents)
        {
            double y = ToY(pct);
            _canvas.Children.Add(new Line
            {
                X1 = plot.Left, Y1 = y, X2 = plot.Right, Y2 = y,
                Stroke = gridBrush, StrokeThickness = 1,
            });
            var lbl = new TextBlock { Text = $"{pct}%", FontSize = 11, Foreground = labelBrush };
            Canvas.SetLeft(lbl, 8);
            Canvas.SetTop(lbl, y - 8);
            _canvas.Children.Add(lbl);
        }

        foreach (float dec in Decades)
        {
            double x = ToX(dec);
            _canvas.Children.Add(new Line
            {
                X1 = x, Y1 = plot.Top, X2 = x, Y2 = plot.Bottom,
                Stroke = gridBrush, StrokeThickness = 1,
            });
            string txt = dec >= 1000 ? $"{dec / 1000:0}k lx" : $"{dec:0} lx";
            var lbl = new TextBlock { Text = txt, FontSize = 10.5, Foreground = labelBrush };
            Canvas.SetLeft(lbl, x - 12);
            Canvas.SetTop(lbl, plot.Bottom + 6);
            _canvas.Children.Add(lbl);
        }

        if (_config.BrightnessCapEnabled)
        {
            int cap = _ac ? _config.BrightnessCapAc : _config.BrightnessCapBattery;
            if (cap < 100)
            {
                double cy = ToY(cap);
                var capColor = dark
                    ? Windows.UI.Color.FromArgb(190, 255, 120, 120)
                    : Windows.UI.Color.FromArgb(200, 196, 43, 28);
                _canvas.Children.Add(new Line
                {
                    X1 = plot.Left, Y1 = cy, X2 = plot.Right, Y2 = cy,
                    Stroke = new SolidColorBrush(capColor),
                    StrokeThickness = 1.3,
                    StrokeDashArray = [4, 3],
                });

                var capLbl = new TextBlock
                {
                    Text = Loc.T("settings.bright.curve.cap", cap),
                    FontSize = 10.5,
                    Foreground = new SolidColorBrush(capColor),
                };
                Canvas.SetLeft(capLbl, plot.Right - 68);
                Canvas.SetTop(capLbl, Math.Max(plot.Top, cy - 16));
                _canvas.Children.Add(capLbl);
            }
        }

        var otherPts = CurveFor(_config, !_ac).Select(p => p.ToModel()).ToArray();
        _lastOtherPts = otherPts;
        if (_lastOtherPts.Length >= 2)
            DrawCurvePolyline(new BrightnessCurve([.. _lastOtherPts]), new SolidColorBrush(ghostColor), 1.5);

        if (_pts.Count >= 2)
            DrawCurvePolyline(new BrightnessCurve([.. _pts]), new SolidColorBrush(activeColor), 2.4);

        if (!float.IsNaN(curLux) && curLux >= 0)
        {
            double lx = _lastDrawnLuxX;
            _canvas.Children.Add(new Line
            {
                X1 = lx, Y1 = plot.Top, X2 = lx, Y2 = plot.Bottom,
                Stroke = new SolidColorBrush(dark
                    ? Windows.UI.Color.FromArgb(180, 52, 199, 89)
                    : Windows.UI.Color.FromArgb(200, 15, 123, 15)),
                StrokeThickness = 1.5,
                StrokeDashArray = [3, 2],
            });
        }

        var activeBrush = new SolidColorBrush(activeColor);
        var ringBrush = new SolidColorBrush(dark ? Colors.White : Colors.White);
        for (int i = 0; i < _pts.Count; i++)
        {
            double px = ToX(_pts[i].Lux);
            double py = ToY(_pts[i].Percent);
            bool sel = i == _selectedIdx || i == _dragIdx;
            double r = sel ? 6.5 : 5.2;
            var dot = new Ellipse
            {
                Width = r * 2,
                Height = r * 2,
                Fill = activeBrush,
                Stroke = ringBrush,
                StrokeThickness = sel ? 2.2 : 1.5,
            };
            Canvas.SetLeft(dot, px - r);
            Canvas.SetTop(dot, py - r);
            _canvas.Children.Add(dot);
        }
    }

    private void DrawCurvePolyline(BrightnessCurve curve, Brush stroke, double thickness)
    {
        var poly = new Polyline { Stroke = stroke, StrokeThickness = thickness };
        var plot = PlotRect();
        for (int i = 0; i <= Samples; i++)
        {
            double x = plot.Left + (plot.Width * i / Samples);
            float lux = LuxAt(x);
            int pct = curve.Predict(lux);
            poly.Points.Add(new Windows.Foundation.Point(x, ToY(pct)));
        }
        _canvas.Children.Add(poly);
    }
}

using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace XiControl.WinUI.Views.Osd;

/// <summary>
/// Custom crisp pure-white monochrome vector glyphs for the centered dark translucent OSD HUD,
/// modeled directly on classic OEM/macOS status overlays (padlock with letter/digit, bold mic,
/// 5-ray keyboard backlight).
/// </summary>
public static class OsdGlyphs
{
    private static readonly SolidColorBrush WhiteBrush = new(Colors.White);

    public enum CustomGlyph
    {
        None,
        CapsLockOn,
        CapsLockOff,
        NumLockOn,
        NumLockOff,
        ScrollLockOn,
        ScrollLockOff,
        FnLockOn,
        FnLockOff,
        WinKeyLockOn,
        WinKeyLockOff,
        MicOn,
        MicOff,
        KeyboardBacklight,
    }

    public static UIElement? Create(CustomGlyph glyph, double size = 80)
    {
        return glyph switch
        {
            CustomGlyph.CapsLockOn => BuildPadlock("A", locked: true, size),
            CustomGlyph.CapsLockOff => BuildPadlock("A", locked: false, size),
            CustomGlyph.NumLockOn => BuildPadlock("1", locked: true, size),
            CustomGlyph.NumLockOff => BuildPadlock("1", locked: false, size),
            CustomGlyph.ScrollLockOn => BuildPadlock("S", locked: true, size),
            CustomGlyph.ScrollLockOff => BuildPadlock("S", locked: false, size),
            CustomGlyph.FnLockOn => BuildPadlock("Fn", locked: true, size, compactText: true),
            CustomGlyph.FnLockOff => BuildPadlock("Fn", locked: false, size, compactText: true),
            CustomGlyph.WinKeyLockOn => BuildWinPadlock(locked: true, size),
            CustomGlyph.WinKeyLockOff => BuildWinPadlock(locked: false, size),
            CustomGlyph.MicOn => BuildMicrophone(muted: false, size),
            CustomGlyph.MicOff => BuildMicrophone(muted: true, size),
            CustomGlyph.KeyboardBacklight => BuildKeyboardBacklight(size),
            _ => null,
        };
    }

    /// <summary>
    /// Rounded padlock on an 80×80 design canvas:
    /// - Locked: full closed U-shackle meeting the top of the body.
    /// - Unlocked: shackle lifts/opens on the right side.
    /// </summary>
    private static UIElement BuildPadlock(string centerLabel, bool locked, double size, bool compactText = false)
    {
        var canvas = new Canvas { Width = 80, Height = 80 };

        // Shackle path
        var shackleFig = new PathFigure
        {
            StartPoint = new Point(26, 36),
            IsClosed = false,
            IsFilled = false,
        };
        shackleFig.Segments.Add(new LineSegment { Point = new Point(26, 25) });
        shackleFig.Segments.Add(new ArcSegment
        {
            Point = new Point(54, 25),
            Size = new Size(14, 14),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = true,
        });
        if (locked)
        {
            shackleFig.Segments.Add(new LineSegment { Point = new Point(54, 36) });
        }
        else
        {
            // Slightly stop short to leave a crisp open gap on the right side
            shackleFig.Segments.Add(new LineSegment { Point = new Point(54, 28) });
        }

        var shackleGeo = new PathGeometry();
        shackleGeo.Figures.Add(shackleFig);
        canvas.Children.Add(new Path
        {
            Data = shackleGeo,
            Stroke = WhiteBrush,
            StrokeThickness = 5.5,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
        });

        // Rounded rectangle body
        var body = new Rectangle
        {
            Width = 48,
            Height = 34,
            RadiusX = 5,
            RadiusY = 5,
            Stroke = WhiteBrush,
            StrokeThickness = 5.2,
            Fill = new SolidColorBrush(Colors.Transparent),
        };
        Canvas.SetLeft(body, 16);
        Canvas.SetTop(body, 36);
        canvas.Children.Add(body);

        // Bold centered letter/digit
        var label = new TextBlock
        {
            Text = centerLabel,
            Foreground = WhiteBrush,
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            FontSize = compactText ? 16 : 20,
            FontWeight = FontWeights.Bold,
            Width = 48,
            Height = 34,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0, compactText ? 6 : 3, 0, 0),
        };
        Canvas.SetLeft(label, 16);
        Canvas.SetTop(label, 36);
        canvas.Children.Add(label);

        return WrapViewbox(canvas, size);
    }

    private static UIElement BuildWinPadlock(bool locked, double size)
    {
        var canvas = new Canvas { Width = 80, Height = 80 };

        var shackleFig = new PathFigure { StartPoint = new Point(26, 36), IsClosed = false, IsFilled = false };
        shackleFig.Segments.Add(new LineSegment { Point = new Point(26, 25) });
        shackleFig.Segments.Add(new ArcSegment
        {
            Point = new Point(54, 25),
            Size = new Size(14, 14),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = true,
        });
        shackleFig.Segments.Add(new LineSegment { Point = new Point(54, locked ? 36 : 28) });
        var shackleGeo = new PathGeometry();
        shackleGeo.Figures.Add(shackleFig);
        canvas.Children.Add(new Path
        {
            Data = shackleGeo,
            Stroke = WhiteBrush,
            StrokeThickness = 5.5,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        });

        var body = new Rectangle
        {
            Width = 48,
            Height = 34,
            RadiusX = 5,
            RadiusY = 5,
            Stroke = WhiteBrush,
            StrokeThickness = 5.2,
            Fill = new SolidColorBrush(Colors.Transparent),
        };
        Canvas.SetLeft(body, 16);
        Canvas.SetTop(body, 36);
        canvas.Children.Add(body);

        // Crisp 2x2 grid inside lock body
        foreach (var (lx, ly) in new[] { (32, 46), (41, 46), (32, 55), (41, 55) })
        {
            var sq = new Rectangle { Width = 7, Height = 7, RadiusX = 1.2, RadiusY = 1.2, Fill = WhiteBrush };
            Canvas.SetLeft(sq, lx);
            Canvas.SetTop(sq, ly);
            canvas.Children.Add(sq);
        }

        return WrapViewbox(canvas, size);
    }

    /// <summary>
    /// Classic capsule microphone on U-cradle and stand (80×80 design canvas), matching screenshots #3 &amp; #5.
    /// When muted, adds a crisp pure-white diagonal slash.
    /// </summary>
    private static UIElement BuildMicrophone(bool muted, double size)
    {
        var canvas = new Canvas { Width = 80, Height = 80 };

        // Upper capsule half (outlined) + lower capsule half (solid filled)
        var capOutline = new Rectangle
        {
            Width = 22,
            Height = 40,
            RadiusX = 11,
            RadiusY = 11,
            Stroke = WhiteBrush,
            StrokeThickness = 4.6,
            Fill = new SolidColorBrush(Colors.Transparent),
        };
        Canvas.SetLeft(capOutline, 29);
        Canvas.SetTop(capOutline, 10);
        canvas.Children.Add(capOutline);

        // Filled lower half of capsule
        var lowerFillFig = new PathFigure { StartPoint = new Point(29, 29), IsClosed = true, IsFilled = true };
        lowerFillFig.Segments.Add(new LineSegment { Point = new Point(51, 29) });
        lowerFillFig.Segments.Add(new LineSegment { Point = new Point(51, 39) });
        lowerFillFig.Segments.Add(new ArcSegment
        {
            Point = new Point(29, 39),
            Size = new Size(11, 11),
            SweepDirection = SweepDirection.Clockwise,
        });
        var lowerGeo = new PathGeometry();
        lowerGeo.Figures.Add(lowerFillFig);
        canvas.Children.Add(new Path { Data = lowerGeo, Fill = WhiteBrush });

        // U-cradle around capsule
        var cradleFig = new PathFigure { StartPoint = new Point(21, 32), IsClosed = false, IsFilled = false };
        cradleFig.Segments.Add(new LineSegment { Point = new Point(21, 38) });
        cradleFig.Segments.Add(new ArcSegment
        {
            Point = new Point(59, 38),
            Size = new Size(19, 19),
            SweepDirection = SweepDirection.Counterclockwise,
        });
        cradleFig.Segments.Add(new LineSegment { Point = new Point(59, 32) });
        var cradleGeo = new PathGeometry();
        cradleGeo.Figures.Add(cradleFig);
        canvas.Children.Add(new Path
        {
            Data = cradleGeo,
            Stroke = WhiteBrush,
            StrokeThickness = 4.8,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        });

        // Vertical stem
        canvas.Children.Add(new Line
        {
            X1 = 40,
            Y1 = 57,
            X2 = 40,
            Y2 = 68,
            Stroke = WhiteBrush,
            StrokeThickness = 4.8,
        });

        // Horizontal base
        canvas.Children.Add(new Line
        {
            X1 = 27,
            Y1 = 68,
            X2 = 53,
            Y2 = 68,
            Stroke = WhiteBrush,
            StrokeThickness = 5.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        });

        if (muted)
        {
            canvas.Children.Add(new Line
            {
                X1 = 16,
                Y1 = 14,
                X2 = 64,
                Y2 = 62,
                Stroke = WhiteBrush,
                StrokeThickness = 5.2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
            });
        }

        return WrapViewbox(canvas, size);
    }

    /// <summary>
    /// 5 thick rounded-cap radiating rays above a bold horizontal pill bar (80×80 design canvas),
    /// matching screenshots #4, #6, #7, #8.
    /// </summary>
    private static UIElement BuildKeyboardBacklight(double size)
    {
        var canvas = new Canvas { Width = 80, Height = 80 };

        // Base horizontal pill bar
        var bar = new Rectangle
        {
            Width = 34,
            Height = 9.5,
            RadiusX = 4.75,
            RadiusY = 4.75,
            Fill = WhiteBrush,
        };
        Canvas.SetLeft(bar, 23);
        Canvas.SetTop(bar, 48);
        canvas.Children.Add(bar);

        // 5 radiating rays (center, ±30°, ±60°)
        double cx = 40;
        double cy = 50;
        double rInner = 19;
        double rOuter = 31;
        foreach (double deg in new[] { -150, -120, -90, -60, -30 })
        {
            double rad = deg * Math.PI / 180.0;
            canvas.Children.Add(new Line
            {
                X1 = cx + Math.Cos(rad) * rInner,
                Y1 = cy + Math.Sin(rad) * rInner,
                X2 = cx + Math.Cos(rad) * rOuter,
                Y2 = cy + Math.Sin(rad) * rOuter,
                Stroke = WhiteBrush,
                StrokeThickness = 5.2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
            });
        }

        return WrapViewbox(canvas, size);
    }

    private static Viewbox WrapViewbox(Canvas canvas, double size) => new()
    {
        Width = size,
        Height = size,
        Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Child = canvas,
    };
}

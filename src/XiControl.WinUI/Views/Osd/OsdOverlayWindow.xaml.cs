using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;
using XiControl.Extensions;
using XiControl.Ui;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Osd;

/// <summary>
/// Unified Quick-Settings-glass monochrome OSD window:
/// - Edge positions (Top / Bottom): compact 52 DIP horizontal pill (CornerRadius=12), snug to concise text;
///   238 × 52 DIP circle-thumb slider for Keyboard Backlight.
/// - Center position: clean 152 × 152 DIP square (CornerRadius=18), 42 px Segoe Fluent icon,
///   single concise label, thick rounded filled bar for sliders, crisp fade + 95%→100% scale pop.
/// </summary>
public sealed partial class OsdOverlayWindow : Window
{
    private const double BacklightTrackWidthDip = 124;

    private static readonly SolidColorBrush TransparentBrush = new(Microsoft.UI.Colors.Transparent);
    private static readonly SolidColorBrush AmberBrush = new(Color.FromArgb(255, 240, 166, 48));
    private static readonly SolidColorBrush RedBrush = new(Color.FromArgb(255, 236, 92, 92));

    private readonly DeviceStateStore _store;
    private readonly UiPreferencesService _uiPrefs;
    private readonly AppWindow _appWindow;
    private readonly FluentAcrylicController _acrylic;
    private readonly HwndSlideAnimator _animator;
    private readonly DispatcherTimer _hideTimer = new();

    private SolidColorBrush _primaryBrush = new(Color.FromArgb(255, 245, 245, 247));
    private SolidColorBrush _mutedBrush = new(Color.FromArgb(148, 224, 226, 234));
    private SolidColorBrush _accentBrush = new(Color.FromArgb(255, 96, 205, 255));

    private string? _appliedThemeKey;
    private int _appliedDurationMs = -1;
    private int _appliedTransparency = -1;
    private double _activeScale = 1.0;
    private double _appliedBorderDip = -1;

    private OsdTone _activeTone = OsdTone.Primary;
    private FluentRegularIcon? _activeCustomSvg;
    private bool _isDark = true;
    private bool _isShowing;
    private bool _isRetracting;
    private bool _allowClose;
    private int _animSeq;
    private Storyboard? _scaleStoryboard;

    private OsdPosition _lastPos = OsdPosition.Bottom;
    private int _lastExitX;
    private int _lastExitY;
    private int _lastWidthPx;
    private int _lastHeightPx;
    private nint _lastMonitor;
    private bool _lastBehindTaskbar;

    public bool IsShowing => _isShowing;
    public OsdPosition CurrentAnchorPosition => _lastPos;

    public OsdOverlayWindow(DeviceStateStore store, UiPreferencesService uiPrefs)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _uiPrefs = uiPrefs ?? throw new ArgumentNullException(nameof(uiPrefs));
        InitializeComponent();

        _appWindow = WindowInterop.GetAppWindow(this);
        WindowInterop.MakeBorderlessFlyout(this, noActivate: true, hideDwmBorder: true, clickThrough: true);
        _animator = new HwndSlideAnimator(this, CardBorder, SyncCardBoundsPx);

        _isDark = ThemeService.ResolveFlyoutIsDark(_store.Current.Config.FlyoutTheme);
        // Exact Quick Settings / Notification Center DesktopAcrylic glass recipe
        _acrylic = new FluentAcrylicController(this, _isDark, isOsd: false);
        SliderTrackHost.Width = BacklightTrackWidthDip;
        SquareBarTrack.Width = OsdPresentation.SquareBarWidthDip;
        ApplySettings();

        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            BeginRetractOut();
        };

        _appWindow.Closing += (_, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            StopScaleStoryboard();
            _animator.Stop();
            _isShowing = false;
            _isRetracting = false;
            _appWindow.Hide();
        };
    }

    public void ApplySettings()
    {
        var cfg = _store.Current.Config;
        int durationMs = Math.Max(700, cfg.OsdDurationMs);
        if (durationMs != _appliedDurationMs)
        {
            _appliedDurationMs = durationMs;
            _hideTimer.Interval = TimeSpan.FromMilliseconds(durationMs);
        }
        if (cfg.OsdTransparencyPercent != _appliedTransparency)
        {
            _appliedTransparency = cfg.OsdTransparencyPercent;
            _acrylic.SetOpacityScale(OsdOpacity.Base(cfg.OsdTransparencyPercent));
        }
        ApplyTheme();
    }

    public void ApplyTheme()
    {
        bool nextDark = ThemeService.ResolveFlyoutIsDark(_store.Current.Config.FlyoutTheme);
        var winAccent = ThemeService.GetWindowsAccentColor(nextDark);
        string key = $"{nextDark}|{winAccent.A},{winAccent.R},{winAccent.G},{winAccent.B}";
        if (key == _appliedThemeKey)
            return;

        _appliedThemeKey = key;
        _isDark = nextDark;
        _acrylic.SetTheme(_isDark);
        ThemeService.ApplyToWindow(this, CardBorder, _appWindow, _isDark);

        // Zero extra opaque tint stacked over Quick Settings acrylic — clean 1 px top-lit edge only
        CardBorder.Background = TransparentBrush;
        CardBorder.BorderBrush = MakeElevationStroke(_isDark);

        _primaryBrush = new SolidColorBrush(_isDark
            ? Color.FromArgb(255, 245, 245, 247)
            : Color.FromArgb(255, 24, 24, 26));
        _mutedBrush = new SolidColorBrush(_isDark
            ? Color.FromArgb(148, 224, 226, 234)
            : Color.FromArgb(148, 56, 58, 66));
        _accentBrush = new SolidColorBrush(winAccent);

        LabelText.Foreground = _primaryBrush;
        SliderValueText.Foreground = _primaryBrush;
        SliderMessageText.Foreground = _primaryBrush;
        SquareLabel.Foreground = _primaryBrush;
        VertLabel.Foreground = _primaryBrush;

        var trackBg = new SolidColorBrush(_isDark ? Color.FromArgb(64, 255, 255, 255) : Color.FromArgb(46, 0, 0, 0));
        var thumbFill = new SolidColorBrush(_isDark ? Color.FromArgb(255, 69, 69, 72) : Color.FromArgb(255, 255, 255, 255));
        var thumbStroke = new SolidColorBrush(_isDark ? Color.FromArgb(72, 255, 255, 255) : Color.FromArgb(36, 0, 0, 0));

        SliderTrackBg.Background = trackBg;
        SliderThumbCap.Fill = thumbFill;
        SliderThumbCap.Stroke = thumbStroke;
        SquareBarTrack.Background = trackBg;

        RefreshToneBrushes();
    }

    internal static LinearGradientBrush MakeElevationStroke(bool isDark)
    {
        var b = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
        if (isDark)
        {
            b.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Color.FromArgb(48, 255, 255, 255) });
            b.GradientStops.Add(new GradientStop { Offset = 0.25, Color = Color.FromArgb(24, 255, 255, 255) });
            b.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Color.FromArgb(18, 255, 255, 255) });
        }
        else
        {
            b.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Color.FromArgb(20, 0, 0, 0) });
            b.GradientStops.Add(new GradientStop { Offset = 0.9, Color = Color.FromArgb(20, 0, 0, 0) });
            b.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Color.FromArgb(38, 0, 0, 0) });
        }
        return b;
    }

    public void Flash(OsdKind kind, string title, string? subtitle = null, ChargeBadge badge = ChargeBadge.None)
    {
        var spec = OsdPresentation.Describe(kind, subtitle);
        string label = OsdPresentation.FormatConciseLabel(kind, title, subtitle, badge);
        FlashInternal(spec, label, subtitle);
    }

    public void FlashSpecial(OsdSpecialKind special, string title, string? subtitle = null)
    {
        var spec = OsdPresentation.DescribeSpecial(special);
        string label = string.IsNullOrWhiteSpace(subtitle) ? title.Trim() : $"{title.Trim()} {subtitle.Trim()}";
        FlashInternal(spec, label, subtitle);
    }

    public void DismissImmediate()
    {
        if (!_isShowing) return;
        _hideTimer.Stop();
        ++_animSeq;
        StopScaleStoryboard();
        CardScale.ScaleX = 1.0;
        CardScale.ScaleY = 1.0;
        _animator.Stop();
        _isShowing = false;
        _isRetracting = false;
        _appWindow.Hide();
    }

    private void FlashInternal(OsdVisualSpec spec, string conciseLabel, string? subtitle)
    {
        ++_animSeq;

        OsdPosition targetPos = _store.Current.Config.OsdPosition;
        OsdFamily family = OsdPresentation.ResolveFamily(spec, targetPos);
        // Keep ALL backlight states (Off / Low / High / Auto / Eco) inside the exact same pill slot
        // so the icon's shared base bar & dome never shift by even a single pixel.
        if (spec.IsBacklightGroup && family == OsdFamily.HorizontalPill)
            family = OsdFamily.HorizontalSlider;
        _activeTone = spec.Tone;
        _activeCustomSvg = spec.CustomSvgIcon;
        bool hasSvg = spec.CustomSvgIcon.HasValue;

        var b = WindowInterop.GetOsdMonitorBounds(_uiPrefs.OsdMonitorMode);
        _activeScale = b.Scale;
        double bDip = DisplayGeometry.BorderThicknessDipForScale(b.Scale);
        if (Math.Abs(bDip - _appliedBorderDip) > 0.0001)
        {
            _appliedBorderDip = bDip;
            CardBorder.BorderThickness = new Thickness(bDip);
        }

        CardBorder.Width = double.NaN;
        CardBorder.Height = double.NaN;

        HorizontalLayout.Visibility = Visibility.Collapsed;
        SliderLayout.Visibility = Visibility.Collapsed;
        CenterSquareLayout.Visibility = Visibility.Collapsed;
        VerticalLayout.Visibility = Visibility.Collapsed;

        double widthDip, heightDip;

        switch (family)
        {
            case OsdFamily.HorizontalSlider:
            {
                SliderLayout.Visibility = Visibility.Visible;
                CardBorder.CornerRadius = new CornerRadius(8);
                CardBorder.Padding = new Thickness(16, 0, 16, 0);

                SliderGlyph.Glyph = spec.Glyph;
                SliderGlyph.Visibility = hasSvg ? Visibility.Collapsed : Visibility.Visible;
                SliderSvgHost.Visibility = hasSvg ? Visibility.Visible : Visibility.Collapsed;
                if (spec.IsSlider)
                {
                    SliderTrackHost.Visibility = Visibility.Visible;
                    SliderValueText.Visibility = Visibility.Visible;
                    SliderMessageText.Visibility = Visibility.Collapsed;

                    int pct = Math.Clamp(spec.SliderPercent ?? 0, 0, 100);
                    SliderValueText.Text = spec.SliderText ?? pct.ToString();
                    double travel = BacklightTrackWidthDip - OsdPresentation.PillThumbSizeDip;
                    double thumbX = travel * (pct / 100.0);
                    SliderTrackThumb.Margin = new Thickness(thumbX, 0, 0, 0);
                    SliderTrackFill.Width = (OsdPresentation.PillThumbSizeDip * 0.5) + thumbX;
                }
                else
                {
                    SliderTrackHost.Visibility = Visibility.Collapsed;
                    SliderValueText.Visibility = Visibility.Collapsed;
                    SliderMessageText.Text = conciseLabel;
                    SliderMessageText.Visibility = Visibility.Visible;
                }

                widthDip = OsdPresentation.SliderPillWidthDip;
                heightDip = OsdPresentation.PillHeightDip;
                break;
            }
            case OsdFamily.CenterSquare:
            {
                CenterSquareLayout.Visibility = Visibility.Visible;
                CardBorder.CornerRadius = new CornerRadius(8);
                CardBorder.Padding = new Thickness(14, 16, 14, 14);

                SquareGlyph.Glyph = spec.Glyph;
                SquareGlyph.Visibility = hasSvg ? Visibility.Collapsed : Visibility.Visible;
                SquareSvgHost.Visibility = hasSvg ? Visibility.Visible : Visibility.Collapsed;
                if (spec.IsSlider)
                {
                    int pct = Math.Clamp(spec.SliderPercent ?? 0, 0, 100);
                    SquareGlyph.FontSize = 38;
                    SquareLabel.Text = spec.SliderText ?? $"{pct}%";
                    SquareBarTrack.Visibility = Visibility.Visible;
                    SquareBarFill.Width = Math.Clamp(pct / 100.0, 0.0, 1.0) * OsdPresentation.SquareBarWidthDip;
                }
                else
                {
                    SquareGlyph.FontSize = 42;
                    SquareLabel.Text = conciseLabel;
                    // Reserve the bar slot for Auto/Eco inside the backlight family so the icon stays 0.00 px locked
                    if (spec.IsBacklightGroup)
                    {
                        SquareBarTrack.Visibility = Visibility.Visible;
                        SquareBarTrack.Opacity = 0.0;
                    }
                    else
                    {
                        SquareBarTrack.Visibility = Visibility.Collapsed;
                        SquareBarTrack.Opacity = 1.0;
                    }
                }
                if (spec.IsSlider)
                    SquareBarTrack.Opacity = 1.0;

                widthDip = OsdPresentation.SquareSizeDip;
                heightDip = OsdPresentation.SquareSizeDip;
                break;
            }
            case OsdFamily.SidePill:
            {
                VerticalLayout.Visibility = Visibility.Visible;
                CardBorder.CornerRadius = new CornerRadius(8);
                CardBorder.Padding = new Thickness(12, 12, 12, 12);

                VertGlyphIcon.Glyph = spec.Glyph;
                VertGlyphIcon.Visibility = hasSvg ? Visibility.Collapsed : Visibility.Visible;
                VertSvgHost.Visibility = hasSvg ? Visibility.Visible : Visibility.Collapsed;
                VertLabel.Text = conciseLabel;
                CardBorder.Measure(new Windows.Foundation.Size(132, 120));
                widthDip = Math.Clamp(Math.Ceiling(Math.Max(CardBorder.DesiredSize.Width, 68) + 8), 80, 128);
                heightDip = Math.Clamp(Math.Ceiling(CardBorder.DesiredSize.Height + 4), 76, 112);
                break;
            }
            default:
            {
                HorizontalLayout.Visibility = Visibility.Visible;
                CardBorder.CornerRadius = new CornerRadius(8);
                CardBorder.Padding = new Thickness(18, 0, 18, 0);

                GlyphIcon.Glyph = spec.Glyph;
                GlyphIcon.Visibility = hasSvg ? Visibility.Collapsed : Visibility.Visible;
                GlyphSvgHost.Visibility = hasSvg ? Visibility.Visible : Visibility.Collapsed;
                LabelText.Text = conciseLabel;

                heightDip = OsdPresentation.PillHeightDip;
                CardBorder.Measure(new Windows.Foundation.Size(double.PositiveInfinity, heightDip));
                double measuredW = CardBorder.DesiredSize.Width;
                double estW = 36 + 18 + 10 + MeasureStringDip(conciseLabel);
                widthDip = Math.Clamp(Math.Ceiling(Math.Max(measuredW, estW) + 6),
                    OsdPresentation.PillMinWidthDip, OsdPresentation.PillMaxWidthDip);
                break;
            }
        }

        RefreshToneBrushes();

        int wPx = (int)Math.Round(widthDip * b.Scale);
        int hPx = (int)Math.Round(heightDip * b.Scale);
        int marginPx = (int)Math.Round(OsdPresentation.EdgeMarginDip * b.Scale);

        System.Drawing.Point pt = family == OsdFamily.CenterSquare
            ? new System.Drawing.Point(
                b.WorkArea.Left + (b.WorkArea.Width - wPx) / 2,
                b.WorkArea.Top + (int)((b.WorkArea.Height - hPx) * 0.56))
            : OsdPlacement.Locate(b.WorkArea, new System.Drawing.Size(wPx, hPx), targetPos, marginPx);

        var (enterX, enterY, exitX, exitY, enterAlpha, behindTaskbar) = ComputeMotionEndpoints(b, pt.X, pt.Y, wPx, hPx, targetPos);

        bool wasSameCenter = _isShowing && !_isRetracting && _lastPos == OsdPosition.Center && targetPos == OsdPosition.Center
            && _lastWidthPx == wPx && _lastHeightPx == hPx;

        _lastPos = targetPos;
        _lastExitX = exitX;
        _lastExitY = exitY;
        _lastWidthPx = wPx;
        _lastHeightPx = hPx;
        _lastMonitor = b.MonitorHandle;
        _lastBehindTaskbar = behindTaskbar;

        if (!_isShowing)
        {
            _isShowing = true;
            _isRetracting = false;
            _animator.SetPositionAndSize(enterX, enterY, wPx, hPx, behindTaskbar, b.MonitorHandle, enterAlpha);
            _appWindow.Show(activateWindow: false);
            if (targetPos == OsdPosition.Center)
                AnimateScale(OsdPresentation.PopFromScale, 1.0, OsdPresentation.EnterPopMs, easeOut: true);
            else
                ResetScale();

            _animator.Animate(enterX, pt.X, enterY, pt.Y, enterAlpha, 255, wPx, hPx,
                durationMs: targetPos == OsdPosition.Center ? OsdPresentation.EnterPopMs : OsdPresentation.EnterSlideMs,
                easeOut: true,
                behindTaskbar: behindTaskbar,
                hMon: b.MonitorHandle);
        }
        else if (_isRetracting)
        {
            _isRetracting = false;
            if (targetPos == OsdPosition.Center)
                AnimateScale(CardScale.ScaleX, 1.0, OsdPresentation.InterruptEnterMs, easeOut: true);
            else
                ResetScale();

            _animator.Animate(enterX, pt.X, enterY, pt.Y, enterAlpha, 255, wPx, hPx,
                durationMs: OsdPresentation.InterruptEnterMs,
                easeOut: true,
                continueFromCurrent: true,
                behindTaskbar: behindTaskbar,
                hMon: b.MonitorHandle);
        }
        else if (wasSameCenter)
        {
            _animator.SetPositionAndSize(pt.X, pt.Y, wPx, hPx, behindTaskbar, b.MonitorHandle, 255);
        }
        else
        {
            ResetScale();
            _animator.SmoothTransitionTo(pt.X, pt.Y, wPx, hPx, durationMs: OsdPresentation.MorphMs, behindTaskbar: behindTaskbar, hMon: b.MonitorHandle);
        }

        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void RefreshToneBrushes()
    {
        Brush iconBrush = _activeTone switch
        {
            OsdTone.Red => RedBrush,
            OsdTone.Amber => AmberBrush,
            OsdTone.Muted => _mutedBrush,
            _ => _primaryBrush,
        };

        GlyphIcon.Foreground = iconBrush;
        VertGlyphIcon.Foreground = iconBrush;
        SquareGlyph.Foreground = iconBrush;
        SliderGlyph.Foreground = _activeTone == OsdTone.Muted ? _mutedBrush : _primaryBrush;

        if (_activeCustomSvg is FluentRegularIcon svgIcon)
        {
            GlyphSvgHost.Child = CreateLockedSvgIcon(svgIcon, 22, iconBrush);
            SliderSvgHost.Child = CreateLockedSvgIcon(svgIcon, 20, iconBrush);
            SquareSvgHost.Child = CreateLockedSvgIcon(svgIcon, 52, iconBrush);
            VertSvgHost.Child = CreateLockedSvgIcon(svgIcon, 24, iconBrush);
        }

        // Subtle muted label when state is OFF
        Brush textBrush = _activeTone == OsdTone.Muted ? _mutedBrush : _primaryBrush;
        LabelText.Foreground = textBrush;
        SliderMessageText.Foreground = textBrush;
        SquareLabel.Foreground = textBrush;
        VertLabel.Foreground = textBrush;

        Brush sliderFill = _activeTone == OsdTone.Muted ? _mutedBrush : _accentBrush;
        SliderTrackFill.Background = sliderFill;
        SliderThumbDot.Fill = sliderFill;
        SquareBarFill.Background = sliderFill;
    }

    /// <summary>
    /// Renders a 20×20 SVG icon using WinUI's proven <see cref="PathIcon"/> with microscopic corner anchors
    /// locking its bounds strictly to (0,0)–(20,20) so Off / Low / High / Auto never shift or rescale.
    /// </summary>
    private static UIElement CreateLockedSvgIcon(FluentRegularIcon icon, double size, Brush brush)
    {
        string? pathData = FluentIcons.GetRegularPathData(icon);
        if (string.IsNullOrEmpty(pathData))
            return FluentIcons.CreateRegularIcon(icon, size, brush);

        try
        {
            string lockedPath = pathData + " M 0 0 H 0.001 V 0.001 H 0 Z M 19.999 19.999 H 20 V 20 H 19.999 Z";
            var geometry = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), lockedPath);
            if (Math.Abs(size - 20.0) > 0.01)
            {
                double scale = size / 20.0;
                geometry.Transform = new ScaleTransform { ScaleX = scale, ScaleY = scale };
            }
            return new PathIcon
            {
                Data = geometry,
                Foreground = brush,
                Width = size,
                Height = size,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        catch
        {
            return FluentIcons.CreateRegularIcon(icon, size, brush);
        }
    }

    private void AnimateScale(double from, double to, int durationMs, bool easeOut)
    {
        StopScaleStoryboard();
        CardScale.ScaleX = from;
        CardScale.ScaleY = from;
        EasingFunctionBase ease = new CubicEase { EasingMode = easeOut ? EasingMode.EaseOut : EasingMode.EaseIn };
        var dur = new Duration(TimeSpan.FromMilliseconds(durationMs));

        var ax = new DoubleAnimation { From = from, To = to, Duration = dur, EasingFunction = ease };
        var ay = new DoubleAnimation { From = from, To = to, Duration = dur, EasingFunction = ease };
        Storyboard.SetTarget(ax, CardScale);
        Storyboard.SetTargetProperty(ax, "ScaleX");
        Storyboard.SetTarget(ay, CardScale);
        Storyboard.SetTargetProperty(ay, "ScaleY");

        var sb = new Storyboard();
        sb.Children.Add(ax);
        sb.Children.Add(ay);
        _scaleStoryboard = sb;
        sb.Begin();
    }

    private void StopScaleStoryboard()
    {
        try { _scaleStoryboard?.Stop(); } catch { /* ignore */ }
        _scaleStoryboard = null;
    }

    private void ResetScale()
    {
        StopScaleStoryboard();
        CardScale.ScaleX = 1.0;
        CardScale.ScaleY = 1.0;
    }

    private void SyncCardBoundsPx(int widthPx, int heightPx)
    {
        if (widthPx <= 0 || heightPx <= 0 || _allowClose) return;
        double scale = _activeScale > 0 ? _activeScale : WindowInterop.GetDpiScale(this);
        double wDip = widthPx / scale;
        double hDip = heightPx / scale;
        if (double.IsNaN(CardBorder.Width) || Math.Abs(CardBorder.Width - wDip) > 0.05)
            CardBorder.Width = wDip;
        if (double.IsNaN(CardBorder.Height) || Math.Abs(CardBorder.Height - hDip) > 0.05)
            CardBorder.Height = hDip;

        double bDip = DisplayGeometry.BorderThicknessDipForScale(scale);
        if (Math.Abs(bDip - _appliedBorderDip) > 0.0001)
        {
            _appliedBorderDip = bDip;
            CardBorder.BorderThickness = new Thickness(bDip);
        }
        CardBorder.UpdateLayout();
    }

    private static (int EnterX, int EnterY, int ExitX, int ExitY, byte EnterAlpha, bool BehindTaskbar) ComputeMotionEndpoints(
        WindowInterop.MonitorBounds b, int restX, int restY, int wPx, int hPx, OsdPosition pos) => pos switch
        {
            OsdPosition.TopLeft or OsdPosition.Top or OsdPosition.TopRight =>
                (restX, b.Monitor.Top - hPx + 1, restX, b.Monitor.Top - hPx - 4, 255, false),
            OsdPosition.Left =>
                (b.Monitor.Left - wPx + 1, restY, b.Monitor.Left - wPx - 4, restY, 255, false),
            OsdPosition.Right =>
                (b.Monitor.Right - 1, restY, b.Monitor.Right + 4, restY, 255, false),
            OsdPosition.Center =>
                (restX, restY, restX, restY, 0, false),
            _ => (restX, b.Monitor.Bottom - 1, restX, b.Monitor.Bottom + 4, 255, true),
        };

    private static double MeasureStringDip(string s)
    {
        double sum = 0;
        foreach (char c in s)
            sum += c > 0x2E00 ? 13.0 : 7.2;
        return sum;
    }

    private void BeginRetractOut()
    {
        if (!_isShowing) return;
        _isRetracting = true;
        int seq = ++_animSeq;

        bool isCenter = _lastPos == OsdPosition.Center;
        byte targetAlpha = isCenter ? (byte)0 : (byte)255;
        if (isCenter)
            AnimateScale(CardScale.ScaleX, OsdPresentation.PopExitScale, OsdPresentation.ExitPopMs, easeOut: false);

        _animator.Animate(
            _animator.CurrentX,
            _lastExitX,
            _animator.CurrentY,
            _lastExitY,
            _animator.CurrentAlpha,
            targetAlpha,
            _lastWidthPx,
            _lastHeightPx,
            durationMs: isCenter ? OsdPresentation.ExitPopMs : OsdPresentation.ExitSlideMs,
            easeOut: false,
            continueFromCurrent: true,
            behindTaskbar: _lastBehindTaskbar,
            hMon: _lastMonitor,
            onCompleted: () =>
            {
                if (seq != _animSeq) return;
                ResetScale();
                _isShowing = false;
                _isRetracting = false;
                _appWindow.Hide();
            });
    }

    public void CloseForShutdown()
    {
        _allowClose = true;
        _hideTimer.Stop();
        StopScaleStoryboard();
        _animator.Dispose();
        _acrylic.Dispose();
        Close();
    }
}

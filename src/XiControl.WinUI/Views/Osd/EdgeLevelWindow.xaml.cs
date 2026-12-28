using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;
using XiControl.Extensions;
using XiControl.Ui;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Osd;

/// <summary>
/// Brightness / Volume slider OSD sharing <see cref="OsdOverlayWindow"/>'s exact Quick Settings glass,
/// top-lit elevation stroke, and motion language:
/// - Top / Bottom positions: 238 × 52 DIP (CornerRadius=12) pill with Windows 11 circle-thumb slider
/// - Center position: 152 × 152 DIP (CornerRadius=18) square with thick rounded filled pill bar + scale pop
/// </summary>
public sealed partial class EdgeLevelWindow : Window
{
    private static readonly SolidColorBrush TransparentBrush = new(Microsoft.UI.Colors.Transparent);

    private readonly DeviceStateStore _store;
    private readonly UiPreferencesService _uiPrefs;
    private readonly AppWindow _appWindow;
    private readonly FluentAcrylicController _acrylic;
    private readonly HwndSlideAnimator _animator;
    private readonly DispatcherTimer _hideTimer = new();

    private EdgeLevel _kind;
    private int _currentLevel;
    private long _lastShowTick;
    private bool _isDark = true;
    private string? _appliedThemeKey;
    private int _appliedDurationMs = -1;
    private int _appliedTransparency = -1;
    private double _appliedBorderDip = -1;
    private bool _visible;
    private bool _retracting;
    private bool _allowClose;
    private int _animSeq;
    private Storyboard? _scaleStoryboard;

    private OsdPosition _lastAnchor = OsdPosition.Bottom;
    private int _lastX;
    private int _lastRestY;
    private int _lastExitY;
    private int _lastWidthPx;
    private int _lastHeightPx;
    private nint _lastMonitor;
    private bool _lastBehindTaskbar = true;

    public bool IsVisible => _visible;
    public OsdPosition CurrentAnchorPosition => _lastAnchor;

    public EdgeLevelWindow(DeviceStateStore store, UiPreferencesService uiPrefs)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _uiPrefs = uiPrefs ?? throw new ArgumentNullException(nameof(uiPrefs));
        InitializeComponent();

        _appWindow = WindowInterop.GetAppWindow(this);
        WindowInterop.MakeBorderlessFlyout(this, noActivate: true, hideDwmBorder: true, clickThrough: true);
        _animator = new HwndSlideAnimator(this, PillBorder);

        _isDark = ThemeService.ResolveFlyoutIsDark(_store.Current.Config.FlyoutTheme);
        // Exact Quick Settings / Notification Center DesktopAcrylic glass recipe
        _acrylic = new FluentAcrylicController(this, _isDark, isOsd: false);
        TrackHost.Width = OsdPresentation.PillTrackWidthDip;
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
            _visible = false;
            _retracting = false;
            _appWindow.Hide();
        };
    }

    public void ApplySettings()
    {
        var cfg = _store.Current.Config;
        int durationMs = Math.Max(900, cfg.OsdDurationMs);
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
        ThemeService.ApplyToWindow(this, PillBorder, _appWindow, _isDark);

        PillBorder.Background = TransparentBrush;
        PillBorder.BorderBrush = OsdOverlayWindow.MakeElevationStroke(_isDark);

        var pri = new SolidColorBrush(_isDark
            ? Color.FromArgb(255, 245, 245, 247)
            : Color.FromArgb(255, 24, 24, 26));
        LevelGlyph.Foreground = pri;
        LevelText.Foreground = pri;
        SquareGlyph.Foreground = pri;
        SquareValueText.Foreground = pri;

        var trackBg = new SolidColorBrush(_isDark ? Color.FromArgb(64, 255, 255, 255) : Color.FromArgb(46, 0, 0, 0));
        var accent = new SolidColorBrush(winAccent);
        var thumbFill = new SolidColorBrush(_isDark ? Color.FromArgb(255, 69, 69, 72) : Color.FromArgb(255, 255, 255, 255));
        var thumbStroke = new SolidColorBrush(_isDark ? Color.FromArgb(72, 255, 255, 255) : Color.FromArgb(36, 0, 0, 0));

        TrackBg.Background = trackBg;
        TrackFill.Background = accent;
        ThumbCap.Fill = thumbFill;
        ThumbCap.Stroke = thumbStroke;
        ThumbDot.Fill = accent;

        SquareBarTrack.Background = trackBg;
        SquareBarFill.Background = accent;
    }

    public void ShowLevel(EdgeLevel kind, int level)
    {
        ++_animSeq;
        _kind = kind;
        int clamped = Math.Clamp(level, 0, 100);
        _currentLevel = clamped;
        _lastShowTick = Environment.TickCount64;

        string glyph = kind == EdgeLevel.Brightness
            ? "\uE706"
            : clamped == 0 ? "\uE992"
            : clamped < 33 ? "\uE993"
            : clamped < 66 ? "\uE994"
            : "\uE995";

        var anchor = OsdManager.ResolveSliderAnchorPosition(_store.Current.Config.OsdPosition);
        bool isCenter = anchor == OsdPosition.Center;

        if (isCenter)
        {
            PillLayout.Visibility = Visibility.Collapsed;
            CenterSquareLayout.Visibility = Visibility.Visible;
            PillBorder.CornerRadius = new CornerRadius(8);
            PillBorder.Padding = new Thickness(14, 16, 14, 14);
            SquareGlyph.Glyph = glyph;
            SquareValueText.Text = $"{clamped}%";
        }
        else
        {
            CenterSquareLayout.Visibility = Visibility.Collapsed;
            PillLayout.Visibility = Visibility.Visible;
            PillBorder.CornerRadius = new CornerRadius(8);
            PillBorder.Padding = new Thickness(16, 0, 16, 0);
            LevelGlyph.Glyph = glyph;
            LevelText.Text = clamped.ToString();
        }
        UpdateTrackGeometry(clamped);

        var b = WindowInterop.GetOsdMonitorBounds(_uiPrefs.OsdMonitorMode);
        double bDip = DisplayGeometry.BorderThicknessDipForScale(b.Scale);
        if (Math.Abs(bDip - _appliedBorderDip) > 0.0001)
        {
            _appliedBorderDip = bDip;
            PillBorder.BorderThickness = new Thickness(bDip);
        }

        double wDip = isCenter ? OsdPresentation.SquareSizeDip : OsdPresentation.SliderPillWidthDip;
        double hDip = isCenter ? OsdPresentation.SquareSizeDip : OsdPresentation.PillHeightDip;
        int wPx = (int)Math.Round(wDip * b.Scale);
        int hPx = (int)Math.Round(hDip * b.Scale);
        int marginPx = (int)Math.Round(OsdPresentation.EdgeMarginDip * b.Scale);

        int x = b.WorkArea.Left + (b.WorkArea.Width - wPx) / 2;
        int restY, enterY, exitY;
        byte enterAlpha;
        bool behindTaskbar;

        if (anchor == OsdPosition.Top)
        {
            restY = b.WorkArea.Top + marginPx;
            enterY = b.Monitor.Top - hPx + 1;
            exitY = b.Monitor.Top - hPx - 4;
            enterAlpha = 255;
            behindTaskbar = false;
        }
        else if (isCenter)
        {
            restY = b.WorkArea.Top + (int)((b.WorkArea.Height - hPx) * 0.56);
            enterY = restY;
            exitY = restY;
            enterAlpha = 0;
            behindTaskbar = false;
        }
        else
        {
            restY = b.WorkArea.Bottom - hPx - marginPx;
            enterY = b.Monitor.Bottom - 1;
            exitY = b.Monitor.Bottom + 4;
            enterAlpha = 255;
            behindTaskbar = true;
        }

        bool movedTarget = _lastMonitor != b.MonitorHandle || _lastAnchor != anchor || _lastX != x || _lastRestY != restY || _lastWidthPx != wPx || _lastHeightPx != hPx;
        _lastAnchor = anchor;
        _lastX = x;
        _lastRestY = restY;
        _lastExitY = exitY;
        _lastWidthPx = wPx;
        _lastHeightPx = hPx;
        _lastMonitor = b.MonitorHandle;
        _lastBehindTaskbar = behindTaskbar;

        if (!_visible)
        {
            _visible = true;
            _retracting = false;
            PillBorder.Width = wDip;
            PillBorder.Height = hDip;
            _animator.SetPositionAndSize(x, enterY, wPx, hPx, behindTaskbar: behindTaskbar, hMon: b.MonitorHandle, alpha: enterAlpha);
            _appWindow.Show(activateWindow: false);
            if (isCenter)
                AnimateScale(OsdPresentation.PopFromScale, 1.0, OsdPresentation.EnterPopMs, easeOut: true);
            else
                ResetScale();

            _animator.Animate(x, x, enterY, restY, enterAlpha, 255, wPx, hPx,
                durationMs: isCenter ? OsdPresentation.EnterPopMs : OsdPresentation.EnterSlideMs,
                easeOut: true,
                behindTaskbar: behindTaskbar,
                hMon: b.MonitorHandle);
        }
        else if (_retracting)
        {
            _retracting = false;
            if (isCenter)
                AnimateScale(PillScale.ScaleX, 1.0, OsdPresentation.InterruptEnterMs, easeOut: true);
            else
                ResetScale();

            _animator.Animate(_animator.CurrentX, x, _animator.CurrentY, restY, _animator.CurrentAlpha, 255, wPx, hPx,
                durationMs: OsdPresentation.InterruptEnterMs,
                easeOut: true,
                continueFromCurrent: true,
                behindTaskbar: behindTaskbar,
                hMon: b.MonitorHandle);
        }
        else if (movedTarget)
        {
            PillBorder.Width = wDip;
            PillBorder.Height = hDip;
            ResetScale();
            _animator.SmoothTransitionTo(x, restY, wPx, hPx, durationMs: OsdPresentation.MorphMs, behindTaskbar: behindTaskbar, hMon: b.MonitorHandle);
        }

        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void UpdateTrackGeometry(int level)
    {
        double ratio = Math.Clamp(level / 100.0, 0.0, 1.0);
        double pillTravel = OsdPresentation.PillTrackWidthDip - OsdPresentation.PillThumbSizeDip;
        double pillThumbX = pillTravel * ratio;
        TrackThumb.Margin = new Thickness(pillThumbX, 0, 0, 0);
        TrackFill.Width = (OsdPresentation.PillThumbSizeDip * 0.5) + pillThumbX;
        SquareBarFill.Width = ratio * OsdPresentation.SquareBarWidthDip;
    }

    private void AnimateScale(double from, double to, int durationMs, bool easeOut)
    {
        StopScaleStoryboard();
        PillScale.ScaleX = from;
        PillScale.ScaleY = from;
        EasingFunctionBase ease = new CubicEase { EasingMode = easeOut ? EasingMode.EaseOut : EasingMode.EaseIn };
        var dur = new Duration(TimeSpan.FromMilliseconds(durationMs));

        var ax = new DoubleAnimation { From = from, To = to, Duration = dur, EasingFunction = ease };
        var ay = new DoubleAnimation { From = from, To = to, Duration = dur, EasingFunction = ease };
        Storyboard.SetTarget(ax, PillScale);
        Storyboard.SetTargetProperty(ax, "ScaleX");
        Storyboard.SetTarget(ay, PillScale);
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
        PillScale.ScaleX = 1.0;
        PillScale.ScaleY = 1.0;
    }

    private void BeginRetractOut()
    {
        if (!_visible) return;
        _retracting = true;
        int seq = ++_animSeq;

        bool isCenter = _lastAnchor == OsdPosition.Center;
        byte targetAlpha = isCenter ? (byte)0 : (byte)255;
        if (isCenter)
            AnimateScale(PillScale.ScaleX, OsdPresentation.PopExitScale, OsdPresentation.ExitPopMs, easeOut: false);

        _animator.Animate(
            _lastX,
            _lastX,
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
                _visible = false;
                _retracting = false;
                _appWindow.Hide();
            });
    }

    public void DismissImmediate()
    {
        if (!_visible) return;
        _hideTimer.Stop();
        ++_animSeq;
        ResetScale();
        _animator.Stop();
        _visible = false;
        _retracting = false;
        _appWindow.Hide();
    }

    public void Elsewhere(EdgeLevel kind, int level)
    {
        if (!_visible || _kind != kind) return;
        long elapsed = Environment.TickCount64 - _lastShowTick;
        if (elapsed < 350) return;
        if (level >= 0 && elapsed < 1400 && Math.Abs(level - _currentLevel) <= 2) return;

        DismissImmediate();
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

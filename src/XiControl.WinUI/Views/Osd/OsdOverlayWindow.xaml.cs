using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using XiControl.Extensions;
using XiControl.Ui;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Osd;

/// <summary>
/// Modern Windows 11 24H2 adaptive frosted-acrylic hardware OSD:
/// - Top / Bottom positions use sleek compact horizontal pills (48 DIPs tall)
/// - Side positions (Left / Right) use compact vertical bezel pills sliding in cleanly from the side edge
/// - Center position uses a balanced floating card with unified opacity fade + gentle vertical float
/// - Smoothly interpolates dimensions &amp; position when active state/text changes (e.g. Mic On ↔ Muted)
/// </summary>
public sealed partial class OsdOverlayWindow : Window
{
    private const double HorizontalPillHeightDip = 48;
    private const double CenterPillHeightDip = 52;
    private const int ModernEdgeMarginDip = 12;

    private readonly DeviceStateStore _store;
    private readonly AppWindow _appWindow;
    private readonly FluentAcrylicController _acrylic;
    private readonly HwndSlideAnimator _animator;
    private readonly DispatcherTimer _hideTimer = new();

    private static readonly SolidColorBrush SlowBadgeBg = new(Windows.UI.Color.FromArgb(50, 255, 149, 0));
    private static readonly SolidColorBrush SlowBadgeFg = new(Windows.UI.Color.FromArgb(255, 255, 170, 40));
    private static readonly SolidColorBrush NoPdBadgeBg = new(Windows.UI.Color.FromArgb(40, 150, 150, 160));
    private static readonly SolidColorBrush GreenBrush = new(Windows.UI.Color.FromArgb(255, 52, 199, 89));
    private static readonly SolidColorBrush QuietBrush = new(Windows.UI.Color.FromArgb(255, 138, 180, 214));
    private static readonly SolidColorBrush BalanceBrush = new(Windows.UI.Color.FromArgb(255, 38, 198, 218));
    private static readonly SolidColorBrush AmberBrush = new(Windows.UI.Color.FromArgb(255, 255, 159, 10));
    private static readonly SolidColorBrush RedBrush = new(Windows.UI.Color.FromArgb(255, 255, 89, 89));

    private SolidColorBrush _primaryBrush = new(Windows.UI.Color.FromArgb(255, 245, 245, 247));
    private SolidColorBrush _accentBrush = new(Windows.UI.Color.FromArgb(255, 96, 205, 255));
    private string? _appliedThemeKey;
    private int _appliedDurationMs = -1;
    private int _appliedTransparency = -1;
    private double _activeScale = 1.0;
    private double _appliedBorderDip = -1;

    private bool _isDark = true;
    private bool _isShowing;
    private bool _isRetracting;
    private bool _allowClose;
    private int _animSeq;

    private OsdPosition _lastPos = OsdPosition.Bottom;
    private int _lastExitX;
    private int _lastExitY;
    private int _lastWidthPx;
    private int _lastHeightPx;
    private nint _lastMonitor;
    private bool _lastBehindTaskbar;

    public OsdOverlayWindow(DeviceStateStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        InitializeComponent();

        _appWindow = WindowInterop.GetAppWindow(this);
        WindowInterop.MakeBorderlessFlyout(this, noActivate: true, hideDwmBorder: true);
        _animator = new HwndSlideAnimator(this, CardBorder, SyncCardBoundsPx);

        _isDark = ResolveOsdDark();
        _acrylic = new FluentAcrylicController(this, _isDark, isOsd: true);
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
            _animator.Stop();
            _isShowing = false;
            _isRetracting = false;
            _appWindow.Hide();
        };
    }

    private bool ResolveOsdDark() => _store.Current.Config.FlyoutTheme?.ToLowerInvariant() switch
    {
        "light" => false,
        "system" => !Theme.TaskbarIsLight(),
        _ => true,
    };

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
        bool nextDark = ResolveOsdDark();
        var winAccent = ThemeService.GetWindowsAccentColor(nextDark);
        string key = $"{nextDark}|{winAccent.A},{winAccent.R},{winAccent.G},{winAccent.B}";
        if (key == _appliedThemeKey)
            return;

        _appliedThemeKey = key;
        _isDark = nextDark;
        _acrylic.SetTheme(_isDark);
        ThemeService.ApplyToWindow(this, CardBorder, _appWindow, _isDark);

        CardBorder.Background = new SolidColorBrush(_isDark
            ? Windows.UI.Color.FromArgb(56, 28, 28, 32)
            : Windows.UI.Color.FromArgb(84, 252, 252, 254));
        CardBorder.BorderBrush = new SolidColorBrush(_isDark
            ? Windows.UI.Color.FromArgb(64, 255, 255, 255)
            : Windows.UI.Color.FromArgb(40, 0, 0, 0));

        _primaryBrush = new SolidColorBrush(_isDark
            ? Windows.UI.Color.FromArgb(255, 245, 245, 247)
            : Windows.UI.Color.FromArgb(255, 24, 24, 26));
        _accentBrush = new SolidColorBrush(winAccent);
        var sec = new SolidColorBrush(_isDark
            ? Windows.UI.Color.FromArgb(225, 206, 206, 214)
            : Windows.UI.Color.FromArgb(225, 76, 76, 84));

        TitleLabel.Foreground = _primaryBrush;
        SubSep.Foreground = sec;
        SubLabel.Foreground = sec;
        VertTitleLabel.Foreground = _primaryBrush;
        VertSubLabel.Foreground = sec;
    }

    public void Flash(OsdKind kind, string title, string? subtitle = null, ChargeBadge badge = ChargeBadge.None)
    {
        ++_animSeq;

        OsdPosition pos = _store.Current.Config.OsdPosition;
        bool isSide = pos is OsdPosition.Left or OsdPosition.Right;
        bool isCenter = pos == OsdPosition.Center;

        var b = WindowInterop.GetActiveMonitorBounds(preferCursorMonitor: false);
        _activeScale = b.Scale;
        double bDip = DisplayGeometry.BorderThicknessDipForScale(b.Scale);
        if (Math.Abs(bDip - _appliedBorderDip) > 0.0001)
        {
            _appliedBorderDip = bDip;
            CardBorder.BorderThickness = new Thickness(bDip);
        }

        // Release explicit frame sizing before measuring natural text width/height
        CardBorder.Width = double.NaN;
        CardBorder.Height = double.NaN;

        var (glyph, glyphBrush) = VisualFor(kind);
        bool hasSub = !string.IsNullOrWhiteSpace(subtitle);

        double widthDip, heightDip;

        if (isSide)
        {
            HorizontalLayout.Visibility = Visibility.Collapsed;
            VerticalLayout.Visibility = Visibility.Visible;
            CardBorder.CornerRadius = new CornerRadius(8);
            CardBorder.Padding = new Thickness(12, 10, 12, 10);

            VertGlyphIcon.Glyph = glyph;
            VertGlyphIcon.Foreground = glyphBrush;
            VertTitleLabel.Text = title;
            if (hasSub)
            {
                VertSubLabel.Text = subtitle!.Trim();
                VertSubLabel.Visibility = Visibility.Visible;
            }
            else
            {
                VertSubLabel.Visibility = Visibility.Collapsed;
            }

            CardBorder.Measure(new Windows.Foundation.Size(140, 120));
            widthDip = Math.Clamp(Math.Ceiling(Math.Max(CardBorder.DesiredSize.Width, 64) + 6), 76, 124);
            heightDip = Math.Clamp(Math.Ceiling(CardBorder.DesiredSize.Height + 2), hasSub ? 80 : 70, 96);
        }
        else
        {
            VerticalLayout.Visibility = Visibility.Collapsed;
            HorizontalLayout.Visibility = Visibility.Visible;
            CardBorder.CornerRadius = new CornerRadius(8);
            CardBorder.Padding = isCenter ? new Thickness(20, 0, 20, 0) : new Thickness(16, 0, 16, 0);
            GlyphIcon.FontSize = isCenter ? 18 : 16;
            TitleLabel.FontSize = isCenter ? 13.5 : 13;

            GlyphIcon.Glyph = glyph;
            GlyphIcon.Foreground = glyphBrush;
            TitleLabel.Text = title;
            if (hasSub)
            {
                SubLabel.Text = subtitle!.Trim();
                SubSep.Visibility = Visibility.Visible;
                SubLabel.Visibility = Visibility.Visible;
            }
            else
            {
                SubLabel.Text = "";
                SubSep.Visibility = Visibility.Collapsed;
                SubLabel.Visibility = Visibility.Collapsed;
            }

            if (badge == ChargeBadge.Slow)
            {
                BadgePill.Background = SlowBadgeBg;
                BadgeText.Foreground = SlowBadgeFg;
                BadgeText.Text = "!";
                BadgePill.Visibility = Visibility.Visible;
            }
            else if (badge == ChargeBadge.NoPd)
            {
                BadgePill.Background = NoPdBadgeBg;
                BadgeText.Foreground = SubLabel.Foreground;
                BadgeText.Text = "PD?";
                BadgePill.Visibility = Visibility.Visible;
            }
            else
            {
                BadgePill.Visibility = Visibility.Collapsed;
            }

            heightDip = isCenter ? CenterPillHeightDip : HorizontalPillHeightDip;
            CardBorder.Measure(new Windows.Foundation.Size(double.PositiveInfinity, heightDip));
            double measuredW = CardBorder.DesiredSize.Width;
            double estW = EstimatePillWidthDip(title, hasSub ? subtitle : null, badge != ChargeBadge.None);
            widthDip = Math.Clamp(Math.Ceiling((measuredW > 56 ? measuredW : estW) + 6), isCenter ? 156 : 120, 360);
        }

        int wPx = (int)Math.Round(widthDip * b.Scale);
        int hPx = (int)Math.Round(heightDip * b.Scale);
        int marginPx = (int)Math.Round(ModernEdgeMarginDip * b.Scale);

        var pt = OsdPlacement.Locate(b.WorkArea, new System.Drawing.Size(wPx, hPx), pos, marginPx);
        var (enterX, enterY, exitX, exitY, enterAlpha, behindTaskbar) = ComputeMotionEndpoints(b, pt.X, pt.Y, wPx, hPx, pos);

        _lastPos = pos;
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
            _animator.Animate(enterX, pt.X, enterY, pt.Y, enterAlpha, 255, wPx, hPx,
                durationMs: isCenter ? 205 : 225,
                easeOut: true,
                behindTaskbar: behindTaskbar,
                hMon: b.MonitorHandle);
        }
        else if (_isRetracting)
        {
            _isRetracting = false;
            _animator.Animate(enterX, pt.X, enterY, pt.Y, enterAlpha, 255, wPx, hPx,
                durationMs: 195,
                easeOut: true,
                continueFromCurrent: true,
                behindTaskbar: behindTaskbar,
                hMon: b.MonitorHandle);
        }
        else
        {
            // Smooth morph between previous & new dimensions + position when content changes while visible!
            _animator.SmoothTransitionTo(pt.X, pt.Y, wPx, hPx, durationMs: 195, behindTaskbar: behindTaskbar, hMon: b.MonitorHandle);
        }

        _hideTimer.Stop();
        _hideTimer.Start();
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
        WindowInterop.MonitorBounds b, int restX, int restY, int wPx, int hPx, OsdPosition pos)
    {
        return pos switch
        {
            OsdPosition.TopLeft or OsdPosition.Top or OsdPosition.TopRight =>
                (restX, b.Monitor.Top - hPx + 1, restX, b.Monitor.Top - hPx - 4, 255, false),

            OsdPosition.Left =>
                (b.Monitor.Left - wPx + 1, restY, b.Monitor.Left - wPx - 4, restY, 255, false),

            OsdPosition.Right =>
                (b.Monitor.Right - 1, restY, b.Monitor.Right + 4, restY, 255, false),

            OsdPosition.Center =>
                (restX, restY + (int)Math.Round(10 * b.Scale), restX, restY + (int)Math.Round(6 * b.Scale), 0, false),

            _ => (restX, b.Monitor.Bottom - 1, restX, b.Monitor.Bottom + 4, 255, true),
        };
    }

    private static double EstimatePillWidthDip(string title, string? sub, bool hasBadge)
    {
        double w = 16 + 16 + 10 + MeasureStringDip(title) + 16;
        if (!string.IsNullOrWhiteSpace(sub))
            w += 14 + MeasureStringDip(sub!);
        if (hasBadge)
            w += 28;
        return w;
    }

    private static double MeasureStringDip(string s)
    {
        double sum = 0;
        foreach (char c in s)
            sum += c > 0x2E00 ? 12.5 : 6.9;
        return sum;
    }

    private void BeginRetractOut()
    {
        if (!_isShowing) return;
        _isRetracting = true;
        int seq = ++_animSeq;

        byte targetAlpha = _lastPos == OsdPosition.Center ? (byte)0 : (byte)255;

        _animator.Animate(
            _animator.CurrentX,
            _lastExitX,
            _animator.CurrentY,
            _lastExitY,
            _animator.CurrentAlpha,
            targetAlpha,
            _lastWidthPx,
            _lastHeightPx,
            durationMs: _lastPos == OsdPosition.Center ? 165 : 175,
            easeOut: false,
            continueFromCurrent: true,
            behindTaskbar: _lastBehindTaskbar,
            hMon: _lastMonitor,
            onCompleted: () =>
            {
                if (seq != _animSeq) return;
                _isShowing = false;
                _isRetracting = false;
                _appWindow.Hide();
            });
    }

    public void CloseForShutdown()
    {
        _allowClose = true;
        _hideTimer.Stop();
        _animator.Dispose();
        _acrylic.Dispose();
        Close();
    }

    private (string Glyph, Brush Brush) VisualFor(OsdKind kind)
    {
        return kind switch
        {
            OsdKind.Charging => ("\uEA93", GreenBrush),
            OsdKind.ChargingLimited => ("\uEBA5", GreenBrush),
            OsdKind.OnBattery => ("\uE83F", _primaryBrush),
            OsdKind.Eco => ("\uEC0A", GreenBrush),
            OsdKind.Quiet => ("\uE708", QuietBrush),
            OsdKind.Balance => ("\uEC49", BalanceBrush),
            OsdKind.Auto => ("\uEC4A", _accentBrush),
            OsdKind.Turbo => ("\uE945", AmberBrush),
            OsdKind.Full => ("\uECAD", RedBrush),
            OsdKind.CareOn => ("\uEBA5", GreenBrush),
            OsdKind.CareOff => ("\uE83F", _primaryBrush),
            OsdKind.Travel => ("\uE709", AmberBrush),
            OsdKind.TravelOff => ("\uE709", _primaryBrush),
            OsdKind.MicOn => ("\uE720", _accentBrush),
            OsdKind.MicOff => ("\uF781", RedBrush),
            OsdKind.Backlight or OsdKind.BacklightMid or OsdKind.BacklightAuto => ("\uE706", _accentBrush),
            OsdKind.BacklightOff => ("\uE706", _primaryBrush),
            OsdKind.FnLockOn or OsdKind.CapsLockOn or OsdKind.NumLockOn or OsdKind.WinKeyLockOn => ("\uE72E", _accentBrush),
            OsdKind.FnLockOff or OsdKind.CapsLockOff or OsdKind.NumLockOff or OsdKind.WinKeyLockOff => ("\uE785", _primaryBrush),
            OsdKind.RefreshRate => ("\uE7F4", _accentBrush),
            OsdKind.RefreshRateOff => ("\uE7F4", _primaryBrush),
            OsdKind.TouchpadOn => ("\uEFA5", _accentBrush),
            OsdKind.TouchpadOff => ("\uEFA5", _primaryBrush),
            OsdKind.TouchscreenOn => ("\uEDA4", _accentBrush),
            OsdKind.TouchscreenOff => ("\uEDA4", _primaryBrush),
            OsdKind.AutoBrightOn => ("\uE793", _accentBrush),
            OsdKind.AutoBrightOff => ("\uE793", _primaryBrush),
            OsdKind.OwlOn => ("\uE708", _accentBrush),
            OsdKind.OwlOff => ("\uE708", _primaryBrush),
            OsdKind.Error => ("\uE783", RedBrush),
            _ => ("\uEA8F", _primaryBrush),
        };
    }
}

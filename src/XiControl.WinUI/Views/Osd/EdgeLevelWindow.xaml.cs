using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using XiControl.Extensions;
using XiControl.Ui;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Osd;

/// <summary>
/// Modern Windows 11 24H2 bottom-center brightness / volume OSD pill (200 × 48 DIPs) for touchpad edge sliders.
/// Slides up from behind the taskbar on entry and updates in-place cleanly on repeated trackpad adjustments
/// without ever replaying entrance animations or flickering on self-echo callbacks.
/// </summary>
public sealed partial class EdgeLevelWindow : Window
{
    private const double PillWidthDip = 200;
    private const double PillHeightDip = 48;
    private const double TrackWidthDip = 108;
    private const double ThumbSizeDip = 14;
    private const int BottomMarginDip = 12;

    private readonly DeviceStateStore _store;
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

    private int _lastX;
    private int _lastRestY;
    private int _lastExitY;
    private int _lastWidthPx;
    private int _lastHeightPx;
    private nint _lastMonitor;

    public EdgeLevelWindow(DeviceStateStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        InitializeComponent();

        _appWindow = WindowInterop.GetAppWindow(this);
        WindowInterop.MakeBorderlessFlyout(this, noActivate: true, hideDwmBorder: true);
        _animator = new HwndSlideAnimator(this, PillBorder);

        _isDark = ResolveOsdDark();
        _acrylic = new FluentAcrylicController(this, _isDark, isOsd: true);
        TrackHost.Width = TrackWidthDip;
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
            _visible = false;
            _retracting = false;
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
        bool nextDark = ResolveOsdDark();
        var winAccent = ThemeService.GetWindowsAccentColor(nextDark);
        string key = $"{nextDark}|{winAccent.A},{winAccent.R},{winAccent.G},{winAccent.B}";
        if (key == _appliedThemeKey)
            return;

        _appliedThemeKey = key;
        _isDark = nextDark;
        _acrylic.SetTheme(_isDark);

        ThemeService.ApplyToWindow(this, PillBorder, _appWindow, _isDark);

        PillBorder.Background = new SolidColorBrush(_isDark
            ? Windows.UI.Color.FromArgb(56, 28, 28, 32)
            : Windows.UI.Color.FromArgb(84, 252, 252, 254));
        PillBorder.BorderBrush = new SolidColorBrush(_isDark
            ? Windows.UI.Color.FromArgb(64, 255, 255, 255)
            : Windows.UI.Color.FromArgb(40, 0, 0, 0));

        var pri = new SolidColorBrush(_isDark
            ? Windows.UI.Color.FromArgb(255, 245, 245, 247)
            : Windows.UI.Color.FromArgb(255, 24, 24, 26));
        LevelGlyph.Foreground = pri;
        LevelText.Foreground = pri;

        TrackBg.Background = new SolidColorBrush(_isDark
            ? Windows.UI.Color.FromArgb(78, 255, 255, 255)
            : Windows.UI.Color.FromArgb(60, 0, 0, 0));

        var accent = new SolidColorBrush(winAccent);
        TrackFill.Background = accent;

        ThumbCap.Fill = new SolidColorBrush(_isDark
            ? Windows.UI.Color.FromArgb(255, 69, 69, 72)
            : Windows.UI.Color.FromArgb(255, 255, 255, 255));
        ThumbCap.Stroke = new SolidColorBrush(_isDark
            ? Windows.UI.Color.FromArgb(72, 255, 255, 255)
            : Windows.UI.Color.FromArgb(36, 0, 0, 0));
        ThumbDot.Fill = accent;
    }

    public void ShowLevel(EdgeLevel kind, int level)
    {
        ++_animSeq;
        _kind = kind;
        int clamped = Math.Clamp(level, 0, 100);
        _currentLevel = clamped;
        _lastShowTick = Environment.TickCount64;

        LevelGlyph.Glyph = kind == EdgeLevel.Brightness
            ? "\uE706"
            : clamped == 0 ? "\uE74F"
            : clamped < 33 ? "\uE993"
            : clamped < 66 ? "\uE994"
            : "\uE995";
        LevelText.Text = clamped.ToString();
        UpdateTrackGeometry(clamped);

        if (!_visible)
        {
            var b = WindowInterop.GetActiveMonitorBounds(preferCursorMonitor: false);
            double bDip = DisplayGeometry.BorderThicknessDipForScale(b.Scale);
            if (Math.Abs(bDip - _appliedBorderDip) > 0.0001)
            {
                _appliedBorderDip = bDip;
                PillBorder.BorderThickness = new Thickness(bDip);
            }
            int wPx = (int)Math.Round(PillWidthDip * b.Scale);
            int hPx = (int)Math.Round(PillHeightDip * b.Scale);
            int marginPx = (int)Math.Round(BottomMarginDip * b.Scale);

            int x = b.WorkArea.Left + (b.WorkArea.Width - wPx) / 2;
            int restY = b.WorkArea.Bottom - hPx - marginPx;
            int enterY = b.Monitor.Bottom - 1;
            int exitY = b.Monitor.Bottom + 4;

            _lastX = x;
            _lastRestY = restY;
            _lastExitY = exitY;
            _lastWidthPx = wPx;
            _lastHeightPx = hPx;
            _lastMonitor = b.MonitorHandle;

            _visible = true;
            _retracting = false;
            _animator.SetPositionAndSize(x, enterY, wPx, hPx, behindTaskbar: true, hMon: b.MonitorHandle);
            _appWindow.Show(activateWindow: false);
            _animator.SlideY(x, enterY, restY, wPx, hPx,
                durationMs: 220, easeOut: true, behindTaskbar: true, hMon: b.MonitorHandle);
        }
        else if (_retracting)
        {
            _retracting = false;
            _animator.SlideY(_lastX, _animator.CurrentY, _lastRestY, _lastWidthPx, _lastHeightPx,
                durationMs: 185, easeOut: true, continueFromCurrent: true, behindTaskbar: true, hMon: _lastMonitor);
        }

        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void UpdateTrackGeometry(int level)
    {
        double ratio = Math.Clamp(level / 100.0, 0.0, 1.0);
        double travel = TrackWidthDip - ThumbSizeDip;
        double thumbX = travel * ratio;
        TrackThumb.Margin = new Thickness(thumbX, 0, 0, 0);
        TrackFill.Width = (ThumbSizeDip * 0.5) + thumbX;
    }

    private void BeginRetractOut()
    {
        if (!_visible) return;
        _retracting = true;
        int seq = ++_animSeq;

        _animator.SlideY(
            _lastX,
            _animator.CurrentY,
            _lastExitY,
            _lastWidthPx,
            _lastHeightPx,
            durationMs: 175,
            easeOut: false,
            continueFromCurrent: true,
            behindTaskbar: true,
            hMon: _lastMonitor,
            onCompleted: () =>
            {
                if (seq != _animSeq) return;
                _visible = false;
                _retracting = false;
                _appWindow.Hide();
            });
    }

    public void Elsewhere(EdgeLevel kind, int level)
    {
        if (!_visible || _kind != kind) return;
        // Ignore OS/brightness/audio self-echo callbacks during and shortly after active trackpad swiping
        if (Environment.TickCount64 - _lastShowTick < 1400)
            return;

        _ = level;
        _hideTimer.Stop();
        ++_animSeq;
        _animator.Stop();
        _visible = false;
        _retracting = false;
        _appWindow.Hide();
    }

    public void CloseForShutdown()
    {
        _allowClose = true;
        _hideTimer.Stop();
        _animator.Dispose();
        _acrylic.Dispose();
        Close();
    }
}

using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;
using XiControl.Extensions;
using XiControl.Ui;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Osd;

/// <summary>
/// Single centered dark translucent OSD window modeled on classic OEM/macOS status overlays:
/// - Always dark translucent rounded square (184 × 184 DIP, CornerRadius=22, no border).
/// - Pure monochrome white (#FFFFFF) vector glyphs, labels, and thumb-less pill progress bar.
/// - Instant spawn (0 ms, alpha 255, NO fade-in, NO slide, NO scale pop) → hold → smooth fade-out.
/// </summary>
public sealed partial class OsdOverlayWindow : Window
{
    private readonly AppWindow _appWindow;
    private readonly FluentAcrylicController _acrylic;
    private readonly HwndSlideAnimator _animator;
    private readonly DispatcherTimer _holdTimer = new();

    private bool _isShowing;
    private bool _allowClose;
    private int _animSeq;
    private int _lastWidthPx;
    private int _lastHeightPx;

    public bool IsShowing => _isShowing;

    public OsdOverlayWindow(DeviceStateStore store, UiPreferencesService uiPrefs)
    {
        _ = store;
        _ = uiPrefs;
        InitializeComponent();

        _appWindow = WindowInterop.GetAppWindow(this);
        WindowInterop.MakeBorderlessFlyout(this, noActivate: true, hideDwmBorder: true, clickThrough: true);
        _animator = new HwndSlideAnimator(this, CardBorder);

        // Always dark translucent frosted glass, no border stroke
        _acrylic = new FluentAcrylicController(this, isDark: true, isOsd: false);
        _acrylic.SetOpacityScale(0.62);

        _holdTimer.Interval = TimeSpan.FromMilliseconds(OsdPresentation.HoldDurationMs);
        _holdTimer.Tick += (_, _) =>
        {
            _holdTimer.Stop();
            BeginFadeOut();
        };

        _appWindow.Closing += (_, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            HideImmediate();
        };
    }

    public void ApplySettings() { /* fixed minimalist HUD */ }

    public void ApplyTheme() { /* always dark translucent with pure white glyphs */ }

    public void Flash(OsdKind kind, string title, string? subtitle = null, ChargeBadge badge = ChargeBadge.None)
    {
        var spec = OsdPresentation.Describe(kind, subtitle);
        string label = OsdPresentation.FormatConciseLabel(kind, title, subtitle, badge);
        ShowSpec(spec, label);
    }

    public void FlashSpecial(OsdSpecialKind special, string title, string? subtitle = null)
    {
        var spec = OsdPresentation.DescribeSpecial(special);
        string label = string.IsNullOrWhiteSpace(subtitle) ? title.Trim() : $"{title.Trim()} {subtitle.Trim()}";
        ShowSpec(spec, label);
    }

    public void DismissImmediate() => HideImmediate();

    private void HideImmediate()
    {
        _holdTimer.Stop();
        ++_animSeq;
        _animator.Stop();
        _isShowing = false;
        _appWindow.Hide();
    }

    private void ShowSpec(OsdVisualSpec spec, string label)
    {
        ++_animSeq;

        if (spec.IconOnly && spec.CustomGlyph != OsdGlyphs.CustomGlyph.None)
        {
            StackHost.Visibility = Visibility.Collapsed;
            IconOnlyHost.Children.Clear();
            var el = OsdGlyphs.Create(spec.CustomGlyph, 84);
            if (el is not null) IconOnlyHost.Children.Add(el);
            IconOnlyHost.Visibility = Visibility.Visible;
        }
        else
        {
            IconOnlyHost.Visibility = Visibility.Collapsed;
            StackHost.Visibility = Visibility.Visible;

            if (spec.CustomGlyph != OsdGlyphs.CustomGlyph.None)
            {
                GlyphIcon.Visibility = Visibility.Collapsed;
                CustomGlyphHost.Child = OsdGlyphs.Create(spec.CustomGlyph, 72);
                CustomGlyphHost.Visibility = Visibility.Visible;
            }
            else
            {
                CustomGlyphHost.Visibility = Visibility.Collapsed;
                CustomGlyphHost.Child = null;
                GlyphIcon.Glyph = spec.Glyph;
                GlyphIcon.Visibility = Visibility.Visible;
            }

            if (spec.IsSlider)
            {
                LabelText.Visibility = Visibility.Collapsed;
                BarTrack.Visibility = Visibility.Visible;
                double pct = Math.Clamp((spec.SliderPercent ?? 0) / 100.0, 0.0, 1.0);
                BarFill.Width = pct * OsdPresentation.SquareBarWidthDip;
            }
            else
            {
                BarTrack.Visibility = Visibility.Collapsed;
                LabelText.Text = label;
                LabelText.Visibility = string.IsNullOrWhiteSpace(label) ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        // Always centered on the active display
        var b = WindowInterop.GetOsdMonitorBounds("active");
        int wPx = (int)Math.Round(OsdPresentation.SquareSizeDip * b.Scale);
        int hPx = (int)Math.Round(OsdPresentation.SquareSizeDip * b.Scale);
        int x = b.WorkArea.Left + (b.WorkArea.Width - wPx) / 2;
        int y = b.WorkArea.Top + (b.WorkArea.Height - hPx) / 2;

        _lastWidthPx = wPx;
        _lastHeightPx = hPx;
        // Instant spawn: stop any fade-out, snap straight to full opacity (alpha 255) with zero fade-in / pop / slide
        _animator.Stop();
        _animator.SetPositionAndSize(x, y, wPx, hPx, behindTaskbar: false, b.MonitorHandle, alpha: 255);
        _appWindow.MoveAndResize(new RectInt32(x, y, wPx, hPx));
        if (!_isShowing)
        {
            _isShowing = true;
            _appWindow.Show(activateWindow: false);
        }

        _holdTimer.Stop();
        _holdTimer.Start();
    }

    private void BeginFadeOut()
    {
        if (!_isShowing) return;
        int seq = ++_animSeq;

        _animator.Animate(
            _animator.CurrentX,
            _animator.CurrentX,
            _animator.CurrentY,
            _animator.CurrentY,
            fromAlpha: 255,
            toAlpha: 0,
            _lastWidthPx,
            _lastHeightPx,
            durationMs: OsdPresentation.FadeOutMs,
            easeOut: true,
            continueFromCurrent: true,
            behindTaskbar: false,
            hMon: 0,
            onCompleted: () =>
            {
                if (seq != _animSeq) return;
                _isShowing = false;
                _appWindow.Hide();
            });
    }

    public void CloseForShutdown()
    {
        _allowClose = true;
        _holdTimer.Stop();
        _animator.Dispose();
        _acrylic.Dispose();
        Close();
    }
}

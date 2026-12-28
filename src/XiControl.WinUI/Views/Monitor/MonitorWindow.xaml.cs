using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;
using Windows.UI;
using XiControl.Contracts;
using XiControl.Extensions;
using XiControl.Host;
using XiControl.Localization;
using XiControl.SystemIntegration;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Monitor;

/// <summary>
/// Windows 11 Fluent Hardware Monitor widget combining Quick Settings' <c>DesktopAcrylic</c> material and
/// <c>CornerRadius=12</c> shell with Task Manager's Performance sidebar layout: boxed live-graph thumbnails
/// with subtle classic hues and faint inner grid lines paired with calm neutral typography, tabular numerals,
/// a borderless whisper-slim footer, 3×2 micro-bar tiles, and an auto-sized single-metric pill.
/// </summary>
public sealed partial class MonitorWindow : Window
{
    private enum ViewKind { Full, Mini, Compact }

    private const int HistoryCapacity = 60;
    private const double ThumbOuterW = 64;
    private const double ThumbOuterH = 40;
    private const double ThumbInnerW = ThumbOuterW - 2;
    private const double ThumbInnerH = ThumbOuterH - 2;

    private static readonly SolidColorBrush TransparentBrush = new(Microsoft.UI.Colors.Transparent);

    private sealed class MetricHistory
    {
        private readonly float[] _buf = new float[HistoryCapacity];
        private int _start;
        private int _count;

        public int Count => _count;

        public void Push(float value)
        {
            if (_count < HistoryCapacity)
            {
                _buf[(_start + _count) % HistoryCapacity] = value;
                _count++;
            }
            else
            {
                _buf[_start] = value;
                _start = (_start + 1) % HistoryCapacity;
            }
        }

        public float Last() => _count > 0 ? _buf[(_start + _count - 1) % HistoryCapacity] : float.NaN;
        public float this[int index] => _buf[(_start + index) % HistoryCapacity];

        public float PeakAbs(float fallback)
        {
            float peak = 0f;
            bool any = false;
            for (int i = 0; i < _count; i++)
            {
                float v = _buf[(_start + i) % HistoryCapacity];
                if (float.IsNaN(v)) continue;
                any = true;
                float av = MathF.Abs(v);
                if (av > peak) peak = av;
            }
            return any ? peak : fallback;
        }
    }

    private sealed class MetricRowHandles
    {
        public required Border Root;
        public required Border ThumbBox;
        public required TextBlock NameText;
        public required TextBlock DetailText;
        public required Canvas ChartCanvas;
        public required Line[] GridLines;
        public required Polyline Line;
        public required Polygon Fill;
        public string? LastTooltip;
    }

    private sealed class MiniChipHandles
    {
        public required Border Root;
        public required TextBlock LabelText;
        public required TextBlock ValueText;
        public required Border BarTrack;
        public required Border BarFill;
    }

    private sealed record MetricColors(
        SolidColorBrush Line,
        SolidColorBrush ThumbBorder,
        SolidColorBrush GridLine,
        LinearGradientBrush Fill,
        Color Raw);

    private readonly IHardwareBackend _backend;
    private readonly DeviceStateStore _store;
    private readonly UiPreferencesService _uiPrefs;
    private readonly Action? _openQuickSettings;
    private readonly Action? _openSettings;
    private readonly AppWindow _appWindow;
    private readonly FluentAcrylicController _acrylic;
    private readonly HwndSlideAnimator _animator;
    private bool _hasNpu;
    private IDisposable? _telemetrySub;

    private readonly MetricHistory _power = new();
    private readonly MetricHistory _cpu = new();
    private readonly MetricHistory _gpu = new();
    private readonly MetricHistory _npu = new();
    private readonly MetricHistory _ram = new();
    private readonly MetricHistory _temp = new();

    private readonly MetricRowHandles _powerRow, _cpuRow, _gpuRow, _npuRow, _ramRow, _tempRow;
    private readonly MiniChipHandles _powerChip, _cpuChip, _gpuChip, _npuChip, _ramChip, _tempChip;

    private MetricColors _powerNa = null!, _powerPos = null!, _powerNeg = null!;
    private MetricColors _cpuCol = null!, _gpuCol = null!, _npuCol = null!, _ramCol = null!;
    private MetricColors _tempNorm = null!, _tempHot = null!;
    private SolidColorBrush _priBrush = new(), _secBrush = new(), _subtleHoverBrush = new(), _thumbBgBrush = new();
    private string? _appliedThemeKey;

    private bool _hasGpu;
    private bool _hasTemp;
    private float _gpuMhz, _gpuWatts;
    private float _ramUsedGb, _ramTotalGb;
    private int _adapterWatts;

    private ViewKind _view;
    private TrayMetric _compactMetric;
    private bool _alwaysOnTop;
    private int _intervalMs;
    private bool _clickThrough;
    private bool _isDark = true;
    private bool _isOpen;
    private bool _allowClose;
    private double _lastCompactWidthDip;

    private bool _dragging;
    private WindowInterop.POINT _dragStartCursor;
    private Windows.Graphics.PointInt32 _dragStartWinPos;

    public bool IsWidgetVisible => _isOpen;
    public bool IsClickThrough => _clickThrough;

    public MonitorWindow(
        IHardwareBackend backend,
        DeviceStateStore store,
        UiPreferencesService uiPrefs,
        Action? openQuickSettings = null,
        Action? openSettings = null)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _uiPrefs = uiPrefs ?? throw new ArgumentNullException(nameof(uiPrefs));
        _openQuickSettings = openQuickSettings;
        _openSettings = openSettings;
        _hasNpu = _store.Current.Capabilities.HasNpuTelemetry;
        InitializeComponent();

        _appWindow = WindowInterop.GetAppWindow(this);
        WindowInterop.MakeBorderlessFlyout(this);
        _animator = new HwndSlideAnimator(this, RootBorder);

        _isDark = ThemeService.ResolveFlyoutIsDark(_store.Current.Config.FlyoutTheme);
        _acrylic = new FluentAcrylicController(this, _isDark);

        _view = _uiPrefs.MonitorView?.ToLowerInvariant() switch
        {
            "mini" => ViewKind.Mini,
            "power" => ViewKind.Compact,
            _ => ViewKind.Full,
        };
        _compactMetric = TrayMetricFormat.ParseKind(_uiPrefs.MonitorCompactMetric);
        _alwaysOnTop = _uiPrefs.MonitorAlwaysOnTop;
        _intervalMs = _uiPrefs.MonitorIntervalMs;

        WindowInterop.SetAlwaysOnTop(this, _alwaysOnTop);

        _powerRow = CreateMetricRow();
        _cpuRow = CreateMetricRow();
        _gpuRow = CreateMetricRow();
        _npuRow = CreateMetricRow();
        _ramRow = CreateMetricRow();
        _tempRow = CreateMetricRow();

        foreach (var row in AllRows())
        {
            WireHoverBorder(row.Root);
            FullRowsPanel.Children.Add(row.Root);
        }

        _powerChip = CreateMiniChip();
        _cpuChip = CreateMiniChip();
        _gpuChip = CreateMiniChip();
        _npuChip = CreateMiniChip();
        _ramChip = CreateMiniChip();
        _tempChip = CreateMiniChip();

        foreach (var chip in AllChips())
            MiniChipsGrid.Children.Add(chip.Root);

        WireHoverButton(PinButton);
        WireHoverButton(CycleViewButton);
        WireHoverButton(CloseButton);

        ApplyTheme();

        _store.Changed += OnStoreChanged;

        _appWindow.Closing += (_, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            HideWidget();
        };
    }

    private MetricRowHandles[] AllRows() => [_powerRow, _cpuRow, _gpuRow, _npuRow, _ramRow, _tempRow];
    private MiniChipHandles[] AllChips() => [_powerChip, _cpuChip, _gpuChip, _npuChip, _ramChip, _tempChip];

    private void WireHoverButton(Button btn)
    {
        btn.PointerEntered += (_, _) => btn.Background = _subtleHoverBrush;
        btn.PointerExited += (_, _) => btn.Background = TransparentBrush;
    }

    private void WireHoverBorder(Border row)
    {
        row.PointerEntered += (_, _) => row.Background = _subtleHoverBrush;
        row.PointerExited += (_, _) => row.Background = TransparentBrush;
    }

    public void ShowWidget()
    {
        ApplyTheme();
        RefreshLocalizedLabels();

        bool wasOpen = _isOpen;
        var cached = _backend.LatestTelemetrySample;
        if (cached.SampleTickMs > 0)
        {
            if (cached.GpuAvailable) _hasGpu = true;
            if (cached.TempPresent) _hasTemp = true;
        }

        WindowInterop.SetAlwaysOnTop(this, _alwaysOnTop);
        ApplyViewLayout(restoreSavedPos: !wasOpen, animateEntrance: !wasOpen);
        UpdateVisuals();

        _isOpen = true;
        _appWindow.Show();
        Activate();
        RestartTelemetrySubscription();
    }

    private void RestartTelemetrySubscription()
    {
        _telemetrySub?.Dispose();
        _telemetrySub = null;
        if (!_isOpen || _allowClose) return;
        _telemetrySub = _backend.SubscribeTelemetry(
            "MonitorWindow",
            TelemetryFields.MonitorAll,
            TimeSpan.FromMilliseconds(_intervalMs),
            OnTelemetrySnapshot);
    }

    public void SetClickThrough(bool enabled)
    {
        _clickThrough = enabled;
        WindowInterop.SetClickThrough(this, enabled);
    }

    private void SetAlwaysOnTop(bool enabled)
    {
        _alwaysOnTop = enabled;
        _uiPrefs.SetMonitorAlwaysOnTop(enabled);
        WindowInterop.SetAlwaysOnTop(this, enabled);
        _appliedThemeKey = null;
        ApplyTheme();
    }

    private void SetRefreshInterval(int intervalMs)
    {
        _uiPrefs.SetMonitorIntervalMs(intervalMs);
        _intervalMs = _uiPrefs.MonitorIntervalMs;
        RestartTelemetrySubscription();
    }

    private void OnStoreChanged(BackendSnapshot snap, SnapshotChangeFlags flags)
    {
        if (_allowClose) return;
        if ((flags & SnapshotChangeFlags.Capabilities) != 0)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_allowClose) return;
                bool npuChanged = snap.Capabilities.HasNpuTelemetry != _hasNpu;
                _hasNpu = snap.Capabilities.HasNpuTelemetry;
                if (npuChanged && _isOpen)
                {
                    ApplyViewLayout(restoreSavedPos: false, animateEntrance: false);
                    UpdateVisuals();
                }
                OnDisplaySettingsChanged();
            });
        }
        if ((flags & SnapshotChangeFlags.State) != 0 && _isOpen)
            DispatcherQueue.TryEnqueue(UpdateFooter);
    }

    private void OnTelemetrySnapshot(TelemetrySample snap)
    {
        if (_allowClose) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isOpen || _allowClose) return;
            IngestSnapshot(snap);
            UpdateVisuals();
        });
    }

    public void HideWidget()
    {
        if (!_isOpen) return;
        int targetY = _animator.IsAnimating ? _animator.TargetY : _appWindow.Position.Y;
        _isOpen = false;
        _dragging = false;
        _telemetrySub?.Dispose();
        _telemetrySub = null;
        _animator.Stop();

        var pos = _appWindow.Position;
        int w = _animator.CurrentWidthPx > 0 ? _animator.CurrentWidthPx : _appWindow.Size.Width;
        int h = _animator.CurrentHeightPx > 0 ? _animator.CurrentHeightPx : _appWindow.Size.Height;
        var (cx, cy) = WindowInterop.ClampToVisibleMonitor(pos.X, targetY, w, h);
        _uiPrefs.SetMonitorPosition(cx, cy);
        _appWindow.Hide();
    }

    private void OnDisplaySettingsChanged()
    {
        if (!_isOpen || _allowClose) return;
        int wPx = _animator.CurrentWidthPx > 0 ? _animator.CurrentWidthPx : _appWindow.Size.Width;
        int hPx = _animator.CurrentHeightPx > 0 ? _animator.CurrentHeightPx : _appWindow.Size.Height;
        if (wPx <= 0 || hPx <= 0) return;

        var pos = _appWindow.Position;
        int curY = _animator.IsAnimating ? _animator.TargetY : pos.Y;
        var (cx, cy) = WindowInterop.ClampToVisibleMonitor(pos.X, curY, wPx, hPx);
        if (cx != pos.X || cy != curY)
        {
            _animator.SetPositionAndSize(cx, cy, wPx, hPx);
            _uiPrefs.SetMonitorPosition(cx, cy);
        }
    }

    public void Toggle()
    {
        if (_isOpen) HideWidget();
        else ShowWidget();
    }

    public void RefreshLocalizedLabels()
    {
        TitleText.Text = Loc.T("monitor.title");
        ToolTipService.SetToolTip(PinButton, _alwaysOnTop ? "Pinned on top (click to unpin)" : "Pin on top");
        ToolTipService.SetToolTip(CycleViewButton, Loc.T("monitor.view"));
        ToolTipService.SetToolTip(CloseButton, Loc.T("panel.close"));
        ToolTipService.SetToolTip(CompactViewPanel, Loc.T("monitor.compact.tip"));

        string pwr = Loc.T("monitor.power");
        string tmp = Loc.T("monitor.temp");
        _powerRow.NameText.Text = pwr;
        _cpuRow.NameText.Text = "CPU";
        _gpuRow.NameText.Text = "GPU";
        _npuRow.NameText.Text = "NPU";
        _ramRow.NameText.Text = "RAM";
        _tempRow.NameText.Text = tmp;

        _powerChip.LabelText.Text = ShortLabel(pwr, "PWR");
        _cpuChip.LabelText.Text = "CPU";
        _gpuChip.LabelText.Text = "GPU";
        _npuChip.LabelText.Text = "NPU";
        _ramChip.LabelText.Text = "RAM";
        _tempChip.LabelText.Text = ShortLabel(tmp, "TMP");

        UpdateFooter();
    }

    private static string ShortLabel(string localized, string fallback)
    {
        if (string.IsNullOrWhiteSpace(localized)) return fallback;
        string s = localized.Trim();
        return s.Length <= 8 ? s.ToUpperInvariant() : fallback;
    }

    private static LinearGradientBrush MakeElevationStroke(bool isDark)
    {
        var b = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
        if (isDark)
        {
            b.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Color.FromArgb(46, 255, 255, 255) });
            b.GradientStops.Add(new GradientStop { Offset = 0.25, Color = Color.FromArgb(24, 255, 255, 255) });
            b.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Color.FromArgb(18, 255, 255, 255) });
        }
        else
        {
            b.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Color.FromArgb(20, 0, 0, 0) });
            b.GradientStops.Add(new GradientStop { Offset = 0.9, Color = Color.FromArgb(20, 0, 0, 0) });
            b.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Color.FromArgb(36, 0, 0, 0) });
        }
        return b;
    }

    private static MetricColors MakeColors(Color c, bool isDark)
    {
        var fill = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
        fill.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Color.FromArgb(isDark ? (byte)54 : (byte)46, c.R, c.G, c.B) });
        fill.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Color.FromArgb(isDark ? (byte)18 : (byte)14, c.R, c.G, c.B) });
        var border = new SolidColorBrush(Color.FromArgb(isDark ? (byte)135 : (byte)125, c.R, c.G, c.B));
        var grid = new SolidColorBrush(Color.FromArgb(isDark ? (byte)36 : (byte)30, c.R, c.G, c.B));
        return new MetricColors(new SolidColorBrush(c), border, grid, fill, c);
    }

    public void ApplyTheme()
    {
        bool nextDark = ThemeService.ResolveFlyoutIsDark(_store.Current.Config.FlyoutTheme);
        var accent = ThemeService.GetWindowsAccentColor(nextDark);
        string key = $"{nextDark}|{accent.R},{accent.G},{accent.B}|{_alwaysOnTop}";
        if (key == _appliedThemeKey)
        {
            RefreshLocalizedLabels();
            return;
        }
        _appliedThemeKey = key;
        _isDark = nextDark;
        _acrylic.SetTheme(_isDark);
        ThemeService.ApplyToWindow(this, RootBorder, _appWindow, _isDark);

        RootBorder.BorderBrush = MakeElevationStroke(_isDark);

        _priBrush = new SolidColorBrush(_isDark ? Color.FromArgb(255, 244, 244, 247) : Color.FromArgb(255, 24, 24, 28));
        _secBrush = new SolidColorBrush(_isDark ? Color.FromArgb(182, 206, 208, 216) : Color.FromArgb(182, 82, 84, 92));
        _subtleHoverBrush = new SolidColorBrush(_isDark ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0));
        _thumbBgBrush = new SolidColorBrush(_isDark ? Color.FromArgb(42, 0, 0, 0) : Color.FromArgb(178, 255, 255, 255));

        var tileBg = new SolidColorBrush(_isDark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(148, 255, 255, 255));
        var tileBorder = MakeElevationStroke(_isDark);
        var trackBg = new SolidColorBrush(_isDark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(22, 0, 0, 0));
        var accentBrush = new SolidColorBrush(accent);

        // Classic subtle Windows 11 Task Manager Performance hues (contained inside thumbnails & micro-bars)
        _powerNa = MakeColors(_isDark ? Color.FromArgb(255, 152, 158, 170) : Color.FromArgb(255, 100, 106, 117), _isDark);
        _powerPos = MakeColors(_isDark ? Color.FromArgb(255, 100, 196, 126) : Color.FromArgb(255, 22, 128, 66), _isDark);
        _powerNeg = MakeColors(_isDark ? Color.FromArgb(255, 224, 172, 92) : Color.FromArgb(255, 176, 108, 18), _isDark);
        _cpuCol = MakeColors(_isDark ? Color.FromArgb(255, 106, 176, 243) : Color.FromArgb(255, 17, 125, 187), _isDark);
        _gpuCol = MakeColors(_isDark ? Color.FromArgb(255, 96, 192, 180) : Color.FromArgb(255, 14, 126, 114), _isDark);
        _npuCol = MakeColors(_isDark ? Color.FromArgb(255, 148, 168, 218) : Color.FromArgb(255, 82, 100, 162), _isDark);
        _ramCol = MakeColors(_isDark ? Color.FromArgb(255, 184, 144, 226) : Color.FromArgb(255, 132, 68, 184), _isDark);
        _tempNorm = MakeColors(_isDark ? Color.FromArgb(255, 226, 132, 116) : Color.FromArgb(255, 188, 68, 52), _isDark);
        _tempHot = MakeColors(_isDark ? Color.FromArgb(255, 232, 92, 102) : Color.FromArgb(255, 196, 43, 52), _isDark);

        HeaderIconHost.Content = FluentIcons.CreateRegularIcon(FluentRegularIcon.Pulse, 14, _priBrush);
        TitleText.Foreground = _priBrush;
        PinIcon.Glyph = _alwaysOnTop ? "\uE718" : "\uE77A";
        PinIcon.Foreground = _alwaysOnTop ? accentBrush : _secBrush;
        CycleIcon.Foreground = _priBrush;
        CloseIcon.Foreground = _priBrush;

        ModeStatusText.Foreground = _secBrush;
        FooterBattIcon.Foreground = _secBrush;
        FooterBattText.Foreground = _secBrush;

        foreach (var r in AllRows())
        {
            r.ThumbBox.Background = _thumbBgBrush;
            r.NameText.Foreground = _priBrush;
            r.DetailText.Foreground = _secBrush;
        }

        foreach (var chip in AllChips())
        {
            chip.Root.Background = tileBg;
            chip.Root.BorderBrush = tileBorder;
            chip.LabelText.Foreground = _secBrush;
            chip.ValueText.Foreground = _priBrush;
            chip.BarTrack.Background = trackBg;
        }

        CompactValueText.Foreground = _priBrush;

        RefreshLocalizedLabels();
        if (_isOpen) UpdateVisuals();
    }

    public void CloseForShutdown()
    {
        _allowClose = true;
        _telemetrySub?.Dispose();
        _telemetrySub = null;
        _store.Changed -= OnStoreChanged;
        _animator.Dispose();
        _acrylic.Dispose();
        Close();
    }

    private void SwitchToView(ViewKind next)
    {
        if (_view == next) return;
        _view = next;
        _uiPrefs.SetMonitorView(_view switch
        {
            ViewKind.Mini => "mini",
            ViewKind.Compact => "power",
            _ => null,
        });
        ApplyViewLayout(restoreSavedPos: false, animateSwitch: true);
        UpdateVisuals();
    }

    private void CycleView() => SwitchToView(_view switch
    {
        ViewKind.Full => ViewKind.Mini,
        ViewKind.Mini => ViewKind.Compact,
        _ => ViewKind.Full,
    });

    private void AnimateContentFadeIn()
    {
        ContentHost.Opacity = 0.0;
        var anim = new DoubleAnimation
        {
            From = 0.0,
            To = 1.0,
            Duration = new Duration(TimeSpan.FromMilliseconds(130)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        var sb = new Storyboard();
        Storyboard.SetTarget(anim, ContentHost);
        Storyboard.SetTargetProperty(anim, "Opacity");
        sb.Children.Add(anim);
        sb.Begin();
    }

    private void ApplyViewLayout(bool restoreSavedPos, bool animateEntrance = false, bool animateSwitch = false)
    {
        HeaderBar.Visibility = _view == ViewKind.Compact ? Visibility.Collapsed : Visibility.Visible;
        FullViewPanel.Visibility = _view == ViewKind.Full ? Visibility.Visible : Visibility.Collapsed;
        MiniViewPanel.Visibility = _view == ViewKind.Mini ? Visibility.Visible : Visibility.Collapsed;
        CompactViewPanel.Visibility = _view == ViewKind.Compact ? Visibility.Visible : Visibility.Collapsed;

        int visibleRowCount = 2; // Power + CPU
        _gpuRow.Root.Visibility = _hasGpu ? Visibility.Visible : Visibility.Collapsed;
        if (_hasGpu) visibleRowCount++;
        _npuRow.Root.Visibility = _hasNpu ? Visibility.Visible : Visibility.Collapsed;
        if (_hasNpu) visibleRowCount++;
        visibleRowCount++; // RAM
        _tempRow.Root.Visibility = _hasTemp ? Visibility.Visible : Visibility.Collapsed;
        if (_hasTemp) visibleRowCount++;

        var miniChips = new List<MiniChipHandles> { _powerChip, _cpuChip };
        if (_hasGpu) miniChips.Add(_gpuChip); else _gpuChip.Root.Visibility = Visibility.Collapsed;
        if (_hasNpu) miniChips.Add(_npuChip); else _npuChip.Root.Visibility = Visibility.Collapsed;
        miniChips.Add(_ramChip);
        if (_hasTemp) miniChips.Add(_tempChip); else _tempChip.Root.Visibility = Visibility.Collapsed;

        for (int i = 0; i < miniChips.Count; i++)
        {
            miniChips[i].Root.Visibility = Visibility.Visible;
            Grid.SetRow(miniChips[i].Root, i / 3);
            Grid.SetColumn(miniChips[i].Root, i % 3);
        }

        double wDip;
        if (_view == ViewKind.Compact)
        {
            CompactViewPanel.Measure(new Windows.Foundation.Size(double.PositiveInfinity, 36));
            wDip = Math.Clamp(Math.Ceiling(CompactViewPanel.DesiredSize.Width + 4), 104, 212);
        }
        else
        {
            wDip = _view == ViewKind.Mini ? 288 : 276;
        }

        RootBorder.Measure(new Windows.Foundation.Size(wDip, double.PositiveInfinity));
        double measuredH = RootBorder.DesiredSize.Height;
        int miniRows = (int)Math.Ceiling(miniChips.Count / 3.0);
        double fallbackH = _view switch
        {
            ViewKind.Compact => 38,
            ViewKind.Mini => 40 + miniRows * 56 + Math.Max(0, miniRows - 1) * 6 + 14,
            _ => 40 + visibleRowCount * 51 + 28,
        };
        double hDip = Math.Ceiling(Math.Max(measuredH + 2, fallbackH));

        double scale = WindowInterop.GetDpiScale(this);
        int wPx = (int)Math.Round(wDip * scale);
        int hPx = (int)Math.Round(hDip * scale);

        if (restoreSavedPos && _uiPrefs.MonitorPosition is (int sx, int sy))
        {
            var (cx, cy) = WindowInterop.ClampToVisibleMonitor(sx, sy, wPx, hPx);
            if (cx != sx || cy != sy) _uiPrefs.SetMonitorPosition(cx, cy);
            if (animateEntrance)
                _animator.SlideY(cx, cy + (int)Math.Round(16 * scale), cy, wPx, hPx, durationMs: 190, easeOut: true);
            else
                _animator.SetPositionAndSize(cx, cy, wPx, hPx);
        }
        else if (restoreSavedPos)
        {
            var (x, restY, hiddenY, cwPx, chPx, hMon) = WindowInterop.ComputeQuickFlyoutPlacement(wDip, hDip, marginDip: 20);
            if (animateEntrance)
                _animator.SlideY(x, hiddenY, restY, cwPx, chPx, durationMs: 220, easeOut: true, behindTaskbar: true, hMon: hMon);
            else
                _animator.SetPositionAndSize(x, restY, cwPx, chPx);
        }
        else
        {
            var pos = _appWindow.Position;
            int targetY = _animator.IsAnimating ? _animator.TargetY : pos.Y;
            var (cx, cy) = WindowInterop.ClampToVisibleMonitor(pos.X, targetY, wPx, hPx);
            _animator.AdjustTargetSizeAndRestY(cx, cy, wPx, hPx);
        }

        if (animateSwitch)
            AnimateContentFadeIn();
    }

    private void IngestSnapshot(TelemetrySample snap)
    {
        bool hadGpu = _hasGpu, hadTemp = _hasTemp;

        _power.Push(snap.BatteryWatts);
        _adapterWatts = snap.AdapterWatts;
        _cpu.Push(snap.CpuPercent);

        if (snap.GpuAvailable)
        {
            _hasGpu = true;
            if (!float.IsNaN(snap.GpuPercent))
            {
                _gpuMhz = snap.GpuMhz;
                _gpuWatts = snap.GpuWatts;
                _gpu.Push(snap.GpuPercent);
            }
            else
            {
                _gpu.Push(float.NaN);
            }
        }

        if (_hasNpu) _npu.Push(snap.NpuPercent);

        _ramUsedGb = snap.RamUsedGb;
        _ramTotalGb = snap.RamTotalGb;
        _ram.Push(snap.RamPercent);

        if (snap.TempPresent) _hasTemp = true;
        _temp.Push(snap.TempCelsius);

        if (_isOpen && (_hasGpu != hadGpu || _hasTemp != hadTemp))
            ApplyViewLayout(restoreSavedPos: false);
    }

    private void UpdateFooter()
    {
        var st = _store.Current.State;
        string modeKey = st.ActivePerfMode is { } m ? (PerfModeInfo.LocalizationKey(m) ?? "mode.auto") : "mode.auto";
        ModeStatusText.Text = Loc.T(modeKey);
        FooterBattIcon.Glyph = st.IsAcOnline ? "\uEA93" : "\uE83F";
        string pct = st.BatteryPercent is int bp ? $"{bp}%" : "—";
        FooterBattText.Text = st.IsAcOnline && st.AdapterWatts > 0 ? $"{pct} · {st.AdapterWatts} W" : pct;
    }

    private void UpdateVisuals()
    {
        UpdateFooter();

        float curW = _power.Last();
        float curCpu = _cpu.Last();
        float curGpu = _gpu.Last();
        float curNpu = _npu.Last();
        float curRam = _ram.Last();
        float curTemp = _temp.Last();

        string powerText = float.IsNaN(curW) ? Loc.T("monitor.na") : Loc.T("monitor.watts", MathF.Abs(curW));
        string cpuText = FormatPercent(curCpu);
        string gpuText = FormatPercent(curGpu);
        string npuText = FormatPercent(curNpu);
        string ramText = FormatPercent(curRam);
        string tempText = float.IsNaN(curTemp) ? "—" : Loc.T("monitor.temp.c", (int)MathF.Round(curTemp));

        var powerCol = float.IsNaN(curW) ? _powerNa : curW >= 0 ? _powerPos : _powerNeg;
        var tempCol = (!float.IsNaN(curTemp) && curTemp >= 85) ? _tempHot : _tempNorm;

        if (_view == ViewKind.Compact)
        {
            var effMetric = TrayMetricFormat.Available(_compactMetric, _hasGpu, _hasTemp, _hasNpu);
            (FluentRegularIcon icon, string val, MetricColors col) = effMetric switch
            {
                TrayMetric.Cpu => (FluentRegularIcon.DeveloperBoard, $"CPU {cpuText}", _cpuCol),
                TrayMetric.Gpu => (FluentRegularIcon.DesktopPulse, $"GPU {gpuText}", _gpuCol),
                TrayMetric.Npu => (FluentRegularIcon.Sparkle, $"NPU {npuText}", _npuCol),
                TrayMetric.Ram => (FluentRegularIcon.Pulse, $"RAM {ramText}", _ramCol),
                TrayMetric.Temp => (FluentRegularIcon.Temperature, tempText, tempCol),
                _ => (FluentRegularIcon.Gauge, powerText, powerCol),
            };
            CompactIconHost.Content = FluentIcons.CreateRegularIcon(icon, 14, col.Line);
            CompactValueText.Text = val;
            CompactValueText.Foreground = _priBrush;
            CompactViewPanel.Measure(new Windows.Foundation.Size(double.PositiveInfinity, 36));
            double nextW = Math.Clamp(Math.Ceiling(CompactViewPanel.DesiredSize.Width + 4), 104, 212);
            if (Math.Abs(nextW - _lastCompactWidthDip) >= 2.0)
            {
                _lastCompactWidthDip = nextW;
                ApplyViewLayout(restoreSavedPos: false);
            }
            return;
        }

        if (_view == ViewKind.Mini)
        {
            float pScale = MathF.Max(15f, _power.PeakAbs(20f) * 1.15f);
            UpdateChip(_powerChip, powerText, powerCol.Line, float.IsNaN(curW) ? 0 : MathF.Abs(curW) / pScale);
            UpdateChip(_cpuChip, cpuText, _cpuCol.Line, float.IsNaN(curCpu) ? 0 : curCpu / 100f);
            if (_hasGpu) UpdateChip(_gpuChip, gpuText, _gpuCol.Line, float.IsNaN(curGpu) ? 0 : curGpu / 100f);
            if (_hasNpu) UpdateChip(_npuChip, npuText, _npuCol.Line, float.IsNaN(curNpu) ? 0 : curNpu / 100f);
            UpdateChip(_ramChip, ramText, _ramCol.Line, float.IsNaN(curRam) ? 0 : curRam / 100f);
            if (_hasTemp) UpdateChip(_tempChip, tempText, tempCol.Line, float.IsNaN(curTemp) ? 0 : curTemp / 100f);
            return;
        }

        float pPeak = MathF.Max(15f, _power.PeakAbs(20f) * 1.15f);
        string powerDetail = _adapterWatts > 0 ? $"{powerText} · {Loc.T("monitor.adapter", _adapterWatts)}" : powerText;
        UpdateRow(_powerRow, powerDetail, $"{Loc.T("monitor.power")}: {powerDetail} (0–{Math.Ceiling(pPeak):0} W)", _power, pPeak, powerCol, absValues: true);
        UpdateRow(_cpuRow, cpuText, $"CPU: {cpuText} (0–100%)", _cpu, 100f, _cpuCol);

        if (_hasGpu)
        {
            string gpuDetail = _gpuMhz > 0 ? $"{gpuText} · {Loc.T("monitor.gpu.sub", _gpuMhz, _gpuWatts)}" : gpuText;
            UpdateRow(_gpuRow, gpuDetail, $"GPU: {gpuDetail} (0–100%)", _gpu, 100f, _gpuCol);
        }
        if (_hasNpu)
            UpdateRow(_npuRow, npuText, $"NPU: {npuText} (0–100%)", _npu, 100f, _npuCol);

        string ramDetail = _ramTotalGb > 0 ? $"{ramText} ({Loc.T("monitor.ram.of", _ramUsedGb, _ramTotalGb)})" : ramText;
        UpdateRow(_ramRow, ramDetail, $"RAM: {ramDetail} (0–100%)", _ram, 100f, _ramCol);

        if (_hasTemp)
            UpdateRow(_tempRow, tempText, $"{Loc.T("monitor.temp")}: {tempText} (0–100°C)", _temp, 100f, tempCol);
    }

    private static MetricRowHandles CreateMetricRow()
    {
        var canvas = new Canvas
        {
            Width = ThumbInnerW,
            Height = ThumbInnerH,
            Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, ThumbInnerW, ThumbInnerH) },
        };

        // Faint classic Windows 11 Task Manager inner grid lines (2 horizontal, 3 vertical)
        var gridLines = new Line[5];
        for (int i = 0; i < 2; i++)
        {
            double y = Math.Round(ThumbInnerH * (i + 1) / 3.0) + 0.5;
            var gl = new Line { X1 = 0, X2 = ThumbInnerW, Y1 = y, Y2 = y, StrokeThickness = 0.75 };
            gridLines[i] = gl;
            canvas.Children.Add(gl);
        }
        for (int i = 0; i < 3; i++)
        {
            double x = Math.Round(ThumbInnerW * (i + 1) / 4.0) + 0.5;
            var gl = new Line { X1 = x, X2 = x, Y1 = 0, Y2 = ThumbInnerH, StrokeThickness = 0.75 };
            gridLines[2 + i] = gl;
            canvas.Children.Add(gl);
        }

        var fill = new Polygon();
        var line = new Polyline { StrokeThickness = 1.25, StrokeLineJoin = PenLineJoin.Round };
        canvas.Children.Add(fill);
        canvas.Children.Add(line);

        var thumbBox = new Border
        {
            Width = ThumbOuterW,
            Height = ThumbOuterH,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Child = canvas,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var nameText = new TextBlock
        {
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var detailText = new TextBlock
        {
            Text = "—",
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Typography.SetNumeralAlignment(detailText, FontNumeralAlignment.Tabular);

        var textStack = new StackPanel
        {
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { nameText, detailText },
        };
        Grid.SetColumn(textStack, 1);

        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
            ColumnSpacing = 11,
            Children = { thumbBox, textStack },
        };

        var root = new Border
        {
            Padding = new Thickness(6, 5, 8, 5),
            CornerRadius = new CornerRadius(6),
            Background = TransparentBrush,
            Child = grid,
        };

        return new MetricRowHandles
        {
            Root = root,
            ThumbBox = thumbBox,
            NameText = nameText,
            DetailText = detailText,
            ChartCanvas = canvas,
            GridLines = gridLines,
            Line = line,
            Fill = fill,
        };
    }

    private static MiniChipHandles CreateMiniChip()
    {
        var lbl = new TextBlock
        {
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var val = new TextBlock
        {
            Text = "—",
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        Typography.SetNumeralAlignment(val, FontNumeralAlignment.Tabular);

        var barFill = new Border { Height = 2.5, CornerRadius = new CornerRadius(1.25), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        var barTrack = new Border { Height = 2.5, CornerRadius = new CornerRadius(1.25), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(2, 4, 2, 0), Child = barFill };

        var sp = new StackPanel
        {
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Children = { lbl, val, barTrack },
        };
        var root = new Border
        {
            Padding = new Thickness(8, 7, 8, 6),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Child = sp,
        };
        return new MiniChipHandles { Root = root, LabelText = lbl, ValueText = val, BarTrack = barTrack, BarFill = barFill };
    }

    private void UpdateChip(MiniChipHandles chip, string valText, SolidColorBrush accent, float ratio)
    {
        chip.ValueText.Text = valText;
        chip.ValueText.Foreground = _priBrush;
        chip.BarFill.Background = accent;
        double trackW = chip.BarTrack.ActualWidth > 0 ? chip.BarTrack.ActualWidth : 60;
        chip.BarFill.Width = Math.Clamp(ratio, 0f, 1f) * trackW;
    }

    private static void UpdateRow(
        MetricRowHandles row,
        string detailText,
        string tooltip,
        MetricHistory series,
        float maxScale,
        MetricColors colors,
        bool absValues = false)
    {
        row.DetailText.Text = detailText;
        if (!string.Equals(row.LastTooltip, tooltip, StringComparison.Ordinal))
        {
            row.LastTooltip = tooltip;
            ToolTipService.SetToolTip(row.Root, tooltip);
        }

        row.ThumbBox.BorderBrush = colors.ThumbBorder;
        foreach (var gl in row.GridLines)
            gl.Stroke = colors.GridLine;
        row.Line.Stroke = colors.Line;
        row.Fill.Fill = colors.Fill;

        row.Line.Points.Clear();
        row.Fill.Points.Clear();
        if (series.Count < 2) return;

        double firstX = -1, lastX = -1;
        int startOffset = Math.Max(0, HistoryCapacity - series.Count);

        for (int i = 0; i < series.Count; i++)
        {
            float v = series[i];
            if (float.IsNaN(v)) continue;

            double x = ThumbInnerW * (startOffset + i) / (HistoryCapacity - 1);
            double norm = Math.Clamp((absValues ? MathF.Abs(v) : v) / maxScale, 0, 1);
            double y = ThumbInnerH - 1.5 - norm * (ThumbInnerH - 3.0);

            var pt = new Windows.Foundation.Point(x, y);
            row.Line.Points.Add(pt);
            row.Fill.Points.Add(pt);

            if (firstX < 0) firstX = x;
            lastX = x;
        }

        if (row.Fill.Points.Count >= 2 && firstX >= 0 && lastX >= firstX)
        {
            row.Fill.Points.Add(new Windows.Foundation.Point(lastX, ThumbInnerH));
            row.Fill.Points.Add(new Windows.Foundation.Point(firstX, ThumbInnerH));
        }
        else
        {
            row.Fill.Points.Clear();
        }
    }

    private static string FormatPercent(float v) => float.IsNaN(v) ? "—" : $"{Math.Clamp(v, 0f, 100f):0}%";

    private static bool IsInsideButton(DependencyObject? src)
    {
        while (src is not null)
        {
            if (src is ButtonBase) return true;
            src = VisualTreeHelper.GetParent(src);
        }
        return false;
    }

    private void OnDragPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
        if (!e.GetCurrentPoint(RootBorder).Properties.IsLeftButtonPressed) return;

        _animator.Stop();
        _dragging = true;
        WindowInterop.GetCursorPos(out _dragStartCursor);
        _dragStartWinPos = _appWindow.Position;
        RootBorder.CapturePointer(e.Pointer);
    }

    private void OnDragPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        WindowInterop.GetCursorPos(out var cur);
        _appWindow.Move(new Windows.Graphics.PointInt32(
            _dragStartWinPos.X + (cur.X - _dragStartCursor.X),
            _dragStartWinPos.Y + (cur.Y - _dragStartCursor.Y)));
    }

    private void OnDragPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        RootBorder.ReleasePointerCapture(e.Pointer);
    }

    private void OnRootRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        MonitorContextMenu.Items.Clear();

        // Direct view radio items
        foreach (var (vk, lbl) in new[] { (ViewKind.Full, "Full (sparklines)"), (ViewKind.Mini, "Mini (3×2 tiles)"), (ViewKind.Compact, "Compact (pill)") })
        {
            var target = vk;
            var item = new RadioMenuFlyoutItem { Text = lbl, GroupName = "MonitorView", IsChecked = _view == vk };
            item.Click += (_, _) => SwitchToView(target);
            MonitorContextMenu.Items.Add(item);
        }

        // Compact metric submenu
        var metricSub = new MenuFlyoutSubItem { Text = "Compact metric" };
        foreach (var m in new[] { TrayMetric.Power, TrayMetric.Cpu, TrayMetric.Gpu, TrayMetric.Npu, TrayMetric.Ram, TrayMetric.Temp })
        {
            if (m == TrayMetric.Gpu && !_hasGpu) continue;
            if (m == TrayMetric.Npu && !_hasNpu) continue;
            if (m == TrayMetric.Temp && !_hasTemp) continue;

            var metric = m;
            var item = new RadioMenuFlyoutItem
            {
                Text = Loc.T("traymetric." + TrayMetricFormat.Key(m)),
                GroupName = "CompactMetric",
                IsChecked = _compactMetric == m,
            };
            item.Click += (_, _) =>
            {
                _compactMetric = metric;
                _uiPrefs.SetMonitorCompactMetric(TrayMetricFormat.Key(metric));
                UpdateVisuals();
            };
            metricSub.Items.Add(item);
        }
        MonitorContextMenu.Items.Add(metricSub);

        // Refresh interval submenu
        var rateSub = new MenuFlyoutSubItem { Text = "Refresh rate" };
        foreach (var (ms, lbl) in new[] { (500, "0.5 s"), (1000, "1 s"), (2000, "2 s") })
        {
            int targetMs = ms;
            var item = new RadioMenuFlyoutItem { Text = lbl, GroupName = "RefreshRate", IsChecked = _intervalMs == ms };
            item.Click += (_, _) => SetRefreshInterval(targetMs);
            rateSub.Items.Add(item);
        }
        MonitorContextMenu.Items.Add(rateSub);

        MonitorContextMenu.Items.Add(new MenuFlyoutSeparator());

        var pinItem = new ToggleMenuFlyoutItem { Text = "Always on top", IsChecked = _alwaysOnTop };
        pinItem.Click += (_, _) => SetAlwaysOnTop(!_alwaysOnTop);
        MonitorContextMenu.Items.Add(pinItem);

        var ghostItem = new ToggleMenuFlyoutItem { Text = "Click-through (undo from tray)", IsChecked = _clickThrough };
        ghostItem.Click += (_, _) => SetClickThrough(!_clickThrough);
        MonitorContextMenu.Items.Add(ghostItem);

        MonitorContextMenu.Items.Add(new MenuFlyoutSeparator());

        if (_openQuickSettings is not null)
        {
            var qsItem = new MenuFlyoutItem { Text = ForkLoc.T("ext.home.quickpanel") };
            qsItem.Click += (_, _) => _openQuickSettings();
            MonitorContextMenu.Items.Add(qsItem);
        }
        if (_openSettings is not null)
        {
            var setItem = new MenuFlyoutItem { Text = Loc.T("menu.settings") };
            setItem.Click += (_, _) => _openSettings();
            MonitorContextMenu.Items.Add(setItem);
        }

        var closeItem = new MenuFlyoutItem { Text = Loc.T("panel.close") };
        closeItem.Click += (_, _) => HideWidget();
        MonitorContextMenu.Items.Add(closeItem);
    }

    private void OnRootDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
        CycleView();
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            HideWidget();
            return;
        }
        bool ctrl = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
        if (ctrl)
        {
            if (e.Key == VirtualKey.Number1) { e.Handled = true; SwitchToView(ViewKind.Full); }
            else if (e.Key == VirtualKey.Number2) { e.Handled = true; SwitchToView(ViewKind.Mini); }
            else if (e.Key == VirtualKey.Number3) { e.Handled = true; SwitchToView(ViewKind.Compact); }
        }
    }

    private void OnPinClicked(object sender, RoutedEventArgs e) => SetAlwaysOnTop(!_alwaysOnTop);
    private void OnCycleViewClicked(object sender, RoutedEventArgs e) => CycleView();
    private void OnCloseClicked(object sender, RoutedEventArgs e) => HideWidget();
}

using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using XiControl.Contracts;
using XiControl.Extensions;
using XiControl.Host;
using XiControl.Localization;
using XiControl.SystemIntegration;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Monitor;

/// <summary>
/// Flicker-free draggable Windows 11 frosted acrylic Hardware Monitor widget with exact measured window sizing
/// (eliminating bottom clipping), compact Full sparkline view, 3×2 Medium tile grid, and Compact pill mode.
/// </summary>
public sealed partial class MonitorWindow : Window
{
    private enum ViewKind { Full, Mini, Compact }

    private const int HistoryCapacity = 90;
    private const double ChartWidthDip = 304;
    private const double ChartHeightDip = 20;
    private const long StaleMs = 5000;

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

    private sealed class MetricCardHandles
    {
        public required Border Root;
        public required TextBlock NameText;
        public required TextBlock SubText;
        public required TextBlock ValueText;
        public required Polyline Line;
        public required Polygon Fill;
    }

    private sealed class MiniChipHandles
    {
        public required Border Root;
        public required TextBlock LabelText;
        public required TextBlock ValueText;
    }

    private readonly IHardwareBackend _backend;
    private readonly DeviceStateStore _store;
    private readonly UiPreferencesService _uiPrefs;
    private readonly AppWindow _appWindow;
    private readonly FluentAcrylicController _acrylic;
    private readonly HwndSlideAnimator _animator;
    private readonly bool _hasNpu;
    private IDisposable? _telemetrySub;

    private readonly MetricHistory _power = new();
    private readonly MetricHistory _cpu = new();
    private readonly MetricHistory _gpu = new();
    private readonly MetricHistory _npu = new();
    private readonly MetricHistory _ram = new();
    private readonly MetricHistory _temp = new();

    private readonly MetricCardHandles _powerCard, _cpuCard, _gpuCard, _npuCard, _ramCard, _tempCard;
    private readonly MiniChipHandles _powerChip, _cpuChip, _gpuChip, _npuChip, _ramChip, _tempChip;

    private SolidColorBrush _powerNaFg = new(), _powerNaFill = new();
    private SolidColorBrush _powerPosFg = new(), _powerPosFill = new();
    private SolidColorBrush _powerNegFg = new(), _powerNegFill = new();
    private SolidColorBrush _cpuFg = new(), _cpuFill = new();
    private SolidColorBrush _gpuFg = new(), _gpuFill = new();
    private SolidColorBrush _npuFg = new(), _npuFill = new();
    private SolidColorBrush _ramFg = new(), _ramFill = new();
    private SolidColorBrush _tempNormFg = new(), _tempNormFill = new();
    private SolidColorBrush _tempHotFg = new(), _tempHotFill = new();
    private string? _appliedThemeKey;

    private bool _hasGpu;
    private bool _hasTemp;
    private float _gpuMhz, _gpuWatts;
    private float _ramUsedGb, _ramTotalGb;
    private int _adapterWatts;

    private ViewKind _view;
    private TrayMetric _compactMetric;
    private bool _isDark = true;
    private bool _isOpen;
    private bool _allowClose;

    private bool _dragging;
    private WindowInterop.POINT _dragStartCursor;
    private Windows.Graphics.PointInt32 _dragStartWinPos;

    public bool IsWidgetVisible => _isOpen;

    public MonitorWindow(
        IHardwareBackend backend,
        DeviceStateStore store,
        UiPreferencesService uiPrefs)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _uiPrefs = uiPrefs ?? throw new ArgumentNullException(nameof(uiPrefs));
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

        _powerCard = CreateMetricCard();
        _cpuCard = CreateMetricCard();
        _gpuCard = CreateMetricCard();
        _npuCard = CreateMetricCard();
        _ramCard = CreateMetricCard();
        _tempCard = CreateMetricCard();

        FullViewPanel.Children.Add(_powerCard.Root);
        FullViewPanel.Children.Add(_cpuCard.Root);
        FullViewPanel.Children.Add(_gpuCard.Root);
        FullViewPanel.Children.Add(_npuCard.Root);
        FullViewPanel.Children.Add(_ramCard.Root);
        FullViewPanel.Children.Add(_tempCard.Root);

        _powerChip = CreateMiniChip("PWR");
        _cpuChip = CreateMiniChip("CPU");
        _gpuChip = CreateMiniChip("GPU");
        _npuChip = CreateMiniChip("NPU");
        _ramChip = CreateMiniChip("RAM");
        _tempChip = CreateMiniChip("TMP");

        MiniChipsGrid.Children.Add(_powerChip.Root);
        MiniChipsGrid.Children.Add(_cpuChip.Root);
        MiniChipsGrid.Children.Add(_gpuChip.Root);
        MiniChipsGrid.Children.Add(_npuChip.Root);
        MiniChipsGrid.Children.Add(_ramChip.Root);
        MiniChipsGrid.Children.Add(_tempChip.Root);

        ApplyTheme();

        _store.Changed += OnStoreChanged;

        _appWindow.Closing += (_, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            HideWidget();
        };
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

        ApplyViewLayout(restoreSavedPos: !wasOpen, animateEntrance: !wasOpen);
        UpdateVisuals();

        _isOpen = true;
        _appWindow.Show();
        Activate();

        _telemetrySub ??= _backend.SubscribeTelemetry(
            "MonitorWindow",
            TelemetryFields.MonitorAll,
            TimeSpan.FromMilliseconds(1000),
            OnTelemetrySnapshot);
    }

    private void OnStoreChanged(BackendSnapshot snap, SnapshotChangeFlags flags)
    {
        if (_allowClose) return;
        if ((flags & SnapshotChangeFlags.Capabilities) != 0)
            OnDisplaySettingsChanged();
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
        var (cx, cy) = WindowInterop.ClampToVisibleMonitor(pos.X, targetY, _animator.CurrentWidthPx > 0 ? _animator.CurrentWidthPx : _appWindow.Size.Width, _animator.CurrentHeightPx > 0 ? _animator.CurrentHeightPx : _appWindow.Size.Height);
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
        ToolTipService.SetToolTip(CycleViewButton, Loc.T("monitor.view"));
        ToolTipService.SetToolTip(CloseButton, Loc.T("panel.close"));
        ToolTipService.SetToolTip(CompactViewPanel, Loc.T("monitor.compact.tip"));

        _powerCard.NameText.Text = Loc.T("monitor.power");
        _cpuCard.NameText.Text = "CPU";
        _gpuCard.NameText.Text = "GPU";
        _npuCard.NameText.Text = "NPU";
        _ramCard.NameText.Text = "RAM";
        _tempCard.NameText.Text = Loc.T("monitor.temp");
    }

    public void ApplyTheme()
    {
        bool nextDark = ThemeService.ResolveFlyoutIsDark(_store.Current.Config.FlyoutTheme);
        string key = nextDark.ToString();
        if (key == _appliedThemeKey)
        {
            RefreshLocalizedLabels();
            return;
        }
        _appliedThemeKey = key;
        _isDark = nextDark;
        _acrylic.SetTheme(_isDark);
        ThemeService.ApplyToWindow(this, RootBorder, _appWindow, _isDark);

        RootBorder.BorderBrush = new SolidColorBrush(_isDark
            ? Windows.UI.Color.FromArgb(42, 255, 255, 255)
            : Windows.UI.Color.FromArgb(24, 0, 0, 0));

        var pri = new SolidColorBrush(_isDark
            ? Windows.UI.Color.FromArgb(255, 243, 243, 245)
            : Windows.UI.Color.FromArgb(255, 24, 24, 26));
        var sec = new SolidColorBrush(_isDark
            ? Windows.UI.Color.FromArgb(185, 200, 200, 208)
            : Windows.UI.Color.FromArgb(185, 90, 90, 96));
        var cardBg = new SolidColorBrush(_isDark
            ? Windows.UI.Color.FromArgb(20, 255, 255, 255)
            : Windows.UI.Color.FromArgb(145, 255, 255, 255));
        var cardBorder = new SolidColorBrush(_isDark
            ? Windows.UI.Color.FromArgb(22, 255, 255, 255)
            : Windows.UI.Color.FromArgb(20, 0, 0, 0));

        static (SolidColorBrush Fg, SolidColorBrush Fill) Pair(Windows.UI.Color c) =>
            (new SolidColorBrush(c), new SolidColorBrush(Windows.UI.Color.FromArgb(34, c.R, c.G, c.B)));

        (_powerNaFg, _powerNaFill) = Pair(_isDark ? Windows.UI.Color.FromArgb(255, 165, 170, 180) : Windows.UI.Color.FromArgb(255, 95, 100, 110));
        (_powerPosFg, _powerPosFill) = Pair(_isDark ? Windows.UI.Color.FromArgb(255, 52, 199, 89) : Windows.UI.Color.FromArgb(255, 16, 137, 62));
        (_powerNegFg, _powerNegFill) = Pair(_isDark ? Windows.UI.Color.FromArgb(255, 255, 159, 10) : Windows.UI.Color.FromArgb(255, 202, 100, 0));
        (_cpuFg, _cpuFill) = Pair(_isDark ? Windows.UI.Color.FromArgb(255, 96, 180, 255) : Windows.UI.Color.FromArgb(255, 0, 103, 192));
        (_gpuFg, _gpuFill) = Pair(_isDark ? Windows.UI.Color.FromArgb(255, 255, 208, 70) : Windows.UI.Color.FromArgb(255, 184, 120, 0));
        (_npuFg, _npuFill) = Pair(_isDark ? Windows.UI.Color.FromArgb(255, 77, 196, 184) : Windows.UI.Color.FromArgb(255, 0, 130, 114));
        (_ramFg, _ramFill) = Pair(_isDark ? Windows.UI.Color.FromArgb(255, 186, 158, 235) : Windows.UI.Color.FromArgb(255, 116, 77, 169));
        (_tempNormFg, _tempNormFill) = Pair(_isDark ? Windows.UI.Color.FromArgb(255, 255, 120, 105) : Windows.UI.Color.FromArgb(255, 196, 58, 43));
        (_tempHotFg, _tempHotFill) = Pair(Windows.UI.Color.FromArgb(255, 232, 58, 78));

        HeaderIcon.Foreground = pri;
        TitleText.Foreground = pri;
        CycleIcon.Foreground = pri;
        CloseIcon.Foreground = pri;

        foreach (var c in new[] { _powerCard, _cpuCard, _gpuCard, _npuCard, _ramCard, _tempCard })
        {
            c.Root.Background = cardBg;
            c.Root.BorderBrush = cardBorder;
            c.NameText.Foreground = pri;
            c.SubText.Foreground = sec;
        }

        foreach (var chip in new[] { _powerChip, _cpuChip, _gpuChip, _npuChip, _ramChip, _tempChip })
        {
            chip.Root.Background = cardBg;
            chip.Root.BorderBrush = cardBorder;
            chip.LabelText.Foreground = sec;
        }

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

    private void CycleView()
    {
        _view = _view switch
        {
            ViewKind.Full => ViewKind.Mini,
            ViewKind.Mini => ViewKind.Compact,
            _ => ViewKind.Full,
        };
        _uiPrefs.SetMonitorView(_view switch
        {
            ViewKind.Mini => "mini",
            ViewKind.Compact => "power",
            _ => null,
        });
        ApplyViewLayout(restoreSavedPos: false);
        UpdateVisuals();
    }

    private void ApplyViewLayout(bool restoreSavedPos, bool animateEntrance = false)
    {
        HeaderBar.Visibility = _view == ViewKind.Compact ? Visibility.Collapsed : Visibility.Visible;
        FullViewPanel.Visibility = _view == ViewKind.Full ? Visibility.Visible : Visibility.Collapsed;
        MiniViewPanel.Visibility = _view == ViewKind.Mini ? Visibility.Visible : Visibility.Collapsed;
        CompactViewPanel.Visibility = _view == ViewKind.Compact ? Visibility.Visible : Visibility.Collapsed;

        _gpuCard.Root.Visibility = _hasGpu ? Visibility.Visible : Visibility.Collapsed;
        _npuCard.Root.Visibility = _hasNpu ? Visibility.Visible : Visibility.Collapsed;
        _tempCard.Root.Visibility = _hasTemp ? Visibility.Visible : Visibility.Collapsed;

        // Pack visible mini chips cleanly into the 3x2 grid with zero gaps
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

        double wDip = _view switch
        {
            ViewKind.Mini => 304,
            ViewKind.Compact => 152,
            _ => 348,
        };

        // Measure exact intrinsic content height so the bottom is NEVER clipped!
        RootBorder.Measure(new Windows.Foundation.Size(wDip, double.PositiveInfinity));
        double measuredH = RootBorder.DesiredSize.Height;
        int fullRows = 3 + (_hasGpu ? 1 : 0) + (_hasNpu ? 1 : 0) + (_hasTemp ? 1 : 0);
        int miniRows = (int)Math.Ceiling(miniChips.Count / 3.0);
        double fallbackH = _view switch
        {
            ViewKind.Compact => 46,
            ViewKind.Mini => 40 + miniRows * 48 + Math.Max(0, miniRows - 1) * 6 + 12,
            _ => 40 + fullRows * 52 + Math.Max(0, fullRows - 1) * 5 + 14,
        };
        double hDip = Math.Ceiling(Math.Max(measuredH + 2, fallbackH));

        double scale = WindowInterop.GetDpiScale(this);
        int wPx = (int)Math.Round(wDip * scale);
        int hPx = (int)Math.Round(hDip * scale);

        if (restoreSavedPos && _uiPrefs.MonitorPosition is (int sx, int sy))
        {
            var (cx, cy) = WindowInterop.ClampToVisibleMonitor(sx, sy, wPx, hPx);
            if (cx != sx || cy != sy)
                _uiPrefs.SetMonitorPosition(cx, cy);

            if (animateEntrance)
            {
                int offsetPx = (int)Math.Round(16 * scale);
                _animator.SlideY(cx, cy + offsetPx, cy, wPx, hPx, durationMs: 190, easeOut: true);
            }
            else
            {
                _animator.SetPositionAndSize(cx, cy, wPx, hPx);
            }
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

        if (_hasNpu)
            _npu.Push(snap.NpuPercent);

        _ramUsedGb = snap.RamUsedGb;
        _ramTotalGb = snap.RamTotalGb;
        _ram.Push(snap.RamPercent);

        if (snap.TempPresent)
            _hasTemp = true;
        _temp.Push(snap.TempCelsius);

        if (_isOpen && (_hasGpu != hadGpu || _hasTemp != hadTemp))
            ApplyViewLayout(restoreSavedPos: false);
    }

    private void UpdateVisuals()
    {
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

        var (powerFg, powerFill) = float.IsNaN(curW)
            ? (_powerNaFg, _powerNaFill)
            : curW >= 0 ? (_powerPosFg, _powerPosFill) : (_powerNegFg, _powerNegFill);
        var (tempFg, tempFill) = (!float.IsNaN(curTemp) && curTemp >= 85)
            ? (_tempHotFg, _tempHotFill)
            : (_tempNormFg, _tempNormFill);

        if (_view == ViewKind.Compact)
        {
            var effMetric = TrayMetricFormat.Available(_compactMetric, _hasGpu, _hasTemp, _hasNpu);
            (string glyph, string val, SolidColorBrush brush) = effMetric switch
            {
                TrayMetric.Cpu => ("\uE950", $"CPU {cpuText}", _cpuFg),
                TrayMetric.Gpu => ("\uE7F4", $"GPU {gpuText}", _gpuFg),
                TrayMetric.Npu => ("\uE9F5", $"NPU {npuText}", _npuFg),
                TrayMetric.Ram => ("\uE9D9", $"RAM {ramText}", _ramFg),
                TrayMetric.Temp => ("\uE9CA", tempText, tempFg),
                _ => ("\uE945", powerText, powerFg),
            };
            CompactGlyph.Glyph = glyph;
            CompactGlyph.Foreground = brush;
            CompactValueText.Text = val;
            CompactValueText.Foreground = brush;
            return;
        }

        if (_view == ViewKind.Mini)
        {
            UpdateChip(_powerChip, powerText, powerFg);
            UpdateChip(_cpuChip, cpuText, _cpuFg);
            if (_hasGpu) UpdateChip(_gpuChip, gpuText, _gpuFg);
            if (_hasNpu) UpdateChip(_npuChip, npuText, _npuFg);
            UpdateChip(_ramChip, ramText, _ramFg);
            if (_hasTemp) UpdateChip(_tempChip, tempText, tempFg);
            return;
        }

        string? powerSub = _adapterWatts > 0 ? Loc.T("monitor.adapter", _adapterWatts) : null;
        UpdateCard(_powerCard, powerText, powerSub, _power, 65f, powerFg, powerFill, absValues: true);
        UpdateCard(_cpuCard, cpuText, null, _cpu, 100f, _cpuFg, _cpuFill);

        if (_hasGpu)
        {
            string? gpuSub = _gpuMhz > 0 ? Loc.T("monitor.gpu.sub", _gpuMhz, _gpuWatts) : null;
            UpdateCard(_gpuCard, gpuText, gpuSub, _gpu, 100f, _gpuFg, _gpuFill);
        }

        if (_hasNpu)
            UpdateCard(_npuCard, npuText, null, _npu, 100f, _npuFg, _npuFill);

        string? ramSub = _ramTotalGb > 0 ? Loc.T("monitor.ram.of", _ramUsedGb, _ramTotalGb) : null;
        UpdateCard(_ramCard, ramText, ramSub, _ram, 100f, _ramFg, _ramFill);

        if (_hasTemp)
            UpdateCard(_tempCard, tempText, null, _temp, 100f, tempFg, tempFill);
    }

    private static MetricCardHandles CreateMetricCard()
    {
        var grid = new Grid { RowDefinitions = { new RowDefinition(), new RowDefinition() }, RowSpacing = 3 };

        var top = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };

        var leftStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var nameText = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var subText = new TextBlock { FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        leftStack.Children.Add(nameText);
        leftStack.Children.Add(subText);
        Grid.SetColumn(leftStack, 0);
        top.Children.Add(leftStack);

        var valText = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(valText, 1);
        top.Children.Add(valText);

        Grid.SetRow(top, 0);
        grid.Children.Add(top);

        var canvas = new Canvas
        {
            Width = ChartWidthDip,
            Height = ChartHeightDip,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        var fill = new Polygon();
        var line = new Polyline { StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round };
        canvas.Children.Add(fill);
        canvas.Children.Add(line);
        Grid.SetRow(canvas, 1);
        grid.Children.Add(canvas);

        var root = new Border
        {
            Padding = new Thickness(10, 4, 10, 5),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = grid,
        };

        return new MetricCardHandles
        {
            Root = root,
            NameText = nameText,
            SubText = subText,
            ValueText = valText,
            Line = line,
            Fill = fill,
        };
    }

    private static MiniChipHandles CreateMiniChip(string label)
    {
        var lbl = new TextBlock { Text = label, FontSize = 10, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        var val = new TextBlock { Text = "—", FontSize = 13.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        var sp = new StackPanel
        {
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { lbl, val },
        };
        var root = new Border
        {
            Padding = new Thickness(8, 6, 8, 6),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = sp,
        };
        return new MiniChipHandles { Root = root, LabelText = lbl, ValueText = val };
    }

    private static void UpdateChip(MiniChipHandles chip, string valText, SolidColorBrush fg)
    {
        chip.ValueText.Text = valText;
        chip.ValueText.Foreground = fg;
    }

    private static void UpdateCard(
        MetricCardHandles card,
        string valueText,
        string? subText,
        MetricHistory series,
        float maxScale,
        SolidColorBrush fgBrush,
        SolidColorBrush fillBrush,
        bool absValues = false)
    {
        card.ValueText.Text = valueText;
        card.ValueText.Foreground = fgBrush;

        if (!string.IsNullOrEmpty(subText))
        {
            card.SubText.Text = subText;
            card.SubText.Visibility = Visibility.Visible;
        }
        else
        {
            card.SubText.Visibility = Visibility.Collapsed;
        }

        card.Line.Stroke = fgBrush;
        card.Fill.Fill = fillBrush;

        card.Line.Points.Clear();
        card.Fill.Points.Clear();

        if (series.Count < 2) return;

        float effMax = maxScale;
        if (absValues)
        {
            float peak = series.PeakAbs(20f);
            effMax = MathF.Max(15f, peak * 1.15f);
        }

        double firstX = -1, lastX = -1;
        int startOffset = Math.Max(0, HistoryCapacity - series.Count);

        for (int i = 0; i < series.Count; i++)
        {
            float v = series[i];
            if (float.IsNaN(v)) continue;

            double x = ChartWidthDip * (startOffset + i) / (HistoryCapacity - 1);
            double norm = Math.Clamp((absValues ? MathF.Abs(v) : v) / effMax, 0, 1);
            double y = ChartHeightDip - 2 - norm * (ChartHeightDip - 4);

            var pt = new Windows.Foundation.Point(x, y);
            card.Line.Points.Add(pt);
            card.Fill.Points.Add(pt);

            if (firstX < 0) firstX = x;
            lastX = x;
        }

        if (card.Fill.Points.Count >= 2 && firstX >= 0 && lastX >= firstX)
        {
            card.Fill.Points.Add(new Windows.Foundation.Point(lastX, ChartHeightDip - 1));
            card.Fill.Points.Add(new Windows.Foundation.Point(firstX, ChartHeightDip - 1));
        }
        else
        {
            card.Fill.Points.Clear();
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
        CompactMetricMenu.Items.Clear();

        foreach (var m in new[] { TrayMetric.Power, TrayMetric.Cpu, TrayMetric.Gpu, TrayMetric.Npu, TrayMetric.Ram, TrayMetric.Temp })
        {
            if (m == TrayMetric.Gpu && !_hasGpu) continue;
            if (m == TrayMetric.Npu && !_hasNpu) continue;
            if (m == TrayMetric.Temp && !_hasTemp) continue;

            var metric = m;
            var item = new ToggleMenuFlyoutItem
            {
                Text = Loc.T("traymetric." + TrayMetricFormat.Key(m)),
                IsChecked = _compactMetric == m,
            };
            item.Click += (_, _) =>
            {
                _compactMetric = metric;
                _uiPrefs.SetMonitorCompactMetric(TrayMetricFormat.Key(metric));
                UpdateVisuals();
            };
            CompactMetricMenu.Items.Add(item);
        }

        CompactMetricMenu.Items.Add(new MenuFlyoutSeparator());
        var switchItem = new MenuFlyoutItem { Text = Loc.T("monitor.view") };
        switchItem.Click += (_, _) => CycleView();
        CompactMetricMenu.Items.Add(switchItem);

        var closeItem = new MenuFlyoutItem { Text = Loc.T("panel.close") };
        closeItem.Click += (_, _) => HideWidget();
        CompactMetricMenu.Items.Add(closeItem);
    }

    private void OnRootDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
        CycleView();
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            e.Handled = true;
            HideWidget();
        }
    }

    private void OnCycleViewClicked(object sender, RoutedEventArgs e) => CycleView();
    private void OnCloseClicked(object sender, RoutedEventArgs e) => HideWidget();
}

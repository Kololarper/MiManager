using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using XiControl.Contracts;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.WinUI.Controls.Reorder;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.QuickPanel;

/// <summary>
/// Modular Windows 11 Quick Settings flyout shell:
/// - Refined frosted <see cref="FluentAcrylicController"/> backdrop
/// - Unified full-<c>HWND</c> taskbar slide-up &amp; slide-down (<see cref="HwndSlideAnimator"/>)
/// - Bottom-anchored dual-layer normal ↔ edit mode height morphing
/// - Delegates palette, state/telemetry, module rendering, and drag-and-drop to focused collaborators.
/// </summary>
public sealed partial class QuickPanelWindow : Window
{
    private const double NormalWidthDip = 364;
    private const int FlyoutMarginDip = 12;

    private readonly IShellNavigator _navigator;
    private readonly AppWindow _appWindow;
    private readonly FluentAcrylicController _acrylic;
    private readonly HwndSlideAnimator _animator;
    private readonly QuickPanelPalette _palette = new();
    private readonly QuickPanelViewModel _vm;
    private readonly QuickPanelModuleRenderer _renderer;
    private readonly CanvasReorderController _reorder;

    private volatile bool _isOpen;
    private bool _isClosing;
    private volatile bool _editMode;
    private volatile bool _allowClose;
    private int _animSeq;
    private int _editTransitionSeq;
    private Storyboard? _editStoryboard;

    private string? _builtLayoutKey;
    private double _activeScale = 1.0;
    private double _appliedBorderDip = -1;
    private bool _pendingLayoutRebuild;
    private bool _normalLayerDirty = true;

    private Brush? _drawerNormalBg;
    private Brush? _drawerNormalBorder;

    private int _lastX;
    private int _lastExitY;
    private int _lastWidthPx;
    private int _lastHeightPx;
    private int _anchorBottomY;
    private bool _anchorIsTop;
    private nint _lastMonitor;
    private long _lastDeactivatedTick;

    public bool IsFlyoutVisible => _isOpen;
    private double ActiveWidthDip => NormalWidthDip;

    public QuickPanelWindow(
        IHardwareBackend backend,
        DeviceStateStore store,
        UiPreferencesService uiPrefs,
        IShellNavigator navigator)
    {
        _navigator = navigator ?? throw new ArgumentNullException(nameof(navigator));
        InitializeComponent();

        _appWindow = WindowInterop.GetAppWindow(this);
        WindowInterop.MakeBorderlessFlyout(this);
        _animator = new HwndSlideAnimator(this, RootBorder, SyncRootBorderBoundsPx);

        _vm = new QuickPanelViewModel(backend, store, uiPrefs, DispatcherQueue);
        _reorder = new CanvasReorderController
        {
            OverlayCanvas = DragOverlayCanvas,
            TargetPaddingDip = 4.0,
            IsDragAllowed = () => _editMode,
            BuildGhost = id => _renderer!.CreateDragGhost(id),
            GetTargets = () => _renderer!.GetReorderTargets(),
            GetTargetsContainer = () => EditModulesHost,
            GetRemoveZone = () => (!_editMode || EditLayerRoot.Visibility != Visibility.Visible) ? null : AvailableTrayBorder,
            GetTailZone = () => EditModulesHost,
            ApplyHoverVisuals = hit => _renderer!.ApplyDragHoverVisuals(
                hit, AvailableTrayBorder, _drawerNormalBorder, _drawerNormalBg, EditModulesHost),
            CommitDrop = OnReorderDropCommitted,
        };
        _renderer = new QuickPanelModuleRenderer(
            _palette,
            _vm,
            isEditMode: () => _editMode,
            isDragging: () => _reorder.IsDragging,
            hideFlyoutForExternalLaunch: HideFlyout,
            onNormalLayoutToggleChanged: () =>
            {
                BuildNormalLayerUi();
                SyncSizeAndRestPlacement(smoothMorph: true);
            },
            onEditLayoutMutated: () =>
            {
                _normalLayerDirty = true;
                BuildEditLayerUi();
                SyncSizeAndRestPlacement(smoothMorph: true);
            });

        _palette.EnsureUpdated(store.Current.Config.FlyoutTheme, force: true);
        _acrylic = new FluentAcrylicController(this, _palette.IsDark);
        ApplyThemeChrome();

        _vm.StateChanged += OnViewModelStateChanged;
        _vm.LiveStatsUpdated += OnLiveStatsUpdated;

        Activated += OnWindowActivated;
        _appWindow.Closing += (_, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            HideFlyout();
        };

        _ = _vm.RefreshHardwareStateAsync();
    }

    public void Toggle()
    {
        if (!_isOpen && Environment.TickCount64 - _lastDeactivatedTick < 220)
            return;

        if (_isOpen) HideFlyout();
        else ShowFlyout();
    }

    public void ShowFlyout()
    {
        _editStoryboard?.Stop();
        _editStoryboard = null;
        ++_editTransitionSeq;
        _reorder.Cancel();
        _editMode = false;
        NormalScroller.Visibility = Visibility.Visible;
        NormalScroller.Opacity = 1;
        NormalScroller.IsHitTestVisible = true;
        EditLayerRoot.Visibility = Visibility.Collapsed;
        EditLayerRoot.Opacity = 0;
        EditLayerRoot.IsHitTestVisible = false;
        ApplyTheme();
        UpdateEditButtonVisual();
        if (_builtLayoutKey == _vm.ComputeLayoutKey(_palette.IsDark) && !_normalLayerDirty)
            UpdateControlsInPlace();
        else
            BuildNormalLayerUi();
        NormalScroller.ChangeView(null, 0, null, disableAnimation: true);

        var bounds = WindowInterop.GetActiveMonitorBounds(preferCursorMonitor: true);
        _activeScale = bounds.Scale;
        _anchorIsTop = bounds.WorkArea.Top > bounds.Monitor.Top;
        _pendingLayoutRebuild = false;

        double heightDip = MeasureFlyoutHeightDip();
        var (x, restY, hiddenY, wPx, hPx, hMon) = WindowInterop.ComputeQuickFlyoutPlacement(
            ActiveWidthDip, heightDip, FlyoutMarginDip);

        _lastX = x;
        _lastExitY = hiddenY + 5;
        _lastWidthPx = wPx;
        _lastHeightPx = hPx;
        _anchorBottomY = restY + hPx;
        _lastMonitor = hMon;

        bool wasClosing = _isClosing;
        _isOpen = true;
        _isClosing = false;
        _vm.SetSurfaceState(isOpen: true, editMode: false);
        int seq = ++_animSeq;

        if (!wasClosing)
        {
            _animator.SetPositionAndSize(x, hiddenY, wPx, hPx, behindTaskbar: true, hMon: hMon);
            _appWindow.Show();
        }
        Activate();
        WindowInterop.BringToFront(this);
        WindowInterop.PlaceBehindTaskbar(WindowInterop.GetHwnd(this), hMon);

        _animator.SlideY(
            x, hiddenY, restY, wPx, hPx,
            durationMs: wasClosing ? 190 : 225,
            easeOut: true,
            continueFromCurrent: wasClosing,
            behindTaskbar: true,
            hMon: hMon,
            onCompleted: () =>
            {
                if (seq != _animSeq || !_isOpen || _editMode || !_pendingLayoutRebuild) return;
                _pendingLayoutRebuild = false;
                BuildNormalLayerUi();
                SyncSizeAndRestPlacement(smoothMorph: true);
            });

        _ = _vm.RefreshHardwareStateAsync();
    }

    public void HideFlyout()
    {
        if (!_isOpen) return;
        _isOpen = false;
        _editMode = false;
        _vm.SetSurfaceState(isOpen: false, editMode: false);
        _isClosing = true;
        _pendingLayoutRebuild = false;
        _editStoryboard?.Stop();
        _editStoryboard = null;
        ++_editTransitionSeq;
        _reorder.Cancel();
        int seq = ++_animSeq;
        int wPx = _animator.CurrentWidthPx > 0 ? _animator.CurrentWidthPx : _lastWidthPx;
        int hPx = _animator.CurrentHeightPx > 0 ? _animator.CurrentHeightPx : _lastHeightPx;

        _animator.SlideY(
            _lastX, _animator.CurrentY, _lastExitY,
            wPx, hPx,
            durationMs: 170,
            easeOut: false,
            continueFromCurrent: true,
            behindTaskbar: true,
            hMon: _lastMonitor,
            onCompleted: () =>
            {
                if (seq != _animSeq) return;
                _isClosing = false;
                _appWindow.Hide();
            });
    }

    public void ApplyTheme()
    {
        if (!_palette.EnsureUpdated(_vm.Snapshot.Config.FlyoutTheme))
            return;

        _acrylic.SetTheme(_palette.IsDark);
        ApplyThemeChrome();

        if (_isOpen)
        {
            _normalLayerDirty = true;
            if (_editMode)
                BuildEditLayerUi();
            else
                BuildNormalLayerUi();
        }
    }

    public void RefreshUi()
    {
        if (!_isOpen || _editMode) return;
        if (_builtLayoutKey == _vm.ComputeLayoutKey(_palette.IsDark) && !_normalLayerDirty)
        {
            UpdateControlsInPlace();
        }
        else
        {
            BuildNormalLayerUi();
            SyncSizeAndRestPlacement(smoothMorph: false);
        }
        _ = _vm.RefreshHardwareStateAsync();
    }

    public void ReloadModes()
    {
        if (!_isOpen) return;
        _normalLayerDirty = true;
        if (_editMode)
            BuildEditLayerUi();
        else
            BuildNormalLayerUi();
        SyncSizeAndRestPlacement(smoothMorph: false);
    }

    public void CloseForShutdown()
    {
        _allowClose = true;
        _isOpen = false;
        _editMode = false;
        _vm.StateChanged -= OnViewModelStateChanged;
        _vm.LiveStatsUpdated -= OnLiveStatsUpdated;
        _reorder.Cancel();
        _vm.Dispose();
        _animator.Dispose();
        _acrylic.Dispose();
        Close();
    }

    private void ApplyThemeChrome()
    {
        ThemeService.ApplyToWindow(this, RootBorder, _appWindow, _palette.IsDark);

        RootBorder.Background = _palette.CreateRootBackground();
        RootBorder.BorderBrush = _palette.CreateRootBorderBrush();
        var div = _palette.CreateDividerBrush();
        AvailableTrayBorder.BorderBrush = div;
        AvailableTrayBorder.Background = _palette.CreateAvailableTrayBackground();
        _drawerNormalBorder = AvailableTrayBorder.BorderBrush;
        _drawerNormalBg = AvailableTrayBorder.Background;
        EditHeaderBorder.BorderBrush = div;
        EditHeaderTitle.Foreground = _palette.PrimaryText;
        FooterBar.Background = _palette.CreateFooterBackground();
        FooterBar.BorderBrush = div;

        BatteryGlyph.Foreground = _palette.PrimaryText;
        BatteryStatusText.Foreground = _palette.PrimaryText;
        MonitorIcon.Foreground = _palette.PrimaryText;
        SettingsIcon.Foreground = _palette.PrimaryText;
        UpdateEditButtonVisual();
    }

    private void OnViewModelStateChanged()
    {
        if (_allowClose || !_isOpen || _editMode) return;
        if (_builtLayoutKey == _vm.ComputeLayoutKey(_palette.IsDark) && !_normalLayerDirty)
        {
            UpdateControlsInPlace();
        }
        else if (_animator.IsAnimating)
        {
            _pendingLayoutRebuild = true;
            UpdateControlsInPlace();
        }
        else
        {
            BuildNormalLayerUi();
            SyncSizeAndRestPlacement(smoothMorph: false);
        }
    }

    private void OnLiveStatsUpdated()
    {
        if (_allowClose || !_isOpen || _editMode) return;
        _renderer.UpdateLiveStatsInPlace();
    }

    private void OnReorderDropCommitted(string srcId, bool isAdd, ReorderHitDecision hit)
    {
        if (!_editMode) return;
        if (_vm.TryCommitReorderDrop(srcId, isAdd, hit))
        {
            _normalLayerDirty = true;
            BuildEditLayerUi();
            SyncSizeAndRestPlacement(smoothMorph: true);
        }
    }

    private void SyncRootBorderBoundsPx(int widthPx, int heightPx)
    {
        _ = widthPx;
        if (heightPx <= 0 || _allowClose) return;
        double scale = _activeScale > 0 ? _activeScale : WindowInterop.GetDpiScale(this);
        double bDip = DisplayGeometry.BorderThicknessDipForScale(scale);
        if (Math.Abs(bDip - _appliedBorderDip) > 0.0001)
        {
            _appliedBorderDip = bDip;
            RootBorder.BorderThickness = new Thickness(bDip);
        }
        RootLayer.UpdateLayout();
    }

    private void UpdateEditButtonVisual()
    {
        if (_editMode)
        {
            EditModulesIcon.Glyph = "\uE73E";
            EditModulesIcon.Foreground = _palette.AccentForeground;
            EditModulesButton.Background = _palette.Accent;
            _palette.ApplyPillButtonStates(EditModulesButton, active: true, isEnabled: true);
        }
        else
        {
            EditModulesIcon.Glyph = "\uE70F";
            EditModulesIcon.Foreground = _palette.PrimaryText;
            EditModulesButton.Background = _palette.Transparent;
            EditModulesButton.Resources["ButtonBackgroundPointerOver"] = _palette.PillHoverBg;
            EditModulesButton.Resources["ButtonBackgroundPressed"] = _palette.PillPressedBg;
            EditModulesButton.Resources["ButtonForegroundPointerOver"] = _palette.PrimaryText;
            EditModulesButton.Resources["ButtonForegroundPressed"] = _palette.PrimaryText;
        }
        ToolTipService.SetToolTip(EditModulesButton, ForkLoc.T(_editMode ? "ext.qp.edit.done" : "ext.qp.edit"));
    }

    private void BuildNormalLayerUi()
    {
        _palette.EnsureUpdated(_vm.Snapshot.Config.FlyoutTheme);
        ToolTipService.SetToolTip(MonitorButton, Loc.T("menu.monitor"));
        ToolTipService.SetToolTip(SettingsButton, Loc.T("menu.settings"));
        UpdateEditButtonVisual();

        _renderer.BuildNormalLayer(NormalModulesHost);
        _builtLayoutKey = _vm.ComputeLayoutKey(_palette.IsDark);
        _normalLayerDirty = false;
        UpdateFooterStatus();
    }

    private void BuildEditLayerUi()
    {
        _palette.EnsureUpdated(_vm.Snapshot.Config.FlyoutTheme);
        UpdateEditButtonVisual();

        EditHeaderTitle.Text = ForkLoc.T("ext.qp.edit");
        EditHeaderTitle.Foreground = _palette.PrimaryText;
        ResetModulesButton.Content = ForkLoc.T("ext.qp.edit.reset");
        DoneEditButton.Content = ForkLoc.T("ext.qp.edit.done");
        DoneEditButton.Background = _palette.Accent;
        DoneEditButton.Foreground = _palette.AccentForeground;
        _palette.ApplyPillButtonStates(DoneEditButton, active: true, isEnabled: true);

        _reorder.Cancel();
        _renderer.BuildEditLayer(EditModulesHost, DrawerHost, _reorder);
        UpdateFooterStatus();
    }

    private void UpdateControlsInPlace()
    {
        _palette.EnsureUpdated(_vm.Snapshot.Config.FlyoutTheme);
        ToolTipService.SetToolTip(EditModulesButton, ForkLoc.T(_editMode ? "ext.qp.edit.done" : "ext.qp.edit"));
        ToolTipService.SetToolTip(MonitorButton, Loc.T("menu.monitor"));
        ToolTipService.SetToolTip(SettingsButton, Loc.T("menu.settings"));
        _renderer.UpdateControlsInPlace();
        UpdateFooterStatus();
    }

    private void UpdateFooterStatus()
    {
        var (glyph, text) = QuickPanelModuleRenderer.FormatFooterStatus(_vm.Snapshot.State);
        BatteryGlyph.Glyph = glyph;
        BatteryStatusText.Text = text;
    }

    private void SyncSizeAndRestPlacement(bool smoothMorph)
    {
        if (!_isOpen) return;
        if (smoothMorph)
        {
            MorphToHeightAnchored(MeasureFlyoutHeightDip());
            return;
        }

        _activeScale = WindowInterop.GetActiveMonitorBounds(preferCursorMonitor: true).Scale;
        double heightDip = MeasureFlyoutHeightDip();
        var (x, restY, hiddenY, wPx, hPx, hMon) = WindowInterop.ComputeQuickFlyoutPlacement(
            ActiveWidthDip, heightDip, FlyoutMarginDip);

        if (!_animator.IsAnimating && x == _lastX && hPx == _lastHeightPx && wPx == _lastWidthPx && hMon == _lastMonitor)
            return;

        _lastX = x;
        _lastExitY = hiddenY + 5;
        _lastWidthPx = wPx;
        _lastHeightPx = hPx;
        _anchorBottomY = restY + hPx;
        _lastMonitor = hMon;

        _animator.AdjustTargetSizeAndRestY(x, restY, wPx, hPx, behindTaskbar: _animator.IsAnimating, hMon: hMon);
    }

    private void MorphToHeightAnchored(double targetHeightDip)
    {
        if (!_isOpen) return;
        var bounds = WindowInterop.GetActiveMonitorBounds(preferCursorMonitor: true);
        double scale = WindowInterop.GetDpiScale(this);
        if (scale <= 0) scale = bounds.Scale;
        _activeScale = scale;

        bool hasLive = WindowInterop.TryGetWindowRectPx(
            WindowInterop.GetHwnd(this), out int curX, out int curY, out int curW, out int curH);

        int x = hasLive ? curX : _lastX;
        int wPx = hasLive ? curW : _lastWidthPx;
        int marginPx = (int)Math.Round(FlyoutMarginDip * scale);
        int rawHPx = (int)Math.Round(targetHeightDip * scale);

        if (_anchorIsTop)
        {
            int topY = hasLive ? curY : (bounds.WorkArea.Top + marginPx);
            int maxTopHPx = Math.Max(120, bounds.WorkArea.Bottom - topY - marginPx);
            int targetHPx = Math.Clamp(rawHPx, 120, maxTopHPx);

            _lastX = x;
            _lastExitY = bounds.Monitor.Top - targetHPx + 1;
            _lastWidthPx = wPx;
            _lastHeightPx = targetHPx;
            _anchorBottomY = topY + targetHPx;
            _lastMonitor = bounds.MonitorHandle;

            _animator.Animate(
                x, x, topY, topY, 255, 255, wPx, targetHPx,
                durationMs: 240, easeOut: true, continueFromCurrent: true, behindTaskbar: false, hMon: bounds.MonitorHandle);
            return;
        }

        int bottomY = hasLive
            ? curY + curH
            : (_anchorBottomY > 0 ? _anchorBottomY : bounds.WorkArea.Bottom - marginPx);
        int maxBottomHPx = Math.Max(120, bottomY - bounds.WorkArea.Top - marginPx);
        int clampedHPx = Math.Clamp(rawHPx, 120, maxBottomHPx);

        _lastX = x;
        _lastWidthPx = wPx;
        _lastHeightPx = clampedHPx;
        _anchorBottomY = bottomY;
        _lastMonitor = bounds.MonitorHandle;

        _animator.MorphHeightAnchored(
            x, bottomY: bottomY, wPx, clampedHPx,
            durationMs: 240, easeOut: true, easeInOut: true);
    }

    private double ComputeMaxBodyDip()
    {
        var b = WindowInterop.GetActiveMonitorBounds(preferCursorMonitor: true);
        double maxBody = Math.Min(560, Math.Max(260, (b.WorkArea.Height / b.Scale) - 74));
        NormalScroller.MaxHeight = maxBody;
        EditScroller.MaxHeight = Math.Max(200, maxBody - 46);
        return maxBody;
    }

    private double MeasureNormalHeightDip()
    {
        double maxBody = ComputeMaxBodyDip();
        NormalModulesHost.Measure(new Windows.Foundation.Size(NormalWidthDip - 2, double.PositiveInfinity));
        double bodyH = NormalModulesHost.DesiredSize.Height;
        return bodyH > 120 ? Math.Min(maxBody, Math.Ceiling(bodyH)) + 50 : 340;
    }

    private double MeasureEditHeightDip()
    {
        double maxBody = ComputeMaxBodyDip();
        EditHeaderBorder.Measure(new Windows.Foundation.Size(NormalWidthDip - 2, double.PositiveInfinity));
        EditBodyStack.Measure(new Windows.Foundation.Size(NormalWidthDip - 2, double.PositiveInfinity));
        double totalBody = EditHeaderBorder.DesiredSize.Height + EditBodyStack.DesiredSize.Height;
        double editH = totalBody > 120 ? Math.Min(maxBody, Math.Ceiling(totalBody)) + 50 : 380;
        return Math.Max(editH, MeasureNormalHeightDip());
    }

    private double MeasureFlyoutHeightDip() =>
        _editMode ? MeasureEditHeightDip() : MeasureNormalHeightDip();

    private void OnEditModulesClicked(object sender, RoutedEventArgs e) => SetEditMode(!_editMode);

    private void SetEditMode(bool enable)
    {
        if (_editMode == enable) return;
        _editStoryboard?.Stop();
        _editStoryboard = null;
        int seq = ++_editTransitionSeq;

        var cubicOut = new CubicEase { EasingMode = EasingMode.EaseOut };

        if (enable)
        {
            _editMode = true;
            _pendingLayoutRebuild = false;
            UpdateEditButtonVisual();
            _vm.SetSurfaceState(_isOpen, editMode: true);

            BuildEditLayerUi();
            EditLayerRoot.Visibility = Visibility.Visible;
            EditLayerRoot.Opacity = 0;
            EditLayerRoot.IsHitTestVisible = false;
            EditScroller.ChangeView(null, 0, null, disableAnimation: true);

            NormalScroller.Visibility = Visibility.Visible;
            NormalScroller.IsHitTestVisible = false;

            MorphToHeightAnchored(MeasureEditHeightDip());

            var sb = new Storyboard();

            var normalOut = new DoubleAnimation
            {
                From = NormalScroller.Opacity,
                To = 0,
                Duration = TimeSpan.FromMilliseconds(110),
                EasingFunction = cubicOut,
            };
            Storyboard.SetTarget(normalOut, NormalScroller);
            Storyboard.SetTargetProperty(normalOut, "Opacity");
            sb.Children.Add(normalOut);

            var editIn = new DoubleAnimation
            {
                From = EditLayerRoot.Opacity,
                To = 1,
                BeginTime = TimeSpan.FromMilliseconds(130),
                Duration = TimeSpan.FromMilliseconds(135),
                EasingFunction = cubicOut,
            };
            Storyboard.SetTarget(editIn, EditLayerRoot);
            Storyboard.SetTargetProperty(editIn, "Opacity");
            sb.Children.Add(editIn);

            sb.Completed += (_, _) =>
            {
                if (seq != _editTransitionSeq || !_isOpen || !_editMode) return;
                NormalScroller.Visibility = Visibility.Collapsed;
                NormalScroller.Opacity = 0;
                EditLayerRoot.Opacity = 1;
                EditLayerRoot.IsHitTestVisible = true;
            };

            _editStoryboard = sb;
            sb.Begin();
        }
        else
        {
            _reorder.Cancel();
            _editMode = false;
            _pendingLayoutRebuild = false;
            UpdateEditButtonVisual();
            _vm.SetSurfaceState(_isOpen, editMode: false);

            EditLayerRoot.IsHitTestVisible = false;

            if (_normalLayerDirty || _builtLayoutKey != _vm.ComputeLayoutKey(_palette.IsDark))
                BuildNormalLayerUi();
            else
                UpdateControlsInPlace();

            NormalScroller.Visibility = Visibility.Visible;
            NormalScroller.Opacity = 0;
            NormalScroller.IsHitTestVisible = false;
            NormalScroller.ChangeView(null, 0, null, disableAnimation: true);

            MorphToHeightAnchored(MeasureNormalHeightDip());

            var sb = new Storyboard();

            var editOut = new DoubleAnimation
            {
                From = EditLayerRoot.Opacity,
                To = 0,
                Duration = TimeSpan.FromMilliseconds(105),
                EasingFunction = cubicOut,
            };
            Storyboard.SetTarget(editOut, EditLayerRoot);
            Storyboard.SetTargetProperty(editOut, "Opacity");
            sb.Children.Add(editOut);

            var normalIn = new DoubleAnimation
            {
                From = NormalScroller.Opacity,
                To = 1,
                BeginTime = TimeSpan.FromMilliseconds(140),
                Duration = TimeSpan.FromMilliseconds(125),
                EasingFunction = cubicOut,
            };
            Storyboard.SetTarget(normalIn, NormalScroller);
            Storyboard.SetTargetProperty(normalIn, "Opacity");
            sb.Children.Add(normalIn);

            sb.Completed += (_, _) =>
            {
                if (seq != _editTransitionSeq || !_isOpen || _editMode) return;
                EditLayerRoot.Visibility = Visibility.Collapsed;
                EditLayerRoot.Opacity = 0;
                NormalScroller.Opacity = 1;
                NormalScroller.IsHitTestVisible = true;
            };

            _editStoryboard = sb;
            sb.Begin();
        }
    }

    private void OnResetModulesClicked(object sender, RoutedEventArgs e)
    {
        _vm.ResetDefaultModules();
        _normalLayerDirty = true;
        BuildEditLayerUi();
        SyncSizeAndRestPlacement(smoothMorph: true);
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated && _isOpen)
        {
            if (_reorder.IsDragging || Environment.TickCount64 - _reorder.LastDragEndedTick < 250)
                return;

            _lastDeactivatedTick = Environment.TickCount64;
            HideFlyout();
        }
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            e.Handled = true;
            if (_editMode)
                SetEditMode(false);
            else
                HideFlyout();
        }
    }

    private void OnMonitorClicked(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        _navigator.ToggleMonitor();
    }

    private void OnSettingsClicked(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        _navigator.OpenSettings();
    }
}

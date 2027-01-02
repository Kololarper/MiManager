using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using MiManager.Contracts;
using MiManager.Extensions;
using MiManager.Localization;
using MiManager.WinUI.Controls.Reorder;
using MiManager.WinUI.Helpers;
using MiManager.WinUI.Services;
using MiManager.WinUI.Views.QuickPanel.SubPages;

namespace MiManager.WinUI.Views.QuickPanel;

/// <summary>
/// Modular Windows 11 Quick Settings flyout shell:
/// - Exact WinUI 3 transient acrylic (<see cref="FluentAcrylicController"/>)
/// - Unified full-<c>HWND</c> taskbar slide-up/down (<see cref="HwndSlideAnimator"/>)
/// - Dual-layer normal ↔ edit mode morphing + GPU-composited horizontal inline sub-pages
/// - Long-press direct drag reorder in normal mode + instant drag-and-drop &amp; drawer in edit mode
/// - Keyboard grid navigation and <c>Ctrl+Arrow</c> reordering.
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
    private readonly QuickPanelSubPages _subPages;
    private readonly CanvasReorderController _editReorder;
    private readonly CanvasReorderController _normalReorder;

    private volatile bool _isOpen;
    private bool _isClosing;
    private volatile bool _editMode;
    private string? _activeSubPageId;
    private string? _subPageOriginModuleId;
    private volatile bool _allowClose;
    private int _animSeq;
    private int _layerSeq;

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
    private bool IsAnyDragging => _editReorder.IsDragging || _normalReorder.IsDragging;

    public QuickPanelWindow(
        IHardwareBackend backend,
        DeviceStateStore store,
        UiPreferencesService uiPrefs,
        IShellNavigator navigator)
    {
        _navigator = navigator ?? throw new ArgumentNullException(nameof(navigator));
        InitializeComponent();
        QuickPanelShellHelper.AttachBoundsClip(ContentViewport, NormalScroller, EditScroller, SubPageScroller);
        RootLayer.PointerPressed += (_, e) => { if (_activeSubPageId is not null && e.GetCurrentPoint(RootLayer).Properties.IsXButton1Pressed) { CloseSubPage(); e.Handled = true; } };

        _appWindow = WindowInterop.GetAppWindow(this);
        WindowInterop.MakeBorderlessFlyout(this);
        _animator = new HwndSlideAnimator(this, RootBorder, SyncRootBorderBoundsPx);

        _vm = new QuickPanelViewModel(backend, store, uiPrefs, DispatcherQueue);

        _editReorder = CreateReorderController(isNormalMode: false);
        _normalReorder = CreateReorderController(isNormalMode: true);

        _subPages = new QuickPanelSubPages(
            _palette, _vm, DispatcherQueue,
            openSettingsRoute: route => { HideFlyout(); _navigator.OpenSettings(route); },
            hideAndLaunchQuickShare: () => { HideFlyout(); _vm.LaunchQuickShareOrDownload(); });

        _renderer = new QuickPanelModuleRenderer(
            _palette, _vm,
            isEditMode: () => _editMode,
            isDragging: () => IsAnyDragging,
            shouldSuppressTileClick: () => _normalReorder.WasRecentDrag(280),
            hideFlyoutForExternalLaunch: HideFlyout,
            onOpenMonitor: () => { HideFlyout(); _navigator.ToggleMonitor(); },
            onOpenSettingsRoute: route => { HideFlyout(); _navigator.OpenSettings(route); },
            onOpenSubPage: OpenSubPage,
            isSubPageAvailable: subId => _subPages.IsAvailable(subId, _vm),
            onEditLayoutMutated: () => { _normalLayerDirty = true; BuildEditLayerUi(); SyncSizeAndRestPlacement(smoothMorph: true); });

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
        ++_layerSeq;
        _editReorder.Cancel();
        _normalReorder.Cancel();
        _editMode = false;
        _activeSubPageId = null;
        _subPageOriginModuleId = null;
        _subPages.ClearActive(SubPageHost);

        QuickPanelShellHelper.ResetLayerInstant(NormalScroller, visible: true);
        QuickPanelShellHelper.ResetLayerInstant(SubPageLayerRoot, visible: false);
        QuickPanelShellHelper.ResetLayerInstant(EditLayerRoot, visible: false);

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
        InitialFocusSink.IsTabStop = true;
        Activate();
        InitialFocusSink.Focus(FocusState.Programmatic);
        WindowInterop.BringToFront(this);
        WindowInterop.PlaceBehindTaskbar(WindowInterop.GetHwnd(this), hMon);

        _animator.SlideY(
            x, hiddenY, restY, wPx, hPx,
            durationMs: wasClosing ? QuickPanelMotion.CloseDurationMs : QuickPanelMotion.OpenDurationMs,
            easeOut: true,
            continueFromCurrent: wasClosing,
            behindTaskbar: true,
            hMon: hMon,
            onCompleted: () =>
            {
                if (seq != _animSeq || !_isOpen || _editMode || _activeSubPageId is not null || !_pendingLayoutRebuild)
                    return;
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
        _activeSubPageId = null;
        _subPageOriginModuleId = null;
        _subPages.ClearActive(SubPageHost);
        _vm.SetSurfaceState(isOpen: false, editMode: false);
        _isClosing = true;
        _pendingLayoutRebuild = false;
        ++_layerSeq;
        _editReorder.Cancel();
        _normalReorder.Cancel();
        _renderer.InvalidateEditPendingAnimations();
        int seq = ++_animSeq;
        int wPx = _animator.CurrentWidthPx > 0 ? _animator.CurrentWidthPx : _lastWidthPx;
        int hPx = _animator.CurrentHeightPx > 0 ? _animator.CurrentHeightPx : _lastHeightPx;

        _animator.SlideY(
            _lastX, _animator.CurrentY, _lastExitY,
            wPx, hPx,
            durationMs: QuickPanelMotion.CloseDurationMs,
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
            else if (_activeSubPageId is not null)
                SyncActiveSubPage(forceRebuild: true, preserveScroll: true);
            else
                BuildNormalLayerUi();
        }
    }

    public void RefreshUi()
    {
        if (!_isOpen || _editMode) return;
        if (_activeSubPageId is not null)
        {
            SyncActiveSubPage(forceRebuild: false, preserveScroll: true);
        }
        else if (_builtLayoutKey == _vm.ComputeLayoutKey(_palette.IsDark) && !_normalLayerDirty)
        {
            UpdateControlsInPlace();
        }
        else
        {
            BuildNormalLayerUi();
            SyncSizeAndRestPlacement(smoothMorph: false);
        }
    }

    public void ReloadModes()
    {
        if (!_isOpen) return;
        _normalLayerDirty = true;
        if (_editMode)
            BuildEditLayerUi();
        else if (_activeSubPageId is not null)
            SyncActiveSubPage(forceRebuild: false, preserveScroll: true);
        else
            BuildNormalLayerUi();
        SyncSizeAndRestPlacement(smoothMorph: false);
    }

    public void CloseForShutdown()
    {
        _allowClose = true;
        _isOpen = false;
        _editMode = false;
        _activeSubPageId = null;
        _subPageOriginModuleId = null;
        _subPages.ClearActive(SubPageHost);
        _vm.StateChanged -= OnViewModelStateChanged;
        _vm.LiveStatsUpdated -= OnLiveStatsUpdated;
        _editReorder.Cancel();
        _normalReorder.Cancel();
        _renderer.InvalidateEditPendingAnimations();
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
        SubPageHeaderBorder.BorderBrush = div;
        SubPageTitle.Foreground = _palette.PrimaryText;
        SubPageBackIcon.Foreground = _palette.PrimaryText;
        _palette.ApplySubtleButtonStates(SubPageBackButton);

        FooterBar.Background = _palette.CreateFooterBackground();
        FooterBar.BorderBrush = div;

        BatteryGlyph.Foreground = _palette.PrimaryText;
        BatteryStatusText.Foreground = _palette.PrimaryText;
        ResetModulesIcon.Foreground = _palette.PrimaryText;
        MonitorIcon.Foreground = _palette.PrimaryText;
        SettingsIcon.Foreground = _palette.PrimaryText;
        _palette.ApplySubtleButtonStates(BatteryFooterButton);
        _palette.ApplySubtleButtonStates(ResetModulesButton);
        _palette.ApplySubtleButtonStates(MonitorButton);
        _palette.ApplySubtleButtonStates(SettingsButton);
        UpdateEditButtonVisual();
    }

    private void OnViewModelStateChanged()
    {
        if (_allowClose || !_isOpen || _editMode) return;
        if (_activeSubPageId is not null)
        {
            SyncActiveSubPage(forceRebuild: false, preserveScroll: true);
            return;
        }
        if (_builtLayoutKey == _vm.ComputeLayoutKey(_palette.IsDark) && !_normalLayerDirty) { UpdateControlsInPlace(); }
        else if (_animator.IsAnimating || _normalReorder.IsDragging) { _pendingLayoutRebuild = true; UpdateControlsInPlace(); }
        else { BuildNormalLayerUi(); SyncSizeAndRestPlacement(smoothMorph: false); }
    }

    private void OnLiveStatsUpdated()
    {
        if (_allowClose || !_isOpen || _editMode || _activeSubPageId is not null) return;
        _renderer.UpdateLiveStatsInPlace();
    }

    private CanvasReorderController CreateReorderController(bool isNormalMode) => new()
    {
        OverlayCanvas = DragOverlayCanvas,
        TargetPaddingDip = 4.0,
        ColGapDip = 10.0,
        RowGapDip = 12.0,
        SectionGapDip = 12.0,
        LongPressDelayMs = isNormalMode ? QuickPanelMotion.LongPressDragMs : 0,
        IsDragAllowed = isNormalMode ? () => !_editMode && _activeSubPageId is null : () => _editMode,
        BuildGhost = id => _renderer!.CreateDragGhost(id),
        GetTargets = isNormalMode ? () => _renderer!.GetNormalReorderTargets() : () => _renderer!.GetEditReorderTargets(),
        GetTargetsContainer = isNormalMode ? () => NormalModulesHost : () => EditModulesHost,
        GetViewportClipElement = isNormalMode ? () => NormalScroller : () => EditScroller,
        GetRemoveZone = isNormalMode
            ? () => null
            : () => (!_editMode || EditLayerRoot.Visibility != Visibility.Visible) ? null : AvailableTrayBorder,
        GetTailZone = isNormalMode ? () => NormalModulesHost : () => EditModulesHost,
        GetAddItemSize = id => _renderer!.GetModuleSimulatedSize(id),
        ApplyHoverVisuals = isNormalMode
            ? _ => { }
            : hit => _renderer!.ApplyDragHoverVisuals(hit, AvailableTrayBorder, _drawerNormalBorder, _drawerNormalBg, TailDropIndicator),
        OnDragEnded = isNormalMode ? FlushPendingNormalRebuildIfIdle : null,
        CommitDrop = isNormalMode ? OnNormalReorderDropCommitted : OnEditReorderDropCommitted,
    };

    private void FlushPendingNormalRebuildIfIdle()
    {
        if (!_isOpen || _editMode || _activeSubPageId is not null || !_pendingLayoutRebuild || _normalReorder.IsDragging) return;
        _pendingLayoutRebuild = false;
        BuildNormalLayerUi();
        SyncSizeAndRestPlacement(smoothMorph: true);
    }

    private void OnEditReorderDropCommitted(string srcId, bool isAdd, ReorderHitDecision hit)
    {
        if (!_editMode || !_vm.TryCommitReorderDrop(srcId, isAdd, hit)) return;
        _normalLayerDirty = true; BuildEditLayerUi(); SyncSizeAndRestPlacement(smoothMorph: true);
    }

    private void OnNormalReorderDropCommitted(string srcId, bool isAdd, ReorderHitDecision hit)
    {
        if (_editMode || isAdd || hit.Kind is not (ReorderHitKind.Target or ReorderHitKind.TailZone)) return;
        if (_vm.TryCommitReorderDrop(srcId, isAdd: false, hit)) { BuildNormalLayerUi(); SyncSizeAndRestPlacement(smoothMorph: true); }
    }

    private void SyncRootBorderBoundsPx(int widthPx, int heightPx)
    {
        _ = widthPx;
        if (heightPx <= 0 || _allowClose) return;
        double scale = _activeScale > 0 ? _activeScale : WindowInterop.GetDpiScale(this);
        double bDip = DisplayGeometry.BorderThicknessDipForScale(scale);
        if (Math.Abs(bDip - _appliedBorderDip) > 0.0001) { _appliedBorderDip = bDip; RootBorder.BorderThickness = new Thickness(bDip); }
        RootBorder.Height = heightPx / (scale > 0 ? scale : 1.0);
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
            _palette.ApplySubtleButtonStates(EditModulesButton);
        }
        string tip = ForkLoc.T(_editMode ? "ext.qp.edit.done" : "ext.qp.edit");
        ToolTipService.SetToolTip(EditModulesButton, tip);
        AutomationProperties.SetName(EditModulesButton, tip);
        ResetModulesButton.Visibility = _editMode ? Visibility.Visible : Visibility.Collapsed;
        string resetTip = ForkLoc.T("ext.qp.edit.reset");
        ToolTipService.SetToolTip(ResetModulesButton, resetTip);
        AutomationProperties.SetName(ResetModulesButton, resetTip);
    }

    private void BuildNormalLayerUi()
    {
        _palette.EnsureUpdated(_vm.Snapshot.Config.FlyoutTheme);
        string monTip = Loc.T("menu.monitor");
        string setTip = Loc.T("menu.settings");
        ToolTipService.SetToolTip(MonitorButton, monTip);
        AutomationProperties.SetName(MonitorButton, monTip);
        ToolTipService.SetToolTip(SettingsButton, setTip);
        AutomationProperties.SetName(SettingsButton, setTip);
        UpdateEditButtonVisual();

        _normalReorder.Cancel();
        _renderer.BuildNormalLayer(NormalModulesHost, _normalReorder);
        _builtLayoutKey = _vm.ComputeLayoutKey(_palette.IsDark);
        _normalLayerDirty = false;
        UpdateFooterStatus();
    }

    private void BuildEditLayerUi()
    {
        _palette.EnsureUpdated(_vm.Snapshot.Config.FlyoutTheme);
        UpdateEditButtonVisual();

        _editReorder.Cancel();
        _renderer.BuildEditLayer(EditModulesHost, DrawerHost, _editReorder);
        UpdateFooterStatus();
    }

    private void UpdateControlsInPlace()
    {
        _palette.EnsureUpdated(_vm.Snapshot.Config.FlyoutTheme);
        UpdateEditButtonVisual();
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
        string tip = $"{ForkLoc.T("ext.battery.status")}: {text}";
        ToolTipService.SetToolTip(BatteryFooterButton, tip);
        AutomationProperties.SetName(BatteryFooterButton, tip);
    }

    private void SyncActiveSubPage(bool forceRebuild, bool preserveScroll)
    {
        if (_activeSubPageId is not { } subId) return;
        int seq = _layerSeq;
        bool ok = QuickPanelShellHelper.SyncActiveSubPage(
            subId, _subPages, _vm, _palette, SubPageTitle, SubPageBackButton, SubPageScroller, SubPageHost,
            forceRebuild, preserveScroll, () => seq == _layerSeq && _activeSubPageId == subId, UpdateFooterStatus);
        if (!ok) CloseSubPage(restoreFocus: true);
    }

    private void OpenSubPage(string subPageId, string? originModuleId = null)
    {
        if (_editMode || _activeSubPageId == subPageId || !_subPages.IsAvailable(subPageId, _vm)) return;
        _normalReorder.Cancel();
        _activeSubPageId = subPageId;
        _subPageOriginModuleId = originModuleId;
        int seq = ++_layerSeq;
        QuickPanelShellHelper.UpdateSubPageChrome(SubPageTitle, SubPageBackButton, _subPages.GetTitle(subPageId, _vm), _palette.PrimaryText);
        if (!_subPages.Build(subPageId, SubPageHost)) { _activeSubPageId = null; _subPageOriginModuleId = null; return; }
        SubPageScroller.ChangeView(null, 0, null, disableAnimation: true);
        // Keep HWND height identical to Normal view so FooterBar never shifts on sub-page transitions.
        QuickPanelShellHelper.CrossSlideLayers(
            NormalScroller, SubPageLayerRoot, QuickPanelMotion.SubPageSlideDip, QuickPanelMotion.SubPageDurationMs,
            isStillCurrent: () => seq == _layerSeq && _activeSubPageId == subPageId,
            onIncomingReady: () => SubPageBackButton.Focus(FocusState.Programmatic));
    }

    private void CloseSubPage(bool restoreFocus = true)
    {
        if (_activeSubPageId is null) return;
        string? originId = _subPageOriginModuleId;
        _activeSubPageId = null;
        _subPageOriginModuleId = null;
        _subPages.ClearActive();
        int seq = ++_layerSeq;
        if (_normalLayerDirty || _builtLayoutKey != _vm.ComputeLayoutKey(_palette.IsDark)) BuildNormalLayerUi();
        else UpdateControlsInPlace();
        QuickPanelShellHelper.CrossSlideLayers(
            SubPageLayerRoot, NormalScroller, -QuickPanelMotion.SubPageSlideDip, QuickPanelMotion.SubPageDurationMs,
            isStillCurrent: () => seq == _layerSeq && _activeSubPageId is null && !_editMode,
            onIncomingReady: () => { if (restoreFocus && !string.IsNullOrEmpty(originId)) _renderer.FocusModule(originId, preferChevron: true); });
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
            int targetHPx = Math.Clamp(rawHPx, 120, Math.Max(120, bounds.WorkArea.Bottom - topY - marginPx));
            if (hasLive && Math.Abs(targetHPx - curH) <= 1) return;
            _lastX = x; _lastExitY = bounds.Monitor.Top - targetHPx + 1; _lastWidthPx = wPx; _lastHeightPx = targetHPx;
            _anchorBottomY = topY + targetHPx; _lastMonitor = bounds.MonitorHandle;
            _animator.SetPositionAndSize(x, topY, wPx, targetHPx, behindTaskbar: false, hMon: bounds.MonitorHandle);
            return;
        }

        int bottomY = hasLive ? curY + curH : (_anchorBottomY > 0 ? _anchorBottomY : bounds.WorkArea.Bottom - marginPx);
        int clampedHPx = Math.Clamp(rawHPx, 120, Math.Max(120, bottomY - bounds.WorkArea.Top - marginPx));
        if (hasLive && Math.Abs(clampedHPx - curH) <= 1) return;
        _lastX = x; _lastWidthPx = wPx; _lastHeightPx = clampedHPx; _anchorBottomY = bottomY; _lastMonitor = bounds.MonitorHandle;
        // Single atomic bottom-anchored resize avoids repeated multi-frame DComp upward footer jitter.
        _animator.SetPositionAndSize(x, bottomY - clampedHPx, wPx, clampedHPx, behindTaskbar: false, hMon: bounds.MonitorHandle);
    }

    private double ComputeMaxBodyDip()
    {
        var b = WindowInterop.GetActiveMonitorBounds(preferCursorMonitor: true);
        double maxBody = Math.Min(580, Math.Max(260, (b.WorkArea.Height / b.Scale) - 74));
        NormalScroller.MaxHeight = maxBody;
        EditScroller.MaxHeight = maxBody;
        SubPageScroller.MaxHeight = Math.Max(200, maxBody - 52);
        return maxBody;
    }

    private static double MeasureDesiredH(FrameworkElement el, double w)
    {
        el.Measure(new Windows.Foundation.Size(w, double.PositiveInfinity));
        return el.DesiredSize.Height;
    }

    private double MeasureNormalHeightDip()
    {
        double maxBody = ComputeMaxBodyDip(), h = MeasureDesiredH(NormalModulesHost, NormalWidthDip - 2);
        return h > 120 ? Math.Min(maxBody, Math.Ceiling(h)) + 50 : 340;
    }

    private double MeasureSubPageHeightDip() => MeasureNormalHeightDip();

    private double MeasureEditHeightDip()
    {
        double maxBody = ComputeMaxBodyDip(), h = MeasureDesiredH(EditBodyStack, NormalWidthDip - 2);
        return Math.Max(h > 120 ? Math.Min(maxBody, Math.Ceiling(h)) + 50 : 380, MeasureNormalHeightDip());
    }

    private double MeasureFlyoutHeightDip() =>
        _editMode ? MeasureEditHeightDip()
        : _activeSubPageId is not null ? MeasureSubPageHeightDip()
        : MeasureNormalHeightDip();

    private void OnEditModulesClicked(object sender, RoutedEventArgs e) => SetEditMode(!_editMode);
    private void OnSubPageBackClicked(object sender, RoutedEventArgs e) => CloseSubPage();
    private void OnInitialFocusSinkLostFocus(object sender, RoutedEventArgs e) => InitialFocusSink.IsTabStop = false;

    private void SetEditMode(bool enable)
    {
        if (_editMode == enable) return;
        int seq = ++_layerSeq;
        bool wasOnSubPage = _activeSubPageId is not null;
        UIElement outgoing = wasOnSubPage ? SubPageLayerRoot : NormalScroller;
        _activeSubPageId = null;
        _subPageOriginModuleId = null;

        if (enable)
        {
            _normalReorder.Cancel(); _editMode = true; _pendingLayoutRebuild = false;
            UpdateEditButtonVisual(); _vm.SetSurfaceState(_isOpen, editMode: true); BuildEditLayerUi();
            // Keep the unused background layer hidden so entering Edit from a sub-page never flashes NormalScroller.
            QuickPanelShellHelper.ResetLayerInstant(wasOnSubPage ? NormalScroller : SubPageLayerRoot, visible: false);
            QuickPanelShellHelper.FadeSwitchLayers(
                outgoing, EditLayerRoot,
                () => { if (wasOnSubPage) _subPages.ClearActive(SubPageHost); EditScroller.ChangeView(null, 0, null, disableAnimation: true); MorphToHeightAnchored(MeasureEditHeightDip()); },
                () => seq == _layerSeq && _isOpen && _editMode);
        }
        else
        {
            _subPages.ClearActive(SubPageHost);
            QuickPanelShellHelper.ResetLayerInstant(SubPageLayerRoot, visible: false);
            _editReorder.Cancel(); _renderer.InvalidateEditPendingAnimations(); _editMode = false; _pendingLayoutRebuild = false;
            UpdateEditButtonVisual(); _vm.SetSurfaceState(_isOpen, editMode: false);
            if (_normalLayerDirty || _builtLayoutKey != _vm.ComputeLayoutKey(_palette.IsDark)) BuildNormalLayerUi();
            else UpdateControlsInPlace();
            QuickPanelShellHelper.FadeSwitchLayers(
                EditLayerRoot, NormalScroller,
                () => { NormalScroller.ChangeView(null, 0, null, disableAnimation: true); MorphToHeightAnchored(MeasureNormalHeightDip()); },
                () => seq == _layerSeq && _isOpen && !_editMode);
        }
    }

    private void OnResetModulesClicked(object sender, RoutedEventArgs e)
    {
        _renderer.InvalidateEditPendingAnimations();
        _vm.ResetDefaultModules();
        _normalLayerDirty = true;
        BuildEditLayerUi();
        SyncSizeAndRestPlacement(smoothMorph: true);
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated && _isOpen)
        {
            if (IsAnyDragging || _editReorder.WasRecentDrag(250) || _normalReorder.WasRecentDrag(250))
                return;

            _lastDeactivatedTick = Environment.TickCount64;
            HideFlyout();
        }
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            if (_activeSubPageId is not null)
                CloseSubPage();
            else if (_editMode)
                SetEditMode(false);
            else
                HideFlyout();
            return;
        }

        bool alt = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (alt && e.Key == VirtualKey.Left && _activeSubPageId is not null) { CloseSubPage(); e.Handled = true; return; }

        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

        if (ctrl && _activeSubPageId is null && e.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down)
        {
            if (QuickPanelShellHelper.TryReorderFocusedModule(Content.XamlRoot, e.Key, _vm, _renderer, () =>
            {
                if (_editMode) { _normalLayerDirty = true; BuildEditLayerUi(); }
                else { BuildNormalLayerUi(); }
                SyncSizeAndRestPlacement(smoothMorph: true);
            }))
                e.Handled = true;
            return;
        }

        if (_activeSubPageId is null && !_editMode && e.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down)
        {
            if (QuickPanelShellHelper.TryMoveFocusInGrid(Content.XamlRoot, e.Key, _vm, _renderer))
                e.Handled = true;
        }
    }

    private void OnBatteryFooterClicked(object sender, RoutedEventArgs e) { HideFlyout(); _navigator.OpenSettings("battery"); }
    private void OnMonitorClicked(object sender, RoutedEventArgs e) { HideFlyout(); _navigator.ToggleMonitor(); }
    private void OnSettingsClicked(object sender, RoutedEventArgs e) { HideFlyout(); _navigator.OpenSettings(); }
}

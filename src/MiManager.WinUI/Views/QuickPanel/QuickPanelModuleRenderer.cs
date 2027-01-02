using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MiManager.Contracts;
using MiManager.Extensions;
using MiManager.Localization;
using MiManager.WinUI.Controls;
using MiManager.WinUI.Controls.Reorder;
using MiManager.WinUI.Helpers;
using MiManager.WinUI.Views.QuickPanel.Controls;
using MiManager.Wmi;

namespace MiManager.WinUI.Views.QuickPanel;

/// <summary>
/// Builds and updates all 16 Quick Settings modules using reusable Fluent controls
/// (<see cref="QuickTileControl"/>, <see cref="QuickSplitTileControl"/>, <see cref="QuickSliderControl"/>),
/// animated sliding Performance Mode selector,
/// clickable tabular live telemetry &amp; Battery/PD Charger widgets, normal-mode long-press drag targets, and Edit-mode drawer.
/// </summary>
internal sealed class QuickPanelModuleRenderer
{
    private sealed class ModePillHandles
    {
        public required PerfMode Mode;
        public required Button Pill;
        public required IconElement Icon;
        public required TextBlock Label;
        public required int Row;
        public required int Col;
    }

    private readonly QuickPanelPalette _palette;
    private readonly QuickPanelViewModel _vm;
    private readonly Func<bool> _isEditMode;
    private readonly Func<bool> _isDragging;
    private readonly Func<bool> _shouldSuppressTileClick;
    private readonly Action _hideFlyoutForExternalLaunch;
    private readonly Action _onOpenMonitor;
    private readonly Action<string> _onOpenSettingsRoute;
    private readonly Action<string, string> _onOpenSubPage;
    private readonly Func<string, bool> _isSubPageAvailable;
    private readonly Action _onEditLayoutMutated;

    private readonly Dictionary<string, QuickTileControl> _tileControls = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, QuickSplitTileControl> _splitControls = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ModePillHandles> _modeHandles = [];
    private readonly List<(string Id, Border OverlayBorder, FrameworkElement Wrapper, Button RmBtn, bool IsCompact)> _editTargets = [];
    private readonly List<(string Id, FrameworkElement Wrapper, bool IsCompact)> _normalTargets = [];
    private int _editBuildSeq;
    private bool _editRemoveInFlight;

    private Grid? _perfGrid;
    private Border? _perfActivePill;
    private int _perfCols;
    private TextBlock? _perfActiveLabel;
    private QuickSliderControl? _brightnessSlider;
    private QuickSliderControl? _volumeSlider;
    private TextBlock? _statPowerText;
    private TextBlock? _statCpuText;
    private TextBlock? _statRamText;
    private TextBlock? _statTempText;
    private TextBlock? _batPctText;
    private TextBlock? _batWattsText;
    private TextBlock? _batSubText;
    private ContentControl? _batIconHost;

    public QuickPanelModuleRenderer(
        QuickPanelPalette palette,
        QuickPanelViewModel vm,
        Func<bool> isEditMode,
        Func<bool> isDragging,
        Func<bool> shouldSuppressTileClick,
        Action hideFlyoutForExternalLaunch,
        Action onOpenMonitor,
        Action<string> onOpenSettingsRoute,
        Action<string, string> onOpenSubPage,
        Func<string, bool> isSubPageAvailable,
        Action onEditLayoutMutated)
    {
        _palette = palette;
        _vm = vm;
        _isEditMode = isEditMode;
        _isDragging = isDragging;
        _shouldSuppressTileClick = shouldSuppressTileClick;
        _hideFlyoutForExternalLaunch = hideFlyoutForExternalLaunch;
        _onOpenMonitor = onOpenMonitor;
        _onOpenSettingsRoute = onOpenSettingsRoute;
        _onOpenSubPage = onOpenSubPage;
        _isSubPageAvailable = isSubPageAvailable;
        _onEditLayoutMutated = onEditLayoutMutated;
    }

    public void BuildNormalLayer(StackPanel host, CanvasReorderController? normalReorder = null)
    {
        var cfg = _vm.Snapshot.Config;
        _tileControls.Clear();
        _splitControls.Clear();
        _modeHandles.Clear();
        _normalTargets.Clear();
        _perfGrid = null;
        _perfActivePill = null;
        _perfActiveLabel = null;
        _brightnessSlider = null;
        _volumeSlider = null;
        _statPowerText = _statCpuText = _statRamText = _statTempText = null;
        _batPctText = _batWattsText = _batSubText = null;
        _batIconHost = null;

        host.Children.Clear();

        var enabledIds = _vm.GetEnabledModuleIds();
        var pendingToggles = new List<FrameworkElement>();

        void FlushToggleGrid()
        {
            if (pendingToggles.Count == 0) return;
            host.Children.Add(CreateThreeColumnToggleGrid(pendingToggles));
            pendingToggles.Clear();
        }

        foreach (string id in enabledIds)
        {
            var def = QuickSettingsModules.Find(id);
            if (def is null) continue;

            if (def.Kind == QuickModuleKind.Toggle)
            {
                FrameworkElement? tile = TryBuildToggleTile(id, cfg, forceShowInEdit: false, bindLiveHandles: true);
                if (tile is null) continue;

                var wrap = new Border { Background = _palette.Transparent, Child = tile };
                if (normalReorder is not null)
                    normalReorder.Attach(wrap, id, isAdd: false, visualToDim: wrap, handledEventsToo: true);
                _normalTargets.Add((id, wrap, IsCompact: true));
                pendingToggles.Add(wrap);
                continue;
            }

            FlushToggleGrid();

            UIElement? block = BuildBlockModule(id, cfg, forceShowInEdit: false, bindLiveHandles: true);
            if (block is null) continue;
            var blockWrap = new Border { Background = _palette.Transparent, Child = block };
            // Sliders must never hijack hold/scrub as drag-reorder.
            bool skipNormalDrag = def.Kind == QuickModuleKind.Slider;
            if (normalReorder is not null && !skipNormalDrag)
                normalReorder.Attach(blockWrap, id, isAdd: false, visualToDim: blockWrap, handledEventsToo: true);
            _normalTargets.Add((id, blockWrap, IsCompact: false));
            host.Children.Add(blockWrap);
        }
        FlushToggleGrid();

        int setCount = _tileControls.Count + _splitControls.Count;
        int pos = 1;
        foreach (string id in enabledIds)
        {
            if (_tileControls.TryGetValue(id, out var tc))
            {
                AutomationProperties.SetPositionInSet(tc.Pill, pos++);
                AutomationProperties.SetSizeOfSet(tc.Pill, setCount);
            }
            else if (_splitControls.TryGetValue(id, out var sc))
            {
                AutomationProperties.SetPositionInSet(sc.PrimaryButton, pos++);
                AutomationProperties.SetSizeOfSet(sc.PrimaryButton, setCount);
            }
        }
    }

    public void InvalidateEditPendingAnimations()
    {
        ++_editBuildSeq;
        _editRemoveInFlight = false;
    }

    public void BuildEditLayer(
        StackPanel modulesHost,
        StackPanel drawerHost,
        CanvasReorderController reorderController)
    {
        InvalidateEditPendingAnimations();
        var cfg = _vm.Snapshot.Config;
        _editTargets.Clear();
        modulesHost.Children.Clear();

        var enabledIds = _vm.GetEnabledModuleIds();
        var pendingToggles = new List<FrameworkElement>();

        void FlushToggleGrid()
        {
            if (pendingToggles.Count == 0) return;
            modulesHost.Children.Add(CreateThreeColumnToggleGrid(pendingToggles));
            pendingToggles.Clear();
        }

        foreach (string id in enabledIds)
        {
            var def = QuickSettingsModules.Find(id);
            if (def is null) continue;

            if (def.Kind == QuickModuleKind.Toggle)
            {
                FrameworkElement? tile = TryBuildToggleTile(id, cfg, forceShowInEdit: true, bindLiveHandles: false);
                if (tile is null) continue;
                pendingToggles.Add(WrapEditableModule(id, tile, isCompactTile: true, enabledIds, reorderController));
                continue;
            }

            FlushToggleGrid();

            UIElement? block = BuildBlockModule(id, cfg, forceShowInEdit: true, bindLiveHandles: false);
            if (block is null) continue;
            modulesHost.Children.Add(WrapEditableModule(id, block, isCompactTile: false, enabledIds, reorderController));
        }
        FlushToggleGrid();
        BuildDrawerUi(drawerHost, reorderController);
    }

    public void UpdateControlsInPlace()
    {
        var cfg = _vm.Snapshot.Config;

        foreach (var kv in _tileControls)
        {
            var (label, isActive, isEnabled) = ResolveToggleState(kv.Key, cfg);
            kv.Value.UpdateState(label, isActive, isEnabled);
        }

        foreach (var kv in _splitControls)
        {
            var (label, isActive, isEnabled) = ResolveToggleState(kv.Key, cfg);
            bool chevronEnabled = _isSubPageAvailable(kv.Value.SubPageId);
            kv.Value.UpdateState(label, isActive, isEnabled, chevronEnabled);
        }

        if (_perfActiveLabel is not null)
            _perfActiveLabel.Text = _vm.CurrentMode is PerfMode cm && PerfModeInfo.LocalizationKey(cm) is string mk ? Loc.T(mk) : "";

        UpdatePerfModeVisuals(animate: true);

        if (_brightnessSlider is not null && _vm.Brightness is int bri)
        {
            _brightnessSlider.ApplyTheme();
            _brightnessSlider.SetState(bri);
        }

        if (_volumeSlider is not null && _vm.Volume is int vol)
        {
            _volumeSlider.ApplyTheme();
            _volumeSlider.SetState(vol, _vm.Muted, SpeakerGlyphFor(vol, _vm.Muted));
        }

        UpdateLiveStatsInPlace();
    }

    public void UpdateLiveStatsInPlace()
    {
        if (_statPowerText is not null)
            _statPowerText.Text = float.IsNaN(_vm.PowerWatts) ? "—" : $"{MathF.Abs(_vm.PowerWatts):0.0}W";
        if (_statCpuText is not null)
            _statCpuText.Text = float.IsNaN(_vm.CpuPercent) ? "—" : $"{Math.Clamp(_vm.CpuPercent, 0, 100):0}%";
        if (_statRamText is not null)
            _statRamText.Text = float.IsNaN(_vm.RamPercent) ? "—" : $"{Math.Clamp(_vm.RamPercent, 0, 100):0}%";
        if (_statTempText is not null)
            _statTempText.Text = float.IsNaN(_vm.TempCelsius) ? "—" : $"{MathF.Round(_vm.TempCelsius):0}°";
        UpdateBatteryChargerInPlace();
    }

    private void UpdateBatteryChargerInPlace()
    {
        if (_batPctText is null || _batWattsText is null || _batSubText is null) return;
        var st = _vm.Snapshot.State;
        var cfg = _vm.Snapshot.Config;
        _batPctText.Text = st.BatteryPercent is int pct ? $"{pct}%" : "—";
        _batWattsText.Text = float.IsNaN(_vm.PowerWatts) ? "—" : $"{(_vm.PowerWatts >= 0 ? "+" : "")}{_vm.PowerWatts:0.0}W";

        var parts = new List<string>(3);
        if (_vm.AdapterWatts > 0)
            parts.Add($"{ForkLoc.T("ext.qp.bat.adapter")}: {_vm.AdapterWatts}W");
        if (cfg.WeakChargerWatts > 0 && _vm.AdapterWatts > 0 && _vm.AdapterWatts < cfg.WeakChargerWatts)
            parts.Add(ForkLoc.T("ext.qp.bat.weak"));
        if (_vm.BatteryHealthPercent is int hp)
            parts.Add($"{ForkLoc.T("ext.qp.bat.health")}: {hp}%");
        _batSubText.Text = parts.Count > 0 ? string.Join(" · ", parts) : ForkLoc.T("ext.battery.status");

        if (_batIconHost is not null)
        {
            bool weak = cfg.WeakChargerWatts > 0 && _vm.AdapterWatts > 0 && _vm.AdapterWatts < cfg.WeakChargerWatts;
            var icon = weak ? FluentRegularIcon.BatteryWarning
                : st.IsAcOnline ? FluentRegularIcon.BatteryCharge
                : FluentRegularIcon.Battery8;
            _batIconHost.Content = FluentIcons.CreateRegularIcon(icon, 20, _palette.PrimaryText);
        }
    }

    public bool FocusModule(string moduleId, bool preferChevron = false)
    {
        if (_isEditMode())
        {
            var match = _editTargets.FirstOrDefault(t => string.Equals(t.Id, moduleId, StringComparison.OrdinalIgnoreCase));
            return match.RmBtn is not null && match.RmBtn.Focus(FocusState.Keyboard);
        }
        if (_tileControls.TryGetValue(moduleId, out var tile))
            return tile.Pill.Focus(FocusState.Keyboard);
        if (_splitControls.TryGetValue(moduleId, out var split))
        {
            if (preferChevron && split.ChevronButton.IsEnabled && split.ChevronButton.Focus(FocusState.Keyboard))
                return true;
            return split.PrimaryButton.Focus(FocusState.Keyboard);
        }
        return false;
    }

    public (bool IsCompact, double HeightDip) GetModuleSimulatedSize(string moduleId)
    {
        var def = QuickSettingsModules.Find(moduleId);
        if (def is null) return (true, 84.0);
        return def.Kind switch
        {
            QuickModuleKind.Toggle => (true, 84.0),
            QuickModuleKind.Slider => (false, 34.0),
            QuickModuleKind.Widget => (false, string.Equals(moduleId, "battery_charger", StringComparison.OrdinalIgnoreCase) ? 60.0 : 52.0),
            QuickModuleKind.Expandable => (false, 46.0),
            QuickModuleKind.ModeSelector => (false, EstimatePerfModeHeight()),
            _ => (true, 84.0),
        };
    }

    private double EstimatePerfModeHeight()
    {
        int count = Math.Max(1, _vm.Snapshot.State.VisiblePerfModes.Length);
        int cols = count switch { <= 2 => count, 4 => 2, _ => 3 };
        int rows = (int)Math.Ceiling(count / (double)cols);
        return 24.0 + 10.0 + rows * 36.0 + (rows - 1) * 6.0;
    }

    public IReadOnlyList<CanvasReorderTarget> GetEditReorderTargets()
    {
        // Use wrapper (exact layout bounds), NEVER overlayBorder (-2/-3 margin), so SimulateLayout never drifts!
        var list = new List<CanvasReorderTarget>(_editTargets.Count);
        foreach (var (id, _, wrapper, _, isCompact) in _editTargets)
            list.Add(new CanvasReorderTarget(id, wrapper, SplitHorizontally: isCompact, VisualElement: wrapper));
        return list;
    }

    public IReadOnlyList<CanvasReorderTarget> GetNormalReorderTargets()
    {
        var list = new List<CanvasReorderTarget>(_normalTargets.Count);
        foreach (var (id, wrapper, isCompact) in _normalTargets)
            list.Add(new CanvasReorderTarget(id, wrapper, SplitHorizontally: isCompact, VisualElement: wrapper));
        return list;
    }

    public void ApplyDragHoverVisuals(
        ReorderHitDecision hit,
        Border availableTrayBorder,
        Brush? drawerNormalBorder,
        Brush? drawerNormalBg,
        Border tailDropIndicator)
    {
        foreach (var (_, vis, _, _, _) in _editTargets)
        {
            vis.BorderBrush = _palette.Transparent;
            vis.BorderThickness = new Thickness(0);
            vis.Background = _palette.Transparent;
        }

        if (hit.Kind == ReorderHitKind.RemoveZone)
        {
            availableTrayBorder.BorderBrush = _palette.DangerBorder;
            availableTrayBorder.Background = _palette.DangerFill;
        }
        else
        {
            availableTrayBorder.BorderBrush = drawerNormalBorder;
            availableTrayBorder.Background = drawerNormalBg;
        }

        tailDropIndicator.Background = _palette.Accent;
        tailDropIndicator.Opacity = hit.Kind == ReorderHitKind.TailZone ? 1.0 : 0.0;
    }

    public FrameworkElement CreateDragGhost(string moduleId)
    {
        var def = QuickSettingsModules.Find(moduleId);
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                def is not null
                    ? FluentIcons.CreateRegularIcon(def.Icon, 15, _palette.PrimaryText)
                    : new FontIcon { Glyph = "\uE713", FontSize = 14, Foreground = _palette.PrimaryText },
                new TextBlock
                {
                    Text = def is not null ? ForkLoc.T(def.TitleKey) : moduleId,
                    FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = _palette.PrimaryText,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };

        var ghost = new Border
        {
            Padding = new Thickness(12, 9, 14, 9),
            CornerRadius = new CornerRadius(6),
            Background = _palette.CreateDragGhostBackground(),
            BorderBrush = _palette.Accent,
            BorderThickness = new Thickness(1.5),
            Opacity = 0.96,
            Child = row,
        };
        ghost.Measure(new Windows.Foundation.Size(340, 80));
        return ghost;
    }

    public static (string Glyph, string Text) FormatFooterStatus(HardwareStateSnapshot st)
    {
        bool online = st.IsAcOnline;
        string glyph = online ? "\uEA93" : "\uE83F";
        string battText = st.BatteryPercent is int pct ? $"{pct}%" : "—";
        if (online)
        {
            battText += st.AdapterWatts > 0
                ? $" · {Loc.T("osd.charger.watts", st.AdapterWatts)}"
                : $" · {Loc.T("osd.charging")}";
        }
        return (glyph, battText);
    }

    private (string Label, bool IsActive, bool IsEnabled) ResolveToggleState(string id, HardwareConfigSnapshot cfg) =>
        id switch
        {
            "charge_care" => (cfg.ChargeCareEnabled ? $"{Loc.T("panel.charge")} ({cfg.CareLimitPercent}%)" : Loc.T("panel.charge"), cfg.ChargeCareEnabled, true),
            "travel_mode" => ($"{Loc.T("panel.travel")} ({cfg.TravelLimitPercent}%)", cfg.TravelModeEnabled, cfg.ChargeCareEnabled),
            "auto_hz" => ($"{cfg.AcRefreshRateHz}/{cfg.BatteryRefreshRateHz} Hz", cfg.AutoRefreshRateEnabled, cfg.RefreshRateFeatureEnabled),
            "owl_awake" => (Loc.T("panel.awake"), cfg.AwakeActive, cfg.OwlFeatureEnabled),
            "touchpad" => (Loc.T("panel.touchpad"), _vm.TouchpadOn, _vm.TouchpadAvailable),
            "touchscreen" => (Loc.T("panel.touchscreen"), _vm.TouchscreenOn, _vm.TouchscreenAvailable),
            "cleaning_mode" => (
                _vm.Cleaning.IsTimerRunning
                    ? $"{_vm.Cleaning.RemainingSeconds / 60:00}:{_vm.Cleaning.RemainingSeconds % 60:00}"
                    : ForkLoc.T("ext.qp.mod.cleaning"),
                _vm.Cleaning.IsAnyLocked,
                true),
            "auto_brightness" => (ForkLoc.T("ext.qp.mod.autobright"), cfg.AutoBrightnessEnabled, _vm.Snapshot.Capabilities.HasAmbientLightSensor),
            "tray_metric" => (ForkLoc.T("ext.qp.mod.traymetric"), cfg.TrayMetricEnabled, true),
            "quick_share" => (
                _vm.ResolveActiveQuickShare() is not null
                    ? ForkLoc.T("ext.qp.mod.quickshare")
                    : ForkLoc.T("ext.qp.mod.quickshare.get"),
                false,
                true),
            _ => (id, false, false),
        };

    private static Grid CreateThreeColumnToggleGrid(List<FrameworkElement> tiles)
    {
        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 12 };
        for (int c = 0; c < 3; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int rows = (int)Math.Ceiling(tiles.Count / 3.0);
        for (int r = 0; r < rows; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int i = 0; i < tiles.Count; i++)
        {
            Grid.SetRow(tiles[i], i / 3);
            Grid.SetColumn(tiles[i], i % 3);
            grid.Children.Add(tiles[i]);
        }
        return grid;
    }

    private FrameworkElement WrapEditableModule(
        string moduleId,
        UIElement inner,
        bool isCompactTile,
        List<string> enabledIds,
        CanvasReorderController reorderController)
    {
        var host = new Grid();
        host.Children.Add(inner);

        var overlayBorder = new Border
        {
            CornerRadius = new CornerRadius(7),
            Margin = new Thickness(isCompactTile ? -2 : -3),
            Background = _palette.Transparent,
            BorderBrush = _palette.Transparent,
            BorderThickness = new Thickness(0),
            IsHitTestVisible = false,
        };
        host.Children.Add(overlayBorder);

        var shield = new Border { Background = _palette.Transparent };
        shield.PointerEntered += (_, _) =>
        {
            if (_isEditMode() && !_isDragging())
            {
                overlayBorder.Background = _palette.EditHoverBg;
                overlayBorder.BorderBrush = _palette.EditHoverBorder;
                overlayBorder.BorderThickness = new Thickness(1);
            }
        };
        shield.PointerExited += (_, _) =>
        {
            if (!_isDragging())
            {
                overlayBorder.Background = _palette.Transparent;
                overlayBorder.BorderBrush = _palette.Transparent;
                overlayBorder.BorderThickness = new Thickness(0);
            }
        };
        host.Children.Add(shield);

        var wrapper = new Border
        {
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = _palette.Transparent,
            Child = host,
        };

        var rmBtn = new Button
        {
            Width = 20,
            Height = 20,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(10),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -4, -4, 0),
            IsEnabled = enabledIds.Count > 1,
            Tag = moduleId,
            Background = _palette.EditBadgeBg,
            BorderBrush = _palette.EditBadgeBorder,
            BorderThickness = new Thickness(1),
            Content = new FontIcon { Glyph = "\uE711", FontSize = 9, Foreground = _palette.PrimaryText },
        };
        AutomationProperties.SetName(rmBtn, $"Remove {moduleId}");
        int buildSeq = _editBuildSeq;
        rmBtn.Click += (_, _) =>
        {
            if (_editRemoveInFlight || buildSeq != _editBuildSeq || !_isEditMode()) return;
            var current = _vm.GetEnabledModuleIds();
            if (current.Count <= 1) return;
            _editRemoveInFlight = true;
            rmBtn.IsEnabled = false;
            QuickPanelMotion.AnimateRemoveExit(wrapper, () =>
            {
                if (buildSeq != _editBuildSeq || !_isEditMode())
                {
                    _editRemoveInFlight = false;
                    return;
                }
                _editRemoveInFlight = false;
                var live = _vm.GetEnabledModuleIds();
                if (live.Count <= 1) return;
                if (live.RemoveAll(id => string.Equals(id, moduleId, StringComparison.OrdinalIgnoreCase)) > 0)
                {
                    _vm.SaveEnabledModuleIds(live);
                    _onEditLayoutMutated();
                }
            });
        };
        host.Children.Add(rmBtn);

        reorderController.Attach(shield, moduleId, isAdd: false, visualToDim: wrapper);
        _editTargets.Add((moduleId, overlayBorder, wrapper, rmBtn, isCompactTile));
        return wrapper;
    }

    private void BuildDrawerUi(StackPanel drawerHost, CanvasReorderController reorderController)
    {
        drawerHost.Children.Clear();

        drawerHost.Children.Add(new TextBlock
        {
            Text = ForkLoc.T("ext.qp.drawer.title"),
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = _palette.PrimaryText,
        });
        drawerHost.Children.Add(new TextBlock
        {
            Text = ForkLoc.T("ext.qp.drawer.hint"),
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 11,
            Foreground = _palette.SecondaryText,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4),
        });

        var enabled = _vm.GetEnabledModuleIds();
        var available = QuickSettingsModules.Catalog
            .Where(m => !enabled.Contains(m.Id, StringComparer.OrdinalIgnoreCase))
            .ToList();

        if (available.Count == 0)
        {
            drawerHost.Children.Add(new TextBlock
            {
                Text = ForkLoc.T("ext.qp.drawer.empty"),
                FontSize = 11.5,
                Foreground = _palette.SecondaryText,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0),
            });
            return;
        }

        var chipGrid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        chipGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        chipGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int chipRows = (int)Math.Ceiling(available.Count / 2.0);
        for (int r = 0; r < chipRows; r++)
            chipGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int i = 0; i < available.Count; i++)
        {
            var def = available[i];
            string addId = def.Id;
            string kindText = ForkLoc.T(def.Kind switch
            {
                QuickModuleKind.Toggle => "ext.qp.kind.toggle",
                QuickModuleKind.Slider => "ext.qp.kind.slider",
                QuickModuleKind.Widget => "ext.qp.kind.widget",
                QuickModuleKind.Expandable => "ext.qp.kind.expandable",
                _ => "ext.qp.kind.modes",
            });

            var row = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = GridLength.Auto },
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto },
                },
                ColumnSpacing = 7,
            };

            row.Children.Add(new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(5),
                Background = _palette.Transparent,
                Child = FluentIcons.CreateRegularIcon(def.Icon, 13, _palette.PrimaryText),
            });

            var txtStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 0 };
            txtStack.Children.Add(new TextBlock
            {
                Text = ForkLoc.T(def.TitleKey),
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = _palette.PrimaryText,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            txtStack.Children.Add(new TextBlock
            {
                Text = kindText,
                FontSize = 10,
                Foreground = _palette.SecondaryText,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            Grid.SetColumn(txtStack, 1);
            row.Children.Add(txtStack);

            var addBtn = new Button
            {
                Width = 22,
                Height = 22,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(4),
                Content = new FontIcon { Glyph = "\uE710", FontSize = 10, Foreground = _palette.PrimaryText },
            };
            _palette.ApplySubtleButtonStates(addBtn);
            addBtn.Click += (_, _) =>
            {
                if (!enabled.Contains(addId, StringComparer.OrdinalIgnoreCase))
                {
                    enabled.Add(addId);
                    _vm.SaveEnabledModuleIds(enabled);
                    _onEditLayoutMutated();
                }
            };
            Grid.SetColumn(addBtn, 2);
            row.Children.Add(addBtn);

            var card = new Border
            {
                Padding = new Thickness(7, 6, 5, 6),
                CornerRadius = new CornerRadius(6),
                Background = _palette.InactivePillBg,
                BorderBrush = _palette.InactivePillBorder,
                BorderThickness = new Thickness(1),
                Child = row,
            };
            card.PointerEntered += (_, _) =>
            {
                if (!_isDragging())
                {
                    card.Background = _palette.PillHoverBg;
                    card.BorderBrush = _palette.EditHoverBorder;
                }
            };
            card.PointerExited += (_, _) =>
            {
                card.Background = _palette.InactivePillBg;
                card.BorderBrush = _palette.InactivePillBorder;
            };
            ToolTipService.SetToolTip(card, ForkLoc.T(def.TitleKey));
            reorderController.Attach(card, addId, isAdd: true, visualToDim: card);
            Grid.SetRow(card, i / 2);
            Grid.SetColumn(card, i % 2);
            chipGrid.Children.Add(card);
        }

        drawerHost.Children.Add(chipGrid);
    }

    private FrameworkElement? TryBuildToggleTile(string id, HardwareConfigSnapshot cfg, bool forceShowInEdit, bool bindLiveHandles)
    {
        var def = QuickSettingsModules.Find(id);
        if (def is null) return null;

        switch (id)
        {
            case "charge_care":
                return BuildSplitTile(
                    id, QuickSettingsModules.SubPageChargeLimit, def.Icon,
                    cfg.ChargeCareEnabled ? $"{Loc.T("panel.charge")} ({cfg.CareLimitPercent}%)" : Loc.T("panel.charge"),
                    ForkLoc.T("ext.qp.sub.care.tip"),
                    cfg.ChargeCareEnabled, isEnabled: true,
                    chevronEnabled: _isSubPageAvailable(QuickSettingsModules.SubPageChargeLimit),
                    _vm.ToggleChargeCare, bindLiveHandles);

            case "travel_mode":
                return BuildSplitTile(
                    id, QuickSettingsModules.SubPageTravelMode, def.Icon,
                    $"{Loc.T("panel.travel")} ({cfg.TravelLimitPercent}%)",
                    ForkLoc.T("ext.qp.sub.travel.tip"),
                    cfg.TravelModeEnabled, isEnabled: cfg.ChargeCareEnabled,
                    chevronEnabled: _isSubPageAvailable(QuickSettingsModules.SubPageTravelMode),
                    _vm.ToggleTravelMode, bindLiveHandles);

            case "auto_hz" when cfg.RefreshRateFeatureEnabled || forceShowInEdit:
                return BuildSplitTile(
                    id, QuickSettingsModules.SubPageRefreshRate, def.Icon,
                    $"{cfg.AcRefreshRateHz}/{cfg.BatteryRefreshRateHz} Hz",
                    ForkLoc.T("ext.qp.sub.hz.tip"),
                    cfg.AutoRefreshRateEnabled,
                    isEnabled: cfg.RefreshRateFeatureEnabled,
                    chevronEnabled: _isSubPageAvailable(QuickSettingsModules.SubPageRefreshRate),
                    _vm.ToggleAutoRefreshRate, bindLiveHandles);

            case "owl_awake" when cfg.OwlFeatureEnabled || forceShowInEdit:
                return BuildSplitTile(
                    id, QuickSettingsModules.SubPageOwlAwake, def.Icon,
                    Loc.T("panel.awake"),
                    ForkLoc.T("ext.qp.sub.owl.tip"),
                    cfg.AwakeActive, isEnabled: cfg.OwlFeatureEnabled,
                    chevronEnabled: _isSubPageAvailable(QuickSettingsModules.SubPageOwlAwake),
                    _vm.ToggleAwake, bindLiveHandles);

            case "touchpad" when _vm.TouchpadAvailable || forceShowInEdit:
                return BuildSplitTile(
                    id, QuickSettingsModules.SubPageTouchpad, def.Icon,
                    Loc.T("panel.touchpad"),
                    ForkLoc.T("ext.qp.sub.tp.tip"),
                    _vm.TouchpadOn, isEnabled: _vm.TouchpadAvailable,
                    chevronEnabled: _isSubPageAvailable(QuickSettingsModules.SubPageTouchpad),
                    _vm.ToggleTouchpad, bindLiveHandles);

            case "touchscreen" when _vm.TouchscreenAvailable || forceShowInEdit:
                return BuildSimpleTile(
                    id, def.Icon,
                    Loc.T("panel.touchscreen"),
                    _vm.TouchscreenOn, isEnabled: _vm.TouchscreenAvailable,
                    _vm.ToggleTouchscreen, bindLiveHandles);

            case "cleaning_mode":
                return BuildSplitTile(
                    id, QuickSettingsModules.SubPageCleaning, def.Icon,
                    _vm.Cleaning.IsTimerRunning
                        ? $"{_vm.Cleaning.RemainingSeconds / 60:00}:{_vm.Cleaning.RemainingSeconds % 60:00}"
                        : ForkLoc.T("ext.qp.mod.cleaning"),
                    ForkLoc.T("ext.qp.sub.cleaning.tip"),
                    _vm.Cleaning.IsAnyLocked, isEnabled: true,
                    chevronEnabled: _isSubPageAvailable(QuickSettingsModules.SubPageCleaning),
                    () =>
                    {
                        if (_vm.Cleaning.IsAnyLocked) _vm.Cleaning.UnlockAll();
                        else _onOpenSubPage(QuickSettingsModules.SubPageCleaning, id);
                    },
                    bindLiveHandles);

            case "auto_brightness" when _vm.Snapshot.Capabilities.HasAmbientLightSensor || forceShowInEdit:
                return BuildSplitTile(
                    id, QuickSettingsModules.SubPageAutoBrightness, def.Icon,
                    ForkLoc.T("ext.qp.mod.autobright"),
                    ForkLoc.T("ext.qp.sub.autobright.tip"),
                    cfg.AutoBrightnessEnabled, isEnabled: _vm.Snapshot.Capabilities.HasAmbientLightSensor,
                    chevronEnabled: _isSubPageAvailable(QuickSettingsModules.SubPageAutoBrightness),
                    _vm.ToggleAutoBrightness, bindLiveHandles);

            case "tray_metric":
                return BuildSplitTile(
                    id, QuickSettingsModules.SubPageTrayMetric, def.Icon,
                    ForkLoc.T("ext.qp.mod.traymetric"),
                    ForkLoc.T("ext.qp.sub.tray.tip"),
                    cfg.TrayMetricEnabled, isEnabled: true,
                    chevronEnabled: _isSubPageAvailable(QuickSettingsModules.SubPageTrayMetric),
                    _vm.ToggleTrayMetric, bindLiveHandles);

            case "quick_share" when _vm.Preferences.QuickShareTileVisible || forceShowInEdit:
                return BuildQuickShareTile(id, def.Icon, bindLiveHandles);

            default:
                return null;
        }
    }

    private FrameworkElement BuildQuickShareTile(string id, FluentRegularIcon icon, bool bindLiveHandles)
    {
        var det = _vm.QuickShareResult;
        var active = _vm.ResolveActiveQuickShare();
        string label = active is not null
            ? ForkLoc.T("ext.qp.mod.quickshare")
            : ForkLoc.T("ext.qp.mod.quickshare.get");
        Action onClick = active is not null
            ? () => { _hideFlyoutForExternalLaunch(); _vm.LaunchQuickShareOrDownload(); }
            : () => { _hideFlyoutForExternalLaunch(); _vm.OpenQuickShareDownload(); };

        if (det?.HasBoth == true)
        {
            return BuildSplitTile(
                id, QuickSettingsModules.SubPageQuickShare, icon,
                label, ForkLoc.T("ext.qp.sub.qs.tip"),
                isActive: false, isEnabled: true, chevronEnabled: true,
                onClick, bindLiveHandles);
        }

        return BuildSimpleTile(id, icon, label, isActive: false, isEnabled: true, onClick, bindLiveHandles);
    }

    private FrameworkElement BuildSimpleTile(
        string id,
        FluentRegularIcon icon,
        string label,
        bool isActive,
        bool isEnabled,
        Action onClick,
        bool bindLiveHandles)
    {
        var tile = new QuickTileControl(
            id, icon, label, isActive, isEnabled, _palette, onClick,
            suppressClick: _shouldSuppressTileClick,
            bindClick: bindLiveHandles);
        if (bindLiveHandles)
            _tileControls[id] = tile;
        return tile;
    }

    private FrameworkElement BuildSplitTile(
        string id,
        string subPageId,
        FluentRegularIcon icon,
        string label,
        string chevronTip,
        bool isActive,
        bool isEnabled,
        bool chevronEnabled,
        Action onToggle,
        bool bindLiveHandles)
    {
        var tile = new QuickSplitTileControl(
            id, subPageId, icon, label, chevronTip,
            isActive, isEnabled, chevronEnabled, _palette,
            onToggle,
            onOpenSubPage: () => _onOpenSubPage(subPageId, id),
            suppressClick: _shouldSuppressTileClick,
            bindClick: bindLiveHandles);
        if (bindLiveHandles)
            _splitControls[id] = tile;
        return tile;
    }

    private UIElement? BuildBlockModule(string id, HardwareConfigSnapshot cfg, bool forceShowInEdit, bool bindLiveHandles) =>
        id switch
        {
            "perf_modes" => BuildPerfModeSection(bindLiveHandles),
            "brightness_slider" => _vm.Brightness is int bri
                ? BuildBrightnessSliderModule(bri, bindLiveHandles)
                : (forceShowInEdit ? BuildBrightnessSliderModule(70, bindLiveHandles: false) : null),
            "volume_slider" => _vm.Volume is int vol
                ? BuildVolumeSliderModule(vol, bindLiveHandles)
                : (forceShowInEdit ? BuildVolumeSliderModule(50, bindLiveHandles: false) : null),
            "live_stats" => BuildLiveStatsWidget(bindLiveHandles),
            "battery_charger" => BuildBatteryChargerWidget(bindLiveHandles),
            _ => null,
        };

    private UIElement BuildBrightnessSliderModule(int brightness, bool bindLiveHandles)
    {
        var slider = new QuickSliderControl(
            _palette,
            accessibleName: ForkLoc.T("ext.qp.mod.brightness"),
            initialValue: brightness,
            isMuted: false,
            staticIcon: FluentRegularIcon.BrightnessHigh,
            dynamicGlyph: null,
            onIconClicked: null,
            onValueChanged: bindLiveHandles ? val => _vm.SetBrightness(val) : null,
            formatTooltip: (v, _) => $"{v}%");

        if (bindLiveHandles)
            _brightnessSlider = slider;
        return slider;
    }

    private UIElement BuildVolumeSliderModule(int volume, bool bindLiveHandles)
    {
        var slider = new QuickSliderControl(
            _palette,
            accessibleName: ForkLoc.T("ext.qp.mod.volume"),
            initialValue: volume,
            isMuted: _vm.Muted,
            staticIcon: null,
            dynamicGlyph: SpeakerGlyphFor(volume, _vm.Muted),
            onIconClicked: bindLiveHandles ? _vm.ToggleMute : null,
            onValueChanged: bindLiveHandles ? val =>
            {
                _vm.SetVolume(val);
                _volumeSlider?.SetState(val, val == 0, SpeakerGlyphFor(val, val == 0));
            } : null,
            formatTooltip: (v, m) => m ? ForkLoc.T("ext.qp.muted") : $"{v}%");

        if (bindLiveHandles)
            _volumeSlider = slider;
        return slider;
    }

    private UIElement BuildPerfModeSection(bool bindLiveHandles)
    {
        var wrap = new StackPanel { Spacing = 8 };
        var hdr = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        hdr.Children.Add(new TextBlock
        {
            Text = Loc.T("menu.perf"),
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = _palette.SecondaryText,
        });
        var activeTxt = new TextBlock
        {
            Text = _vm.CurrentMode is PerfMode cm && PerfModeInfo.LocalizationKey(cm) is string mk ? Loc.T(mk) : "",
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 11.5,
            Foreground = _palette.SecondaryText,
        };
        if (bindLiveHandles)
            _perfActiveLabel = activeTxt;
        Grid.SetColumn(activeTxt, 1);
        hdr.Children.Add(activeTxt);
        wrap.Children.Add(hdr);

        var grid = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        var modes = _vm.Snapshot.State.VisiblePerfModes;
        int cols = modes.Length switch { <= 2 => Math.Max(1, modes.Length), 4 => 2, _ => 3 };
        int modeRows = (int)Math.Ceiling(modes.Length / (double)cols);
        for (int c = 0; c < cols; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < modeRows; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });

        var activePill = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = _palette.Accent,
            BorderBrush = _palette.AccentPillBorder,
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Opacity = 0,
        };
        Grid.SetRow(activePill, 0);
        Grid.SetColumn(activePill, 0);
        grid.Children.Add(activePill);

        if (bindLiveHandles)
        {
            _perfGrid = grid;
            _perfActivePill = activePill;
            _perfCols = cols;
            grid.SizeChanged += (_, _) => UpdatePerfModeVisuals(animate: false);
        }

        for (int i = 0; i < modes.Length; i++)
        {
            int r = i / cols;
            int c = i % cols;
            var (btn, icon, lbl) = BuildModeButton(modes[i], _vm.CurrentMode == modes[i], bindLiveHandles);
            Grid.SetRow(btn, r);
            Grid.SetColumn(btn, c);
            grid.Children.Add(btn);
            if (bindLiveHandles)
                _modeHandles.Add(new ModePillHandles { Mode = modes[i], Pill = btn, Icon = icon, Label = lbl, Row = r, Col = c });
        }

        wrap.Children.Add(new Border
        {
            Padding = new Thickness(4),
            CornerRadius = new CornerRadius(8),
            Background = _palette.InactivePillBg,
            BorderBrush = _palette.InactivePillBorder,
            BorderThickness = new Thickness(1),
            Child = grid,
        });

        if (bindLiveHandles)
            UpdatePerfModeVisuals(animate: false);
        return wrap;
    }

    private void UpdatePerfModeVisuals(bool animate, PerfMode? optimisticMode = null)
    {
        if (_perfGrid is null || _perfActivePill is null || _modeHandles.Count == 0)
            return;

        PerfMode? targetMode = optimisticMode ?? _vm.CurrentMode;
        ModePillHandles? activeHandle = _modeHandles.FirstOrDefault(m => m.Mode == targetMode);
        if (activeHandle is null)
        {
            _perfActivePill.Opacity = 0;
        }
        else
        {
            _perfActivePill.Background = _palette.Accent;
            _perfActivePill.BorderBrush = _palette.AccentPillBorder;
            _perfActivePill.Opacity = 1;

            double totalW = _perfGrid.ActualWidth;
            int cols = Math.Max(1, _perfCols);
            const double colGap = 6.0;
            const double rowGap = 6.0;
            if (totalW > 1)
            {
                double cellW = Math.Max(0, (totalW - colGap * (cols - 1)) / cols);
                float tx = (float)(activeHandle.Col * (cellW + colGap));
                float ty = (float)(activeHandle.Row * (36.0 + rowGap));
                if (animate)
                    QuickPanelMotion.AnimateTranslationSpring(_perfActivePill, tx, ty, isSettle: true);
                else
                    QuickPanelMotion.SetTranslation(_perfActivePill, tx, ty);
            }
        }

        foreach (var mh in _modeHandles)
        {
            bool active = targetMode == mh.Mode;
            var fg = active ? _palette.AccentForeground : _palette.PrimaryText;
            mh.Pill.Background = _palette.Transparent;
            mh.Pill.BorderBrush = _palette.Transparent;
            mh.Pill.Foreground = fg;
            mh.Icon.Foreground = fg;
            mh.Label.Foreground = fg;
            mh.Label.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            mh.Pill.Resources["ButtonBackgroundPointerOver"] = active ? _palette.Transparent : _palette.SubtleHoverBg;
            mh.Pill.Resources["ButtonBackgroundPressed"] = active ? _palette.Transparent : _palette.SubtlePressedBg;
            mh.Pill.Resources["ButtonBorderBrushPointerOver"] = _palette.Transparent;
            mh.Pill.Resources["ButtonBorderBrushPressed"] = _palette.Transparent;
            mh.Pill.Resources["ButtonForegroundPointerOver"] = fg;
            mh.Pill.Resources["ButtonForegroundPressed"] = fg;
            AutomationProperties.SetItemStatus(mh.Pill, active ? "Selected" : "");
        }
    }

    private (Button Btn, IconElement Icon, TextBlock Label) BuildModeButton(PerfMode mode, bool active, bool bindLiveHandles)
    {
        FluentRegularIcon iconKind = mode switch
        {
            PerfMode.Eco => FluentRegularIcon.LeafTwo,
            PerfMode.Quiet => FluentRegularIcon.WeatherMoon,
            PerfMode.Balance => FluentRegularIcon.Scales,
            PerfMode.Auto => FluentRegularIcon.FlashAuto,
            PerfMode.Turbo => FluentRegularIcon.Rocket,
            PerfMode.FullSpeed => FluentRegularIcon.TopSpeed,
            _ => FluentRegularIcon.FlashAuto,
        };
        string label = Loc.T(PerfModeInfo.LocalizationKey(mode) ?? "mode.auto");
        var fgBrush = active ? _palette.AccentForeground : _palette.PrimaryText;

        var icon = FluentIcons.CreateRegularIcon(iconKind, 14, fgBrush);
        var txt = new TextBlock
        {
            Text = label,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 12,
            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = fgBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { icon, txt },
        };

        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(6, 2, 6, 2),
            CornerRadius = new CornerRadius(6),
            Background = active ? _palette.Accent : _palette.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = fgBrush,
            UseSystemFocusVisuals = true,
            Content = row,
        };
        QuickPanelMotion.AttachPressSquash(btn, 0.975f);
        ToolTipService.SetToolTip(btn, label);
        AutomationProperties.SetName(btn, label);
        if (bindLiveHandles)
        {
            btn.Click += (_, _) =>
            {
                if (_shouldSuppressTileClick()) return;
                UpdatePerfModeVisuals(animate: true, optimisticMode: mode);
                _vm.SetPerfMode(mode);
            };
        }
        return (btn, icon, txt);
    }

    private UIElement BuildLiveStatsWidget(bool bindLiveHandles)
    {
        var grid = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
        };

        TextBlock AddStat(int col, string lbl, string val)
        {
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Spacing = 1 };
            sp.Children.Add(new TextBlock
            {
                Text = lbl,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 10,
                Foreground = _palette.SecondaryText,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            var valTxt = new TextBlock
            {
                Text = val,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = _palette.PrimaryText,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(valTxt, FontNumeralAlignment.Tabular);
            sp.Children.Add(valTxt);
            Grid.SetColumn(sp, col);
            grid.Children.Add(sp);
            return valTxt;
        }

        var pwr = AddStat(0, "PWR", float.IsNaN(_vm.PowerWatts) ? "—" : $"{MathF.Abs(_vm.PowerWatts):0.0}W");
        var cpu = AddStat(1, "CPU", float.IsNaN(_vm.CpuPercent) ? "—" : $"{Math.Clamp(_vm.CpuPercent, 0, 100):0}%");
        var ram = AddStat(2, "RAM", float.IsNaN(_vm.RamPercent) ? "—" : $"{Math.Clamp(_vm.RamPercent, 0, 100):0}%");
        var tmp = AddStat(3, "TMP", float.IsNaN(_vm.TempCelsius) ? "—" : $"{MathF.Round(_vm.TempCelsius):0}°");
        if (bindLiveHandles)
        {
            _statPowerText = pwr;
            _statCpuText = cpu;
            _statRamText = ram;
            _statTempText = tmp;
        }

        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 8, 10, 8),
            CornerRadius = new CornerRadius(6),
            Background = _palette.InactivePillBg,
            BorderBrush = _palette.InactivePillBorder,
            BorderThickness = new Thickness(1),
            UseSystemFocusVisuals = true,
            Content = grid,
        };
        _palette.ApplyPillButtonStates(btn, active: false, isEnabled: true);
        QuickPanelMotion.AttachPressSquash(btn, 0.98f);
        string tip = Loc.T("menu.monitor");
        ToolTipService.SetToolTip(btn, tip);
        AutomationProperties.SetName(btn, tip);
        if (bindLiveHandles)
        {
            btn.Click += (_, _) =>
            {
                if (_shouldSuppressTileClick()) return;
                _onOpenMonitor();
            };
        }
        return btn;
    }

    private UIElement BuildBatteryChargerWidget(bool bindLiveHandles)
    {
        var st = _vm.Snapshot.State;
        var cfg = _vm.Snapshot.Config;
        bool weak = cfg.WeakChargerWatts > 0 && _vm.AdapterWatts > 0 && _vm.AdapterWatts < cfg.WeakChargerWatts;
        var iconHost = new ContentControl
        {
            VerticalAlignment = VerticalAlignment.Center,
            Content = FluentIcons.CreateRegularIcon(
                weak ? FluentRegularIcon.BatteryWarning : st.IsAcOnline ? FluentRegularIcon.BatteryCharge : FluentRegularIcon.Battery8,
                20, _palette.PrimaryText),
        };

        var pctText = new TextBlock
        {
            Text = st.BatteryPercent is int pct ? $"{pct}%" : "—",
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = _palette.PrimaryText,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(pctText, FontNumeralAlignment.Tabular);

        var wattsText = new TextBlock
        {
            Text = float.IsNaN(_vm.PowerWatts) ? "—" : $"{(_vm.PowerWatts >= 0 ? "+" : "")}{_vm.PowerWatts:0.0}W",
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = _palette.SecondaryText,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(wattsText, FontNumeralAlignment.Tabular);

        var subParts = new List<string>(3);
        if (_vm.AdapterWatts > 0)
            subParts.Add($"{ForkLoc.T("ext.qp.bat.adapter")}: {_vm.AdapterWatts}W");
        if (weak)
            subParts.Add(ForkLoc.T("ext.qp.bat.weak"));
        if (_vm.BatteryHealthPercent is int hp)
            subParts.Add($"{ForkLoc.T("ext.qp.bat.health")}: {hp}%");

        var subText = new TextBlock
        {
            Text = subParts.Count > 0 ? string.Join(" · ", subParts) : ForkLoc.T("ext.battery.status"),
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 11,
            Foreground = _palette.SecondaryText,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var topLine = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { pctText, wattsText },
        };
        var textCol = new StackPanel
        {
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { topLine, subText },
        };

        var row = new Grid
        {
            ColumnSpacing = 10,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        row.Children.Add(iconHost);
        Grid.SetColumn(textCol, 1);
        row.Children.Add(textCol);
        var chev = new FontIcon { Glyph = "\uE76C", FontSize = 11, Foreground = _palette.SecondaryText, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(chev, 2);
        row.Children.Add(chev);

        if (bindLiveHandles)
        {
            _batIconHost = iconHost;
            _batPctText = pctText;
            _batWattsText = wattsText;
            _batSubText = subText;
        }

        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 9, 12, 9),
            CornerRadius = new CornerRadius(6),
            Background = _palette.InactivePillBg,
            BorderBrush = _palette.InactivePillBorder,
            BorderThickness = new Thickness(1),
            UseSystemFocusVisuals = true,
            Content = row,
        };
        _palette.ApplyPillButtonStates(btn, active: false, isEnabled: true);
        QuickPanelMotion.AttachPressSquash(btn, 0.98f);
        string tip = ForkLoc.T("ext.qp.mod.batterycharger");
        ToolTipService.SetToolTip(btn, tip);
        AutomationProperties.SetName(btn, tip);
        if (bindLiveHandles)
        {
            btn.Click += (_, _) =>
            {
                if (_shouldSuppressTileClick()) return;
                _onOpenSettingsRoute("battery");
            };
        }
        return btn;
    }

    private static string SpeakerGlyphFor(int volume, bool muted)
    {
        if (muted || volume <= 0) return "\uE74F";
        if (volume < 33) return "\uE993";
        if (volume < 66) return "\uE994";
        return "\uE995";
    }
}

using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using XiControl.Contracts;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.WinUI.Controls.Reorder;
using XiControl.Wmi;

namespace XiControl.WinUI.Views.QuickPanel;

/// <summary>
/// Builds and updates all 14 Quick Settings modules in-place, wraps modules for zero-outline
/// edit mode, constructs the available-modules drawer, and renders drag hover/ghost visuals.
/// </summary>
internal sealed class QuickPanelModuleRenderer
{
    private sealed class TileHandles
    {
        public required string Id;
        public required Button Pill;
        public required FontIcon Icon;
        public required TextBlock Caption;
    }

    private sealed class ModePillHandles
    {
        public required PerfMode Mode;
        public required Button Pill;
        public required FontIcon Icon;
        public required TextBlock Label;
    }

    private readonly QuickPanelPalette _palette;
    private readonly QuickPanelViewModel _vm;
    private readonly Func<bool> _isEditMode;
    private readonly Func<bool> _isDragging;
    private readonly Action _hideFlyoutForExternalLaunch;
    private readonly Action _onNormalLayoutToggleChanged;
    private readonly Action _onEditLayoutMutated;

    private readonly Dictionary<string, TileHandles> _tileHandles = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ModePillHandles> _modeHandles = [];
    private readonly List<(int Pct, Button Btn, TextBlock Label)> _carePresetHandles = [];
    private readonly List<(string Id, Border OverlayBorder, bool IsCompact)> _editTargets = [];

    private TextBlock? _perfActiveLabel;
    private Slider? _brightnessSlider;
    private TextBlock? _brightnessValueLabel;
    private Slider? _volumeSlider;
    private FontIcon? _volumeIcon;
    private TextBlock? _volumeValueLabel;
    private TextBlock? _statPowerText;
    private TextBlock? _statCpuText;
    private TextBlock? _statRamText;
    private TextBlock? _statTempText;
    private TextBlock? _careHeaderText;
    private bool _suppressSliderEvents;

    public QuickPanelModuleRenderer(
        QuickPanelPalette palette,
        QuickPanelViewModel vm,
        Func<bool> isEditMode,
        Func<bool> isDragging,
        Action hideFlyoutForExternalLaunch,
        Action onNormalLayoutToggleChanged,
        Action onEditLayoutMutated)
    {
        _palette = palette;
        _vm = vm;
        _isEditMode = isEditMode;
        _isDragging = isDragging;
        _hideFlyoutForExternalLaunch = hideFlyoutForExternalLaunch;
        _onNormalLayoutToggleChanged = onNormalLayoutToggleChanged;
        _onEditLayoutMutated = onEditLayoutMutated;
    }

    public void BuildNormalLayer(StackPanel host)
    {
        var cfg = _vm.Snapshot.Config;
        _tileHandles.Clear();
        _modeHandles.Clear();
        _perfActiveLabel = null;
        _brightnessSlider = null;
        _brightnessValueLabel = null;
        _volumeSlider = null;
        _volumeIcon = null;
        _volumeValueLabel = null;
        _statPowerText = _statCpuText = _statRamText = _statTempText = null;
        _careHeaderText = null;
        _carePresetHandles.Clear();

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
                pendingToggles.Add(tile);
                continue;
            }

            FlushToggleGrid();

            UIElement? block = BuildBlockModule(id, cfg, forceShowInEdit: false, bindLiveHandles: true);
            if (block is null) continue;
            host.Children.Add(block);
        }
        FlushToggleGrid();
    }

    public void BuildEditLayer(
        StackPanel modulesHost,
        StackPanel drawerHost,
        CanvasReorderController reorderController)
    {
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
        var prefs = _vm.Preferences;

        foreach (var kv in _tileHandles)
        {
            var th = kv.Value;
            (string label, bool isActive, bool isEnabled) = kv.Key switch
            {
                "charge_care" => (cfg.ChargeCareEnabled ? $"{Loc.T("panel.charge")} ({cfg.CareLimitPercent}%)" : Loc.T("panel.charge"), cfg.ChargeCareEnabled, true),
                "travel_mode" => ($"{Loc.T("panel.travel")} ({cfg.TravelLimitPercent}%)", cfg.TravelModeEnabled, cfg.ChargeCareEnabled),
                "energy_saver" => (ForkLoc.T("ext.perf.energysaver.label"), _vm.EnergySaverOn, true),
                "auto_hz" => ($"{cfg.AcRefreshRateHz}/{cfg.BatteryRefreshRateHz} Hz", cfg.AutoRefreshRateEnabled, cfg.RefreshRateFeatureEnabled),
                "owl_awake" => (Loc.T("panel.awake"), cfg.AwakeActive, cfg.OwlFeatureEnabled),
                "touchpad" => (Loc.T("panel.touchpad"), _vm.TouchpadOn, _vm.TouchpadAvailable),
                "touchscreen" => (Loc.T("panel.touchscreen"), _vm.TouchscreenOn, _vm.TouchscreenAvailable),
                "five_finger_pinch" => (ForkLoc.T("ext.qp.mod.pinch"), cfg.FiveFingerPinchScreenshot, true),
                "quick_share" => (
                    _vm.ResolveActiveQuickShare() is not null
                        ? ForkLoc.T("ext.qp.mod.quickshare")
                        : ForkLoc.T("ext.qp.mod.quickshare.get"),
                    false,
                    true),
                _ => (th.Caption.Text, false, th.Pill.IsEnabled),
            };

            var fg = isActive ? _palette.AccentForeground : _palette.PrimaryText;
            th.Pill.IsEnabled = isEnabled;
            th.Pill.IsHitTestVisible = isEnabled;
            th.Pill.Background = !isEnabled ? _palette.DisabledPillBg : isActive ? _palette.Accent : _palette.InactivePillBg;
            th.Pill.BorderBrush = !isEnabled ? _palette.InactivePillBorder : isActive ? _palette.Accent : _palette.InactivePillBorder;
            th.Pill.Foreground = fg;
            th.Icon.Foreground = fg;
            th.Icon.Opacity = isEnabled ? 1.0 : 0.42;
            th.Caption.Text = label;
            th.Caption.Foreground = _palette.PrimaryText;
            th.Caption.Opacity = isEnabled ? 0.92 : 0.42;
            _palette.ApplyPillButtonStates(th.Pill, isActive, isEnabled);
            ToolTipService.SetToolTip(th.Pill, label);
        }

        if (_perfActiveLabel is not null)
            _perfActiveLabel.Text = _vm.CurrentMode is PerfMode cm && PerfModeInfo.LocalizationKey(cm) is string mk ? Loc.T(mk) : "";

        foreach (var mh in _modeHandles)
        {
            bool active = _vm.CurrentMode == mh.Mode;
            var fg = active ? _palette.AccentForeground : _palette.PrimaryText;
            mh.Pill.Background = active ? _palette.Accent : _palette.InactivePillBg;
            mh.Pill.BorderBrush = active ? _palette.Accent : _palette.InactivePillBorder;
            mh.Pill.Foreground = fg;
            mh.Icon.Foreground = fg;
            mh.Label.Foreground = fg;
            mh.Label.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            _palette.ApplyPillButtonStates(mh.Pill, active, isEnabled: true);
        }

        _suppressSliderEvents = true;
        try
        {
            if (_brightnessSlider is not null && _vm.Brightness is int bri)
            {
                if (Math.Abs(_brightnessSlider.Value - bri) >= 0.5)
                    _brightnessSlider.Value = bri;
                if (_brightnessValueLabel is not null)
                    _brightnessValueLabel.Text = $"{bri}";
            }
            if (_volumeSlider is not null && _vm.Volume is int vol)
            {
                if (Math.Abs(_volumeSlider.Value - vol) >= 0.5)
                    _volumeSlider.Value = vol;
                if (_volumeIcon is not null)
                    _volumeIcon.Glyph = SpeakerGlyphFor(vol, _vm.Muted);
                if (_volumeValueLabel is not null)
                    _volumeValueLabel.Text = _vm.Muted ? "✕" : $"{vol}";
            }
        }
        finally
        {
            _suppressSliderEvents = false;
        }

        UpdateLiveStatsInPlace();

        if (_careHeaderText is not null)
            _careHeaderText.Text = $"{ForkLoc.T("ext.qp.mod.carepicker")}: {cfg.CareLimitPercent}%";
        foreach (var (pct, btn, lbl) in _carePresetHandles)
        {
            bool cur = cfg.CareLimitPercent == pct;
            var fg = cur ? _palette.AccentForeground : _palette.PrimaryText;
            btn.Background = cur ? _palette.Accent : _palette.InactivePillBg;
            btn.BorderBrush = cur ? _palette.Accent : _palette.InactivePillBorder;
            lbl.Foreground = fg;
            _palette.ApplyPillButtonStates(btn, cur, isEnabled: true);
        }

        _ = prefs;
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
    }

    public IReadOnlyList<CanvasReorderTarget> GetReorderTargets()
    {
        var list = new List<CanvasReorderTarget>(_editTargets.Count);
        foreach (var (id, overlay, isCompact) in _editTargets)
            list.Add(new CanvasReorderTarget(id, overlay, SplitHorizontally: isCompact));
        return list;
    }

    public void ApplyDragHoverVisuals(
        ReorderHitDecision hit,
        Border availableTrayBorder,
        Brush? drawerNormalBorder,
        Brush? drawerNormalBg,
        StackPanel editModulesHost)
    {
        foreach (var (id, vis, isCompact) in _editTargets)
        {
            if (hit.Kind == ReorderHitKind.Target && string.Equals(id, hit.TargetId, StringComparison.OrdinalIgnoreCase))
            {
                vis.BorderBrush = _palette.Accent;
                vis.Background = _palette.AccentFill;
                vis.BorderThickness = isCompact
                    ? (hit.InsertAfter ? new Thickness(1, 1, 3, 1) : new Thickness(3, 1, 1, 1))
                    : (hit.InsertAfter ? new Thickness(1, 1, 1, 3) : new Thickness(1, 3, 1, 1));
            }
            else
            {
                vis.BorderBrush = _palette.Transparent;
                vis.BorderThickness = new Thickness(0);
                vis.Background = _palette.Transparent;
            }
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

        if (hit.Kind == ReorderHitKind.TailZone)
        {
            editModulesHost.BorderBrush = _palette.Accent;
            editModulesHost.BorderThickness = new Thickness(0, 0, 0, 2.5);
        }
        else
        {
            editModulesHost.BorderBrush = null;
            editModulesHost.BorderThickness = new Thickness(0);
        }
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
                new FontIcon
                {
                    Glyph = def?.Glyph ?? "\uE713",
                    FontSize = 14,
                    Foreground = _palette.PrimaryText,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                new TextBlock
                {
                    Text = def is not null ? ForkLoc.T(def.TitleKey) : moduleId,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = _palette.PrimaryText,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };

        var ghost = new Border
        {
            Padding = new Thickness(12, 8, 14, 8),
            CornerRadius = new CornerRadius(7),
            Background = _palette.CreateDragGhostBackground(),
            BorderBrush = _palette.Accent,
            BorderThickness = new Thickness(1.5),
            Opacity = 0.94,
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

    private static Grid CreateThreeColumnToggleGrid(List<FrameworkElement> tiles)
    {
        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 10 };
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

        // Zero-size-shift overlay stays invisible at rest and illuminates only on hover or drag-over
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
            Background = _palette.EditBadgeBg,
            BorderBrush = _palette.EditBadgeBorder,
            BorderThickness = new Thickness(1),
            Content = new FontIcon { Glyph = "\uE711", FontSize = 9, Foreground = _palette.PrimaryText },
        };
        rmBtn.Click += (_, _) =>
        {
            if (enabledIds.Count <= 1) return;
            enabledIds.Remove(moduleId);
            _vm.SaveEnabledModuleIds(enabledIds);
            _onEditLayoutMutated();
        };
        host.Children.Add(rmBtn);

        var wrapper = new Border
        {
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = _palette.Transparent,
            Child = host,
        };

        reorderController.Attach(shield, moduleId, isAdd: false, visualToDim: wrapper);
        _editTargets.Add((moduleId, overlayBorder, isCompactTile));
        return wrapper;
    }

    private void BuildDrawerUi(StackPanel drawerHost, CanvasReorderController reorderController)
    {
        drawerHost.Children.Clear();

        drawerHost.Children.Add(new TextBlock
        {
            Text = ForkLoc.T("ext.qp.drawer.title"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = _palette.PrimaryText,
        });
        drawerHost.Children.Add(new TextBlock
        {
            Text = ForkLoc.T("ext.qp.drawer.hint"),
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
                Background = _palette.InactivePillBg,
                Child = new FontIcon { Glyph = def.Glyph, FontSize = 12, Foreground = _palette.PrimaryText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            });

            var txtStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 0 };
            txtStack.Children.Add(new TextBlock { Text = ForkLoc.T(def.TitleKey), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = _palette.PrimaryText, TextTrimming = TextTrimming.CharacterEllipsis });
            txtStack.Children.Add(new TextBlock { Text = kindText, FontSize = 10, Foreground = _palette.SecondaryText, TextTrimming = TextTrimming.CharacterEllipsis });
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
            reorderController.Attach(card, addId, isAdd: true, visualToDim: card);
            Grid.SetRow(card, i / 2);
            Grid.SetColumn(card, i % 2);
            chipGrid.Children.Add(card);
        }

        drawerHost.Children.Add(chipGrid);
    }

    private FrameworkElement? TryBuildToggleTile(string id, HardwareConfigSnapshot cfg, bool forceShowInEdit, bool bindLiveHandles) =>
        id switch
        {
            "charge_care" => BuildWin11QuickTile(
                id,
                "\uEBA5",
                cfg.ChargeCareEnabled ? $"{Loc.T("panel.charge")} ({cfg.CareLimitPercent}%)" : Loc.T("panel.charge"),
                cfg.ChargeCareEnabled,
                isEnabled: true,
                _vm.ToggleChargeCare,
                bindLiveHandles),

            "travel_mode" => BuildWin11QuickTile(
                id,
                "\uE709",
                $"{Loc.T("panel.travel")} ({cfg.TravelLimitPercent}%)",
                cfg.TravelModeEnabled,
                isEnabled: cfg.ChargeCareEnabled,
                _vm.ToggleTravelMode,
                bindLiveHandles),

            "energy_saver" => BuildWin11QuickTile(
                id,
                "\uEC0A",
                ForkLoc.T("ext.perf.energysaver.label"),
                _vm.EnergySaverOn,
                isEnabled: true,
                () =>
                {
                    _vm.ToggleEnergySaver();
                    UpdateControlsInPlace();
                },
                bindLiveHandles),

            "auto_hz" when (cfg.RefreshRateFeatureEnabled || forceShowInEdit) => BuildWin11QuickTile(
                id,
                "\uE7F4",
                $"{cfg.AcRefreshRateHz}/{cfg.BatteryRefreshRateHz} Hz",
                cfg.AutoRefreshRateEnabled,
                isEnabled: cfg.RefreshRateFeatureEnabled,
                _vm.ToggleAutoRefreshRate,
                bindLiveHandles),

            "owl_awake" when (cfg.OwlFeatureEnabled || forceShowInEdit) => BuildWin11QuickTile(
                id,
                "\uE708",
                Loc.T("panel.awake"),
                cfg.AwakeActive,
                isEnabled: cfg.OwlFeatureEnabled,
                _vm.ToggleAwake,
                bindLiveHandles),

            "touchpad" when (_vm.TouchpadAvailable || forceShowInEdit) => BuildWin11QuickTile(
                id,
                "\uEFA5",
                Loc.T("panel.touchpad"),
                _vm.TouchpadOn,
                isEnabled: _vm.TouchpadAvailable,
                _vm.ToggleTouchpad,
                bindLiveHandles),

            "touchscreen" when (_vm.TouchscreenAvailable || forceShowInEdit) => BuildWin11QuickTile(
                id,
                "\uEDA4",
                Loc.T("panel.touchscreen"),
                _vm.TouchscreenOn,
                isEnabled: _vm.TouchscreenAvailable,
                _vm.ToggleTouchscreen,
                bindLiveHandles),

            "five_finger_pinch" => BuildWin11QuickTile(
                id,
                "\uE722",
                ForkLoc.T("ext.qp.mod.pinch"),
                cfg.FiveFingerPinchScreenshot,
                isEnabled: true,
                () =>
                {
                    _vm.ToggleFiveFingerPinch();
                    UpdateControlsInPlace();
                },
                bindLiveHandles),

            "quick_share" when (_vm.Preferences.QuickShareTileVisible || forceShowInEdit) => BuildQuickShareTile(id, bindLiveHandles),

            _ => null,
        };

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
            "battery_care_picker" => BuildExpandableCarePicker(cfg, bindLiveHandles),
            _ => null,
        };

    private UIElement BuildBrightnessSliderModule(int brightness, bool bindLiveHandles)
    {
        var row = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(32) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = new GridLength(34) },
            },
        };

        row.Children.Add(new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(4),
            Child = new FontIcon
            {
                Glyph = "\uE706",
                FontSize = 16,
                Foreground = _palette.PrimaryText,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        });

        var valTxt = new TextBlock
        {
            Text = $"{brightness}",
            TextAlignment = TextAlignment.Right,
            FontSize = 12,
            Foreground = _palette.SecondaryText,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (bindLiveHandles)
            _brightnessValueLabel = valTxt;

        var slider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            StepFrequency = 1,
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
            Value = brightness,
        };
        if (bindLiveHandles)
        {
            slider.ValueChanged += OnBrightnessSliderChanged;
            _brightnessSlider = slider;
        }
        Grid.SetColumn(slider, 1);
        row.Children.Add(slider);

        Grid.SetColumn(valTxt, 2);
        row.Children.Add(valTxt);
        return row;
    }

    private UIElement BuildVolumeSliderModule(int volume, bool bindLiveHandles)
    {
        var row = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(32) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = new GridLength(34) },
            },
        };

        var volIcon = new FontIcon
        {
            Glyph = SpeakerGlyphFor(volume, _vm.Muted),
            FontSize = 16,
            Foreground = _palette.PrimaryText,
        };
        if (bindLiveHandles)
            _volumeIcon = volIcon;

        var muteBtn = new Button
        {
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            Background = _palette.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            Content = volIcon,
        };
        if (bindLiveHandles)
            muteBtn.Click += (_, _) => _vm.ToggleMute();
        row.Children.Add(muteBtn);

        var valTxt = new TextBlock
        {
            Text = _vm.Muted ? "✕" : $"{volume}",
            TextAlignment = TextAlignment.Right,
            FontSize = 12,
            Foreground = _palette.SecondaryText,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (bindLiveHandles)
            _volumeValueLabel = valTxt;

        var slider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            StepFrequency = 1,
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
            Value = volume,
        };
        if (bindLiveHandles)
        {
            slider.ValueChanged += OnVolumeSliderChanged;
            _volumeSlider = slider;
        }
        Grid.SetColumn(slider, 1);
        row.Children.Add(slider);

        Grid.SetColumn(valTxt, 2);
        row.Children.Add(valTxt);
        return row;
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
        hdr.Children.Add(new TextBlock { Text = Loc.T("menu.perf"), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = _palette.SecondaryText });
        var activeTxt = new TextBlock
        {
            Text = _vm.CurrentMode is PerfMode cm && PerfModeInfo.LocalizationKey(cm) is string mk ? Loc.T(mk) : "",
            FontSize = 11.5,
            Foreground = _palette.SecondaryText,
        };
        if (bindLiveHandles)
            _perfActiveLabel = activeTxt;
        Grid.SetColumn(activeTxt, 1);
        hdr.Children.Add(activeTxt);
        wrap.Children.Add(hdr);

        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        var modes = _vm.Snapshot.State.VisiblePerfModes;
        int cols = modes.Length switch { <= 2 => Math.Max(1, modes.Length), 4 => 2, _ => 3 };
        int modeRows = (int)Math.Ceiling(modes.Length / (double)cols);
        for (int c = 0; c < cols; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < modeRows; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int i = 0; i < modes.Length; i++)
        {
            var btn = BuildModePill(modes[i], _vm.CurrentMode == modes[i], bindLiveHandles);
            Grid.SetRow(btn, i / cols);
            Grid.SetColumn(btn, i % cols);
            grid.Children.Add(btn);
        }
        wrap.Children.Add(grid);
        return wrap;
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
            sp.Children.Add(new TextBlock { Text = lbl, FontSize = 10, Foreground = _palette.SecondaryText, HorizontalAlignment = HorizontalAlignment.Center });
            var valTxt = new TextBlock { Text = val, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = _palette.PrimaryText, HorizontalAlignment = HorizontalAlignment.Center };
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

        return new Border
        {
            Padding = new Thickness(10, 8, 10, 8),
            CornerRadius = new CornerRadius(6),
            Background = _palette.InactivePillBg,
            BorderBrush = _palette.InactivePillBorder,
            BorderThickness = new Thickness(1),
            Child = grid,
        };
    }

    private UIElement BuildExpandableCarePicker(HardwareConfigSnapshot cfg, bool bindLiveHandles)
    {
        var outer = new Border
        {
            Padding = new Thickness(10, 8, 10, 8),
            CornerRadius = new CornerRadius(6),
            Background = _palette.InactivePillBg,
            BorderBrush = _palette.InactivePillBorder,
            BorderThickness = new Thickness(1),
        };

        var root = new StackPanel { Spacing = 8 };
        var hdrBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = _palette.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2),
        };
        var hdrRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        var careHeader = new TextBlock
        {
            Text = $"{ForkLoc.T("ext.qp.mod.carepicker")}: {cfg.CareLimitPercent}%",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = _palette.PrimaryText,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (bindLiveHandles)
            _careHeaderText = careHeader;
        hdrRow.Children.Add(careHeader);
        var chev = new FontIcon
        {
            Glyph = _vm.CarePickerExpanded ? "\uE70E" : "\uE70D",
            FontSize = 11,
            Foreground = _palette.SecondaryText,
        };
        Grid.SetColumn(chev, 1);
        hdrRow.Children.Add(chev);
        hdrBtn.Content = hdrRow;
        if (bindLiveHandles)
        {
            hdrBtn.Click += (_, _) =>
            {
                _vm.CarePickerExpanded = !_vm.CarePickerExpanded;
                _onNormalLayoutToggleChanged();
            };
        }
        root.Children.Add(hdrBtn);

        if (_vm.CarePickerExpanded)
        {
            var pills = new Grid { ColumnSpacing = 6 };
            var presets = _vm.Snapshot.Capabilities.ChargeCarePresets;
            for (int c = 0; c < presets.Length; c++)
                pills.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            for (int i = 0; i < presets.Length; i++)
            {
                int pct = presets[i];
                bool cur = cfg.CareLimitPercent == pct;
                var fg = cur ? _palette.AccentForeground : _palette.PrimaryText;
                var lbl = new TextBlock { Text = $"{pct}%", FontSize = 11.5, Foreground = fg, HorizontalAlignment = HorizontalAlignment.Center };
                var pBtn = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Height = 30,
                    Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(5),
                    Background = cur ? _palette.Accent : _palette.InactivePillBg,
                    BorderBrush = cur ? _palette.Accent : _palette.InactivePillBorder,
                    BorderThickness = new Thickness(1),
                    Content = lbl,
                };
                _palette.ApplyPillButtonStates(pBtn, cur, isEnabled: true);
                if (bindLiveHandles)
                {
                    pBtn.Click += (_, _) =>
                    {
                        _vm.SetCareLimit(pct);
                        UpdateControlsInPlace();
                    };
                    _carePresetHandles.Add((pct, pBtn, lbl));
                }
                Grid.SetColumn(pBtn, i);
                pills.Children.Add(pBtn);
            }
            root.Children.Add(pills);
        }

        outer.Child = root;
        return outer;
    }

    private FrameworkElement BuildQuickShareTile(string id, bool bindLiveHandles = true)
    {
        var active = _vm.ResolveActiveQuickShare();
        if (active is not null)
        {
            return BuildWin11QuickTile(
                id,
                "\uE72D",
                ForkLoc.T("ext.qp.mod.quickshare"),
                isActive: false,
                isEnabled: true,
                () =>
                {
                    _hideFlyoutForExternalLaunch();
                    _vm.LaunchQuickShareOrDownload();
                },
                bindLiveHandles);
        }

        return BuildWin11QuickTile(
            id,
            "\uE72D",
            ForkLoc.T("ext.qp.mod.quickshare.get"),
            isActive: false,
            isEnabled: true,
            () =>
            {
                _hideFlyoutForExternalLaunch();
                _vm.OpenQuickShareDownload();
            },
            bindLiveHandles);
    }

    private FrameworkElement BuildWin11QuickTile(string id, string glyph, string label, bool isActive, bool isEnabled, Action onClick, bool bindLiveHandles = true)
    {
        var fgBrush = isActive ? _palette.AccentForeground : _palette.PrimaryText;

        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 17,
            Foreground = fgBrush,
            Opacity = isEnabled ? 1.0 : 0.42,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var pill = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 46,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            IsEnabled = isEnabled,
            IsHitTestVisible = isEnabled,
            Background = !isEnabled ? _palette.DisabledPillBg : isActive ? _palette.Accent : _palette.InactivePillBg,
            BorderBrush = !isEnabled ? _palette.InactivePillBorder : isActive ? _palette.Accent : _palette.InactivePillBorder,
            Foreground = fgBrush,
            BorderThickness = new Thickness(1),
            Content = icon,
        };
        _palette.ApplyPillButtonStates(pill, isActive, isEnabled);
        if (isEnabled && bindLiveHandles)
            pill.Click += (_, _) => onClick();

        var caption = new TextBlock
        {
            Text = label,
            FontSize = 11.5,
            Foreground = _palette.PrimaryText,
            Opacity = isEnabled ? 0.92 : 0.42,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        ToolTipService.SetToolTip(pill, label);

        if (bindLiveHandles)
            _tileHandles[id] = new TileHandles { Id = id, Pill = pill, Icon = icon, Caption = caption };

        var wrapper = new StackPanel { Spacing = 5, HorizontalAlignment = HorizontalAlignment.Stretch };
        wrapper.Children.Add(pill);
        wrapper.Children.Add(caption);
        return wrapper;
    }

    private Button BuildModePill(PerfMode mode, bool active, bool bindLiveHandles = true)
    {
        string glyph = mode switch
        {
            PerfMode.Eco => "\uEC0A",
            PerfMode.Quiet => "\uE708",
            PerfMode.Balance => "\uEC49",
            PerfMode.Auto => "\uEC4A",
            PerfMode.Turbo => "\uE945",
            PerfMode.FullSpeed => "\uECAD",
            _ => "\uEC4A",
        };
        string label = Loc.T(PerfModeInfo.LocalizationKey(mode) ?? "mode.auto");
        var fgBrush = active ? _palette.AccentForeground : _palette.PrimaryText;

        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 14,
            Foreground = fgBrush,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var txt = new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = fgBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { icon, txt },
        };

        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 36,
            Padding = new Thickness(8, 4, 8, 4),
            CornerRadius = new CornerRadius(6),
            Background = active ? _palette.Accent : _palette.InactivePillBg,
            BorderBrush = active ? _palette.Accent : _palette.InactivePillBorder,
            Foreground = fgBrush,
            BorderThickness = new Thickness(1),
            Content = row,
        };
        _palette.ApplyPillButtonStates(btn, active, isEnabled: true);
        ToolTipService.SetToolTip(btn, label);
        if (bindLiveHandles)
        {
            btn.Click += (_, _) => _vm.SetPerfMode(mode);
            _modeHandles.Add(new ModePillHandles { Mode = mode, Pill = btn, Icon = icon, Label = txt });
        }
        return btn;
    }

    private void OnBrightnessSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressSliderEvents) return;
        int val = (int)Math.Round(e.NewValue);
        if (_brightnessValueLabel is not null)
            _brightnessValueLabel.Text = $"{val}";
        _vm.SetBrightness(val);
    }

    private void OnVolumeSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressSliderEvents) return;
        int val = (int)Math.Round(e.NewValue);
        if (_volumeValueLabel is not null)
            _volumeValueLabel.Text = val == 0 ? "✕" : $"{val}";
        if (_volumeIcon is not null)
            _volumeIcon.Glyph = SpeakerGlyphFor(val, val == 0);
        _vm.SetVolume(val);
    }

    private static string SpeakerGlyphFor(int volume, bool muted)
    {
        if (muted || volume <= 0) return "\uE74F";
        if (volume < 33) return "\uE993";
        if (volume < 66) return "\uE994";
        return "\uE995";
    }
}

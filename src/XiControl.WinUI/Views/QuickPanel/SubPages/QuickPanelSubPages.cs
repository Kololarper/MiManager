using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;

namespace XiControl.WinUI.Views.QuickPanel.SubPages;

/// <summary>
/// Builds and updates Quick Settings inline sub-pages:
/// Charge Limit (<see cref="QuickSettingsModules.SubPageChargeLimit"/>),
/// Refresh Rate (<see cref="QuickSettingsModules.SubPageRefreshRate"/>),
/// and Quick Share Provider (<see cref="QuickSettingsModules.SubPageQuickShare"/>).
/// </summary>
internal sealed class QuickPanelSubPages
{
    private readonly QuickPanelPalette _palette;
    private readonly QuickPanelViewModel _vm;
    private readonly DispatcherQueue _dispatcher;
    private readonly Action<string> _openSettingsRoute;
    private readonly Action _hideAndLaunchQuickShare;

    private string? _activeId;
    private ToggleSwitch? _careToggle;
    private ChargeLimitSliderControl? _careSlider;
    private TextBlock? _careValueText;
    private TextBlock? _careHintText;
    private Border? _careErrorCard;
    private TextBlock? _careErrorText;

    private ToggleSwitch? _autoHzToggle;
    private readonly List<(int Hz, Button Btn)> _acHzButtons = [];
    private readonly List<(int Hz, Button Btn)> _batHzButtons = [];

    private Button? _googleBtn;
    private Button? _samsungBtn;
    private FontIcon? _googleCheck;
    private FontIcon? _samsungCheck;

    public QuickPanelSubPages(
        QuickPanelPalette palette,
        QuickPanelViewModel vm,
        DispatcherQueue dispatcher,
        Action<string> openSettingsRoute,
        Action hideAndLaunchQuickShare)
    {
        _palette = palette;
        _vm = vm;
        _dispatcher = dispatcher;
        _openSettingsRoute = openSettingsRoute;
        _hideAndLaunchQuickShare = hideAndLaunchQuickShare;
    }

    public string GetTitle(string subPageId) => subPageId switch
    {
        QuickSettingsModules.SubPageChargeLimit => Loc.T("panel.charge"),
        QuickSettingsModules.SubPageRefreshRate => ForkLoc.T("ext.qp.mod.hz"),
        QuickSettingsModules.SubPageQuickShare => ForkLoc.T("ext.qp.mod.quickshare"),
        _ => "",
    };

    public void Build(string subPageId, StackPanel host)
    {
        _activeId = subPageId;
        _careToggle = null;
        _careSlider = null;
        _careValueText = null;
        _careHintText = null;
        _careErrorCard = null;
        _careErrorText = null;
        _autoHzToggle = null;
        _acHzButtons.Clear();
        _batHzButtons.Clear();
        _googleBtn = _samsungBtn = null;
        _googleCheck = _samsungCheck = null;
        host.Children.Clear();

        switch (subPageId)
        {
            case QuickSettingsModules.SubPageChargeLimit:
                BuildChargeLimitPage(host);
                break;
            case QuickSettingsModules.SubPageRefreshRate:
                BuildRefreshRatePage(host);
                break;
            case QuickSettingsModules.SubPageQuickShare:
                BuildQuickSharePage(host);
                break;
        }
    }

    public void UpdateInPlace()
    {
        var cfg = _vm.Snapshot.Config;
        var caps = _vm.Snapshot.Capabilities;
        if (_activeId == QuickSettingsModules.SubPageChargeLimit)
        {
            if (_careToggle is not null && _careToggle.IsOn != cfg.ChargeCareEnabled)
                _careToggle.IsOn = cfg.ChargeCareEnabled;
            var (careState, careOverridden) = caps.ResolveFeature("BatteryCare", r => r.BatteryCare, _vm.Preferences.CapabilityOverrides);
            bool careUsable = careState != XiControl.SystemIntegration.FeatureSupportState.Unsupported || careOverridden;
            _careSlider?.SetEnabled(cfg.ChargeCareEnabled && careUsable);
            _careSlider?.SetValue(cfg.CareLimitPercent, animate: true);
            _careSlider?.RefreshTheme();
            if (_careValueText is not null)
                _careValueText.Text = $"{cfg.CareLimitPercent}%";
            if (_careHintText is not null)
                _careHintText.Text = CareHintFor(cfg.CareLimitPercent);
        }
        else if (_activeId == QuickSettingsModules.SubPageRefreshRate)
        {
            if (_autoHzToggle is not null && _autoHzToggle.IsOn != cfg.AutoRefreshRateEnabled)
                _autoHzToggle.IsOn = cfg.AutoRefreshRateEnabled;
            foreach (var (hz, btn) in _acHzButtons)
            {
                btn.IsEnabled = cfg.RefreshRateFeatureEnabled;
                StyleHzChip(btn, active: cfg.AcRefreshRateHz == hz);
            }
            foreach (var (hz, btn) in _batHzButtons)
            {
                btn.IsEnabled = cfg.RefreshRateFeatureEnabled;
                StyleHzChip(btn, active: cfg.BatteryRefreshRateHz == hz);
            }
        }
        else if (_activeId == QuickSettingsModules.SubPageQuickShare)
        {
            bool isSamsung = string.Equals(_vm.Preferences.QuickShareProvider, "samsung", StringComparison.OrdinalIgnoreCase);
            if (_googleCheck is not null) _googleCheck.Visibility = isSamsung ? Visibility.Collapsed : Visibility.Visible;
            if (_samsungCheck is not null) _samsungCheck.Visibility = isSamsung ? Visibility.Visible : Visibility.Collapsed;
            if (_googleBtn is not null) StyleProviderRow(_googleBtn, selected: !isSamsung);
            if (_samsungBtn is not null) StyleProviderRow(_samsungBtn, selected: isSamsung);
        }
    }

    private void BuildChargeLimitPage(StackPanel host)
    {
        var cfg = _vm.Snapshot.Config;
        var caps = _vm.Snapshot.Capabilities;

        var toggleRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            ColumnSpacing = 8,
        };
        toggleRow.Children.Add(new TextBlock
        {
            Text = ForkLoc.T("ext.battery.care.title"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = _palette.PrimaryText,
            VerticalAlignment = VerticalAlignment.Center,
        });
        _careToggle = new ToggleSwitch
        {
            IsOn = cfg.ChargeCareEnabled,
            MinWidth = 0,
            OnContent = "",
            OffContent = "",
            VerticalAlignment = VerticalAlignment.Center,
        };
        _careToggle.Toggled += (_, _) =>
        {
            if (_careToggle.IsOn != _vm.Snapshot.Config.ChargeCareEnabled)
                _vm.ToggleChargeCare();
        };
        AutomationProperties.SetName(_careToggle, ForkLoc.T("ext.battery.care.title"));
        Grid.SetColumn(_careToggle, 1);
        toggleRow.Children.Add(_careToggle);
        host.Children.Add(WrapCard(toggleRow));

        var sliderHeader = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        sliderHeader.Children.Add(new TextBlock
        {
            Text = ForkLoc.T("ext.qp.mod.carepicker"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = _palette.SecondaryText,
            VerticalAlignment = VerticalAlignment.Center,
        });
        _careValueText = new TextBlock
        {
            Text = $"{cfg.CareLimitPercent}%",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = _palette.Accent,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_careValueText, 1);
        sliderHeader.Children.Add(_careValueText);

        var presets = caps.ChargeCarePresets.Length > 0 ? caps.ChargeCarePresets : [40, 50, 60, 70, 80];
        _careSlider = new ChargeLimitSliderControl(
            presets,
            cfg.CareLimitPercent,
            cfg.ChargeCareEnabled,
            () => _palette.IsDark,
            onCommitted: target =>
            {
                if (_careErrorCard is not null)
                    _careErrorCard.Visibility = Visibility.Collapsed;
                if (_careValueText is not null) _careValueText.Text = $"{target}%";
                if (_careHintText is not null) _careHintText.Text = CareHintFor(target);

                _ = Task.Run(async () =>
                {
                    var res = await _vm.SetCareLimitWithResultAsync(target).ConfigureAwait(false);
                    int actual = _vm.Snapshot.Config.CareLimitPercent;
                    if (!res.Succeeded || actual != target)
                    {
                        _dispatcher.TryEnqueue(() =>
                        {
                            if (_activeId != QuickSettingsModules.SubPageChargeLimit) return;
                            _careSlider?.SetValue(actual, animate: true);
                            if (_careValueText is not null) _careValueText.Text = $"{actual}%";
                            if (_careHintText is not null) _careHintText.Text = CareHintFor(actual);
                            if (_careErrorCard is not null && _careErrorText is not null)
                            {
                                _careErrorText.Text = string.Format(ForkLoc.T("ext.battery.care.rejected.body"), target, actual);
                                _careErrorCard.Visibility = Visibility.Visible;
                            }
                        });
                    }
                });
            },
            onPreviewChanged: preview =>
            {
                if (_careValueText is not null) _careValueText.Text = $"{preview}%";
                if (_careHintText is not null) _careHintText.Text = CareHintFor(preview);
            },
            compact: true);

        _careHintText = new TextBlock
        {
            Text = CareHintFor(cfg.CareLimitPercent),
            FontSize = 11.5,
            Foreground = _palette.SecondaryText,
            TextWrapping = TextWrapping.Wrap,
        };

        var sliderStack = new StackPanel { Spacing = 6, Children = { sliderHeader, _careSlider, _careHintText } };
        host.Children.Add(WrapCard(sliderStack));

        _careErrorText = new TextBlock
        {
            FontSize = 11.5,
            Foreground = _palette.PrimaryText,
            TextWrapping = TextWrapping.Wrap,
        };
        _careErrorCard = new Border
        {
            Visibility = Visibility.Collapsed,
            Padding = new Thickness(10, 8, 10, 8),
            CornerRadius = new CornerRadius(6),
            Background = _palette.DangerFill,
            BorderBrush = _palette.DangerBorder,
            BorderThickness = new Thickness(1),
            Child = _careErrorText,
        };
        host.Children.Add(_careErrorCard);

        host.Children.Add(BuildOpenSettingsButton(ForkLoc.T("ext.qp.sub.openbattery"), "battery"));
    }

    private void BuildRefreshRatePage(StackPanel host)
    {
        var cfg = _vm.Snapshot.Config;
        var caps = _vm.Snapshot.Capabilities;
        int[] rates = caps.SupportedRefreshRatesHz.Length > 0
            ? [.. caps.SupportedRefreshRatesHz.Distinct().Order()]
            : [60, 120];

        var toggleRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            ColumnSpacing = 8,
        };
        toggleRow.Children.Add(new TextBlock
        {
            Text = ForkLoc.T("ext.display.hz.auto"),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = _palette.PrimaryText,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        });
        _autoHzToggle = new ToggleSwitch
        {
            IsOn = cfg.AutoRefreshRateEnabled,
            MinWidth = 0,
            OnContent = "",
            OffContent = "",
            VerticalAlignment = VerticalAlignment.Center,
        };
        _autoHzToggle.Toggled += (_, _) =>
        {
            if (_autoHzToggle.IsOn != _vm.Snapshot.Config.AutoRefreshRateEnabled)
                _vm.ToggleAutoRefreshRate();
        };
        AutomationProperties.SetName(_autoHzToggle, ForkLoc.T("ext.display.hz.auto"));
        Grid.SetColumn(_autoHzToggle, 1);
        toggleRow.Children.Add(_autoHzToggle);
        host.Children.Add(WrapCard(toggleRow));

        host.Children.Add(BuildHzGroup(ForkLoc.T("ext.perf.col.ac"), rates, cfg.AcRefreshRateHz, forAc: true, _acHzButtons));
        host.Children.Add(BuildHzGroup(ForkLoc.T("ext.perf.col.bat"), rates, cfg.BatteryRefreshRateHz, forAc: false, _batHzButtons));
        host.Children.Add(BuildOpenSettingsButton(ForkLoc.T("ext.qp.sub.opendisplay"), "display"));
    }

    private Border BuildHzGroup(string header, int[] rates, int activeHz, bool forAc, List<(int Hz, Button Btn)> bucket)
    {
        var wrap = new StackPanel { Spacing = 8 };
        wrap.Children.Add(new TextBlock
        {
            Text = header,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = _palette.SecondaryText,
        });

        var grid = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        int cols = Math.Min(3, Math.Max(1, rates.Length));
        for (int c = 0; c < cols; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int rows = (int)Math.Ceiling(rates.Length / (double)cols);
        for (int r = 0; r < rows; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int i = 0; i < rates.Length; i++)
        {
            int hz = rates[i];
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Height = 36,
                Padding = new Thickness(4, 0, 4, 0),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Content = new TextBlock
                {
                    Text = $"{hz} Hz",
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
            };
            QuickPanelMotion.AttachPressSquash(btn, 0.96f);
            StyleHzChip(btn, active: hz == activeHz);
            btn.Click += (_, _) =>
            {
                var cur = _vm.Snapshot.Config;
                int nextAc = forAc ? hz : cur.AcRefreshRateHz;
                int nextBat = forAc ? cur.BatteryRefreshRateHz : hz;
                _vm.SetRefreshRates(nextAc, nextBat);
                foreach (var (rHz, rBtn) in bucket)
                    StyleHzChip(rBtn, active: rHz == hz);
            };
            AutomationProperties.SetName(btn, $"{header} {hz} Hz");
            bucket.Add((hz, btn));
            Grid.SetRow(btn, i / cols);
            Grid.SetColumn(btn, i % cols);
            grid.Children.Add(btn);
        }

        wrap.Children.Add(grid);
        return WrapCard(wrap);
    }

    private void BuildQuickSharePage(StackPanel host)
    {
        var det = _vm.QuickShareResult ?? QuickShareHelper.Detect();
        bool isSamsung = string.Equals(_vm.Preferences.QuickShareProvider, "samsung", StringComparison.OrdinalIgnoreCase);

        host.Children.Add(new TextBlock
        {
            Text = ForkLoc.T("ext.qs.provider.desc"),
            FontSize = 11.5,
            Foreground = _palette.SecondaryText,
            TextWrapping = TextWrapping.Wrap,
        });

        (_googleBtn, _googleCheck) = BuildProviderRow(
            ForkLoc.T("ext.qs.google"),
            det.Google?.Version,
            selected: !isSamsung,
            onSelect: () =>
            {
                _vm.SetQuickShareProvider("google");
                UpdateInPlace();
            });
        host.Children.Add(_googleBtn);

        (_samsungBtn, _samsungCheck) = BuildProviderRow(
            ForkLoc.T("ext.qs.samsung"),
            det.Samsung?.Version,
            selected: isSamsung,
            onSelect: () =>
            {
                _vm.SetQuickShareProvider("samsung");
                UpdateInPlace();
            });
        host.Children.Add(_samsungBtn);

        var launchBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 36,
            Margin = new Thickness(0, 4, 0, 0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Background = _palette.Accent,
            BorderBrush = _palette.AccentPillBorder,
            Foreground = _palette.AccentForeground,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    FluentIcons.CreateRegularIcon(FluentRegularIcon.Share, 15, _palette.AccentForeground),
                    new TextBlock
                    {
                        Text = ForkLoc.T("ext.qp.sub.launch"),
                        FontSize = 12.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = _palette.AccentForeground,
                    },
                },
            },
        };
        _palette.ApplyPillButtonStates(launchBtn, active: true, isEnabled: true);
        QuickPanelMotion.AttachPressSquash(launchBtn, 0.965f);
        launchBtn.Click += (_, _) => _hideAndLaunchQuickShare();
        host.Children.Add(launchBtn);
    }

    private (Button Btn, FontIcon Check) BuildProviderRow(string name, string? version, bool selected, Action onSelect)
    {
        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            ColumnSpacing = 8,
        };
        var txt = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        txt.Children.Add(new TextBlock
        {
            Text = name,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = _palette.PrimaryText,
        });
        if (!string.IsNullOrWhiteSpace(version))
        {
            txt.Children.Add(new TextBlock
            {
                Text = $"v{version}",
                FontSize = 11,
                Foreground = _palette.SecondaryText,
            });
        }
        row.Children.Add(txt);

        var check = new FontIcon
        {
            Glyph = "\uE73E",
            FontSize = 13,
            Foreground = _palette.Accent,
            Visibility = selected ? Visibility.Visible : Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(check, 1);
        row.Children.Add(check);

        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 10, 12, 10),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Content = row,
        };
        QuickPanelMotion.AttachPressSquash(btn, 0.97f);
        StyleProviderRow(btn, selected);
        btn.Click += (_, _) => onSelect();
        AutomationProperties.SetName(btn, name);
        return (btn, check);
    }

    private void StyleHzChip(Button btn, bool active)
    {
        var fg = active ? _palette.AccentForeground : _palette.PrimaryText;
        btn.Background = active ? _palette.Accent : _palette.InactivePillBg;
        btn.BorderBrush = active ? _palette.AccentPillBorder : _palette.InactivePillBorder;
        btn.Foreground = fg;
        if (btn.Content is TextBlock tb)
            tb.Foreground = fg;
        _palette.ApplyPillButtonStates(btn, active, isEnabled: true);
        AutomationProperties.SetItemStatus(btn, active ? "Selected" : "");
    }

    private void StyleProviderRow(Button btn, bool selected)
    {
        btn.Background = selected ? _palette.AccentFill : _palette.InactivePillBg;
        btn.BorderBrush = selected ? _palette.Accent : _palette.InactivePillBorder;
        _palette.ApplyPillButtonStates(btn, active: false, isEnabled: true);
        AutomationProperties.SetItemStatus(btn, selected ? "Selected" : "");
    }

    private Button BuildOpenSettingsButton(string label, string route)
    {
        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 8, 10, 8),
            CornerRadius = new CornerRadius(6),
            Background = _palette.Transparent,
            BorderThickness = new Thickness(0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    FluentIcons.CreateRegularIcon(FluentRegularIcon.Settings, 14, _palette.SecondaryText),
                    new TextBlock
                    {
                        Text = label,
                        FontSize = 12,
                        Foreground = _palette.PrimaryText,
                        Opacity = 0.9,
                    },
                },
            },
        };
        _palette.ApplySubtleButtonStates(btn);
        btn.Click += (_, _) => _openSettingsRoute(route);
        AutomationProperties.SetName(btn, label);
        return btn;
    }

    private Border WrapCard(UIElement child) => new()
    {
        Padding = new Thickness(12, 10, 12, 10),
        CornerRadius = new CornerRadius(6),
        Background = _palette.InactivePillBg,
        BorderBrush = _palette.InactivePillBorder,
        BorderThickness = new Thickness(1),
        Child = child,
    };

    private static string CareHintFor(int pct) => pct switch
    {
        <= 50 => ForkLoc.T("ext.battery.care.hint.low"),
        <= 70 => ForkLoc.T("ext.battery.care.hint.mid"),
        _ => ForkLoc.T("ext.battery.care.hint.high"),
    };
}

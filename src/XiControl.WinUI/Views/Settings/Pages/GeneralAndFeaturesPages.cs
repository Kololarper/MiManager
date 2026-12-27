using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using XiControl.Contracts;
using XiControl.Diagnostics;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.Services;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Settings.Pages;

internal static class GeneralAndFeaturesPages
{
    public static UIElement BuildPersonalization(SettingsContext ctx, Action rebuild)
    {
        var snap = ctx.Store.Current;
        var cfg = snap.Config;
        var caps = snap.Capabilities;
        var prefs = ctx.UiPrefs.Current;
        var stack = Win11Ui.CreatePageStack(ForkLoc.T("ext.nav.personalization"), ForkLoc.T("ext.nav.personalization.sub"));

        // Appearance & Language
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.sec.appearance")));

        var langs = caps.AvailableLanguages
            .OrderBy(l => LanguageDisplayOrder(l.Culture))
            .ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        string curCulture = cfg.Language;
        int curIdx = 0;
        for (int i = 0; i < langs.Length; i++)
            if (string.Equals(langs[i].Culture, curCulture, StringComparison.OrdinalIgnoreCase)) { curIdx = i; break; }

        var langCombo = new ComboBox { MinWidth = Win11Ui.ComboWideWidth };
        foreach (var l in langs) langCombo.Items.Add(FormatLanguageLabel(l.Culture, l.Name));
        langCombo.SelectedIndex = curIdx;
        langCombo.SelectionChanged += (_, _) =>
        {
            if (langCombo.SelectedIndex >= 0 && langCombo.SelectedIndex < langs.Length)
            {
                string code = langs[langCombo.SelectedIndex].Culture;
                Loc.Current = code;
                ctx.UiPrefs.SetCachedLanguage(code);
                _ = ctx.Backend.ExecuteAsync(new SetLanguageCommand(code));
                rebuild();
            }
        };
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.language"), Loc.T("settings.language.desc"), langCombo, FluentRegularIcon.Globe));

        string[] appThemeValues = ["system", "dark", "light"];
        var appThemeCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
        appThemeCombo.Items.Add(Loc.T("theme.system"));
        appThemeCombo.Items.Add(Loc.T("theme.dark"));
        appThemeCombo.Items.Add(Loc.T("theme.light"));
        int curAppTheme = Array.IndexOf(appThemeValues, (prefs.AppTheme ?? "system").ToLowerInvariant());
        appThemeCombo.SelectedIndex = curAppTheme < 0 ? 0 : curAppTheme;
        appThemeCombo.SelectionChanged += (_, _) =>
        {
            if (appThemeCombo.SelectedIndex >= 0)
            {
                ctx.UiPrefs.SetAppTheme(appThemeValues[appThemeCombo.SelectedIndex]);
                ThemeService.NotifyAppThemeChanged();
            }
        };
        stack.Children.Add(Win11Ui.Card(ForkLoc.T("ext.settings.apptheme"), ForkLoc.T("ext.settings.apptheme.desc"), appThemeCombo, FluentRegularIcon.DarkTheme));

        string?[] flyoutThemeValues = ["system", null, "light"];
        var flyoutThemeCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
        flyoutThemeCombo.Items.Add(Loc.T("theme.system"));
        flyoutThemeCombo.Items.Add(Loc.T("theme.dark"));
        flyoutThemeCombo.Items.Add(Loc.T("theme.light"));
        int curFlyoutTheme = cfg.FlyoutTheme is null ? 1 : Array.IndexOf(flyoutThemeValues, cfg.FlyoutTheme.ToLowerInvariant());
        flyoutThemeCombo.SelectedIndex = curFlyoutTheme < 0 ? 1 : curFlyoutTheme;
        flyoutThemeCombo.SelectionChanged += (_, _) =>
        {
            if (flyoutThemeCombo.SelectedIndex >= 0)
                _ = ctx.Backend.ExecuteAsync(new SetFlyoutThemeCommand(flyoutThemeValues[flyoutThemeCombo.SelectedIndex]));
        };
        stack.Children.Add(Win11Ui.Card(ForkLoc.T("ext.pers.flyouttheme"), ForkLoc.T("ext.pers.flyouttheme.desc"), flyoutThemeCombo, FluentRegularIcon.Color));

        // Quick Settings layout & tiles (Quick Share moved here from System & drivers)
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.pers.qs.group")));

        var openQpBtn = new Button { Content = ForkLoc.T("ext.pers.qs.open") };
        openQpBtn.Click += (_, _) => ctx.Navigator.ToggleQuickPanel();
        stack.Children.Add(Win11Ui.Card(
            ForkLoc.T("ext.qp.edit"),
            ForkLoc.T("ext.pers.qs.edit.desc"),
            openQpBtn,
            FluentRegularIcon.PanelBottom));

        var qsResult = QuickShareHelper.Detect();
        var qsActive = qsResult.ResolveActive(prefs.QuickShareProvider);
        string qsStatusDesc = qsActive is not null
            ? (qsActive.Version is not null
                ? $"{ForkLoc.T(qsActive.Provider == QuickShareProvider.SamsungQuickShare ? "ext.qs.samsung" : "ext.qs.google")} · v{qsActive.Version}"
                : ForkLoc.T(qsActive.Provider == QuickShareProvider.SamsungQuickShare ? "ext.qs.samsung" : "ext.qs.google"))
            : ForkLoc.T("ext.qs.notinstalled");

        var qsToggle = Win11Ui.Switch(prefs.QuickShareTileVisible, on =>
        {
            ctx.UiPrefs.SetQuickShareTileVisible(on);
            ctx.Navigator.ReloadQuickPanelLayout();
        });

        SettingsExpanderControl? qsExpander = null;
        if (qsResult.HasBoth || !qsResult.HasAny)
        {
            var qsChildren = new List<UIElement>();
            if (qsResult.HasBoth)
            {
                var provCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
                provCombo.Items.Add(ForkLoc.T("ext.qs.google"));
                provCombo.Items.Add(ForkLoc.T("ext.qs.samsung"));
                provCombo.SelectedIndex = string.Equals(prefs.QuickShareProvider, "samsung", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                provCombo.SelectionChanged += (_, _) =>
                {
                    string picked = provCombo.SelectedIndex == 1 ? "samsung" : "google";
                    ctx.UiPrefs.SetQuickShareProvider(picked);
                    ctx.Navigator.ReloadQuickPanelLayout();
                    var updated = qsResult.ResolveActive(picked);
                    string updatedDesc = updated is not null
                        ? (updated.Version is not null
                            ? $"{ForkLoc.T(updated.Provider == QuickShareProvider.SamsungQuickShare ? "ext.qs.samsung" : "ext.qs.google")} · v{updated.Version}"
                            : ForkLoc.T(updated.Provider == QuickShareProvider.SamsungQuickShare ? "ext.qs.samsung" : "ext.qs.google"))
                        : ForkLoc.T("ext.qs.notinstalled");
                    qsExpander?.SetDescription($"{updatedDesc} · {ForkLoc.T("ext.qs.toggle.desc")}");
                };
                qsChildren.Add(Win11Ui.ChildCard(ForkLoc.T("ext.qs.provider"), ForkLoc.T("ext.qs.provider.desc"), provCombo));
            }
            if (!qsResult.HasAny)
            {
                var dlBtn = new Button { Content = ForkLoc.T("ext.qs.download") };
                dlBtn.Click += (_, _) => DesktopLaunchService.OpenUrl(QuickShareHelper.OfficialDownloadUrl);
                qsChildren.Add(Win11Ui.ChildCard(ForkLoc.T("ext.qp.mod.quickshare.get"), ForkLoc.T("ext.qs.notinstalled"), dlBtn));
            }

            qsExpander = Win11Ui.ExpanderCard(
                ForkLoc.T("ext.qp.mod.quickshare"),
                $"{qsStatusDesc} · {ForkLoc.T("ext.qs.toggle.desc")}",
                qsToggle,
                qsChildren,
                FluentRegularIcon.Share,
                isExpanded: true);
            stack.Children.Add(qsExpander);
        }
        else
        {
            stack.Children.Add(Win11Ui.Card(
                ForkLoc.T("ext.qp.mod.quickshare"),
                $"{qsStatusDesc} · {ForkLoc.T("ext.qs.toggle.desc")}",
                qsToggle,
                FluentRegularIcon.Share));
        }

        // Taskbar & Tray Metric Indicator
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.sec.taskbar")));

        string[] metricValues = caps.HasNpuTelemetry
            ? ["power", "cpu", "gpu", "npu", "ram", "temp"]
            : ["power", "cpu", "gpu", "ram", "temp"];
        var metricCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth, IsEnabled = cfg.TrayMetricEnabled };
        foreach (var v in metricValues) metricCombo.Items.Add(Loc.T("traymetric." + v));
        metricCombo.SelectedIndex = Math.Max(0, Array.IndexOf(metricValues, cfg.TrayMetricKind ?? "power"));
        metricCombo.SelectionChanged += (_, _) =>
        {
            if (metricCombo.SelectedIndex >= 0)
                _ = ctx.Backend.ExecuteAsync(new SetTrayMetricPreferencesCommand(Kind: metricValues[metricCombo.SelectedIndex]));
        };

        int[] periods = [1, 2, 5, 10];
        var periodCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth, IsEnabled = cfg.TrayMetricEnabled };
        foreach (int p in periods) periodCombo.Items.Add(Loc.T("settings.traymetric.sec", p));
        periodCombo.SelectedIndex = Math.Max(0, Array.IndexOf(periods, cfg.TrayMetricPeriodSec));
        periodCombo.SelectionChanged += (_, _) =>
        {
            if (periodCombo.SelectedIndex >= 0)
                _ = ctx.Backend.ExecuteAsync(new SetTrayMetricPreferencesCommand(PeriodSec: periods[periodCombo.SelectedIndex]));
        };

        SettingsExpanderControl? trayExpander = null;
        var traySwitch = Win11Ui.Switch(cfg.TrayMetricEnabled, on =>
        {
            metricCombo.IsEnabled = on;
            periodCombo.IsEnabled = on;
            trayExpander?.SetExpanded(on);
            _ = ctx.Backend.ExecuteAsync(new SetTrayMetricPreferencesCommand(Enabled: on));
        });

        trayExpander = Win11Ui.ExpanderCard(
            Loc.T("settings.traymetric"),
            ForkLoc.T("ext.pers.tray.desc"),
            traySwitch,
            [
                Win11Ui.ChildCard(Loc.T("settings.traymetric.metric"), Loc.T("settings.traymetric.metric.desc"), metricCombo),
                Win11Ui.ChildCard(Loc.T("settings.traymetric.period"), Loc.T("settings.traymetric.period.desc"), periodCombo),
            ],
            FluentRegularIcon.Pulse,
            isExpanded: cfg.TrayMetricEnabled);
        stack.Children.Add(trayExpander);

        return stack;
    }

    public static SettingsPageView BuildBattery(Window ownerWindow, SettingsContext ctx, Action rebuild)
    {
        var snap = ctx.Store.Current;
        var cfg = snap.Config;
        var st = snap.State;
        var caps = snap.Capabilities;
        var stack = Win11Ui.CreatePageStack(Loc.T("settings.tab.battery"), Loc.T("settings.battery.sub"));

        // Windows 11 Power & Battery Hero Status Card (live-synced via Store.Changed)
        string FormatHeroSub(HardwareStateSnapshot curSt, HardwareConfigSnapshot curCfg) => curSt.IsAcOnline
            ? (curCfg.TravelModeEnabled ? Loc.T("osd.travel.sub", curCfg.TravelLimitPercent)
                : curCfg.ChargeCareEnabled ? Loc.T("osd.charging.limited", curCfg.CareLimitPercent)
                : Loc.T("osd.charging"))
            : Loc.T("osd.onbattery");

        string FormatHeroValue(HardwareStateSnapshot curSt)
        {
            string text = curSt.BatteryPercent is int p ? $"{p}%" : "—";
            if (curSt.IsAcOnline && curSt.AdapterWatts > 0)
                text += $" · {Loc.T("osd.charger.watts", curSt.AdapterWatts)}";
            return text;
        }

        var barPanel = new StackPanel { Width = 190, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var wattLabel = new TextBlock
        {
            Text = FormatHeroValue(st),
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var battBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = st.BatteryPercent ?? 0,
            Height = 8,
            CornerRadius = new CornerRadius(4),
        };
        barPanel.Children.Add(wattLabel);
        barPanel.Children.Add(battBar);
        bool lastHeroOnline = st.IsAcOnline;
        var heroCard = Win11Ui.Card(
            ForkLoc.T("ext.battery.status"),
            FormatHeroSub(st, cfg),
            barPanel,
            st.IsAcOnline ? FluentRegularIcon.BatteryCharge : FluentRegularIcon.Battery8);
        stack.Children.Add(heroCard);

        // Compact Battery Health summary right below hero card (no late scroll jump)
        var healthHost = new StackPanel { Spacing = 4 };
        var healthLoading = Win11Ui.Caption(ForkLoc.T("ext.battery.health.loading"));
        healthHost.Children.Add(healthLoading);
        stack.Children.Add(healthHost);
        stack.Children.Add(Win11Ui.ExternalLinkCard(
            ForkLoc.T("ext.winsettings.battery.usage.title"),
            ForkLoc.T("ext.winsettings.battery.usage.desc"),
            FluentRegularIcon.Pulse,
            () => DesktopLaunchService.OpenWindowsSettings("ms-settings:batterysaver-usagedetails")));
        stack.Children.Add(Win11Ui.ExternalLinkCard(
            ForkLoc.T("ext.winsettings.battery.saver.title"),
            ForkLoc.T("ext.winsettings.battery.saver.desc"),
            FluentRegularIcon.BatterySaver,
            () => DesktopLaunchService.OpenWindowsSettings("ms-settings:batterysaver")));

        bool disposed = false;
        var dq = stack.DispatcherQueue;
        ChargeLimitSliderControl? careSlider = null;
        TextBlock? careValueBadge = null;
        TextBlock? careHintText = null;
        ToggleSwitch? careSwitch = null;

        string CareHintFor(int pct) => ForkLoc.T(pct switch
        {
            <= 50 => "ext.battery.care.hint.low",
            <= 70 => "ext.battery.care.hint.mid",
            _ => "ext.battery.care.hint.high",
        });

        void OnStoreChanged(BackendSnapshot next, SnapshotChangeFlags flags)
        {
            if (disposed) return;
            if ((flags & (SnapshotChangeFlags.State | SnapshotChangeFlags.Config)) == 0) return;
            dq.TryEnqueue(() =>
            {
                if (disposed) return;
                wattLabel.Text = FormatHeroValue(next.State);
                battBar.Value = next.State.BatteryPercent ?? 0;
                heroCard.SetDescription(FormatHeroSub(next.State, next.Config));
                if (next.State.IsAcOnline != lastHeroOnline)
                {
                    lastHeroOnline = next.State.IsAcOnline;
                    heroCard.SetCustomIcon(FluentIcons.CreateRegularIcon(
                        lastHeroOnline ? FluentRegularIcon.BatteryCharge : FluentRegularIcon.Battery8, 20));
                }

                if (careSwitch?.Tag is Action<bool> setCare) setCare(next.Config.ChargeCareEnabled);
                careSlider?.SetEnabled(next.Config.ChargeCareEnabled && (caps.ResolveFeature("BatteryCare", r => r.BatteryCare, ctx.UiPrefs.Current.CapabilityOverrides).State != XiControl.SystemIntegration.FeatureSupportState.Unsupported || caps.ResolveFeature("BatteryCare", r => r.BatteryCare, ctx.UiPrefs.Current.CapabilityOverrides).IsOverridden));
                careSlider?.SetValue(next.Config.CareLimitPercent, animate: true);
                if (careValueBadge is not null) careValueBadge.Text = $"{next.Config.CareLimitPercent}%";
                if (careHintText is not null) careHintText.Text = $"{ForkLoc.T("ext.battery.care.limit.desc")} {CareHintFor(next.Config.CareLimitPercent)}";
            });
        }
        ctx.Store.Changed += OnStoreChanged;

        var overrides = ctx.UiPrefs.Current.CapabilityOverrides;

        _ = Task.Run(async () =>
        {
            var bat = await ctx.Backend.GetBatteryHealthAsync().ConfigureAwait(false);
            healthHost.DispatcherQueue.TryEnqueue(() =>
            {
                if (disposed) return;
                healthHost.Children.Clear();
                if (bat.HealthPercent is null && bat.Cycles is null && bat.DesignWh <= 0) return;

                var statGrid = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 2, 0, 4) };
                var tiles = new List<(string Label, string Value)>();
                if (bat.HealthPercent is int hp) tiles.Add((Loc.T("settings.battery.health"), $"{hp}%"));
                if (bat.Cycles is int cy) tiles.Add((Loc.T("settings.battery.cycles"), $"{cy}"));
                if (bat.DesignWh > 0 && bat.FullWh > 0)
                    tiles.Add((Loc.T("settings.battery.capacity"), Loc.T("settings.battery.capacity.val", bat.FullWh, bat.DesignWh)));

                for (int i = 0; i < tiles.Count; i++)
                {
                    statGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var card = Win11Ui.Card(tiles[i].Label, null, Win11Ui.ValueText(tiles[i].Value));
                    Grid.SetColumn(card, i);
                    statGrid.Children.Add(card);
                }
                if (bat.HealthPercent is not null)
                {
                    var (healthState, healthOverridden) = caps.ResolveFeature("BatteryHealth", r => r.BatteryHealth, overrides);
                    if (healthOverridden || healthState != XiControl.SystemIntegration.FeatureSupportState.Supported)
                        ToolTipService.SetToolTip(statGrid, "Battery health (SOH) telemetry status is overridden or unconfirmed.");
                }
                healthHost.Children.Add(statGrid);
            });
        });

        // Battery Care (single SettingsExpander with full-width Fluent horizontal snapped slider)
        var (careState, careOverridden) = caps.ResolveFeature("BatteryCare", r => r.BatteryCare, overrides);
        bool careUsable = careState != XiControl.SystemIntegration.FeatureSupportState.Unsupported || careOverridden;
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.battery.care.title")));

        var presets = caps.ChargeCarePresets.Length > 0 ? [.. caps.ChargeCarePresets] : new[] { 40, 50, 60, 70, 80 };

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
            Text = Loc.T("settings.battery.care.limit"),
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        careValueBadge = new TextBlock
        {
            Text = $"{cfg.CareLimitPercent}%",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(careValueBadge, 1);
        sliderHeader.Children.Add(careValueBadge);

        careHintText = new TextBlock
        {
            Text = $"{ForkLoc.T("ext.battery.care.limit.desc")} {CareHintFor(cfg.CareLimitPercent)}",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        };
        if (Win11Ui.TryGetThemeBrush("TextFillColorSecondaryBrush") is Microsoft.UI.Xaml.Media.Brush hintBrush)
            careHintText.Foreground = hintBrush;

        careSlider = new ChargeLimitSliderControl(
            presets,
            cfg.CareLimitPercent,
            isEnabled: cfg.ChargeCareEnabled && careUsable,
            resolveIsDark: () => ThemeService.ResolveAppIsDark(ctx.UiPrefs.Current.AppTheme),
            onCommitted: target =>
            {
                careValueBadge.Text = $"{target}%";
                careHintText.Text = $"{ForkLoc.T("ext.battery.care.limit.desc")} {CareHintFor(target)}";
                _ = Task.Run(async () =>
                {
                    var res = await ctx.Backend.ExecuteAsync(new SetCareLimitCommand(target)).ConfigureAwait(false);
                    int actual = ctx.Store.Current.Config.CareLimitPercent;
                    if (!res.Succeeded || actual != target)
                    {
                        dq.TryEnqueue(async () =>
                        {
                            if (disposed) return;
                            careSlider?.SetValue(actual, animate: true);
                            if (careValueBadge is not null) careValueBadge.Text = $"{actual}%";
                            if (careHintText is not null) careHintText.Text = $"{ForkLoc.T("ext.battery.care.limit.desc")} {CareHintFor(actual)}";
                            if (stack.XamlRoot is null) return;
                            var dlg = new ContentDialog
                            {
                                XamlRoot = stack.XamlRoot,
                                Title = ForkLoc.T("ext.battery.care.rejected.title"),
                                Content = new TextBlock
                                {
                                    Text = string.Format(ForkLoc.T("ext.battery.care.rejected.body"), target, actual),
                                    TextWrapping = TextWrapping.Wrap,
                                },
                                CloseButtonText = ForkLoc.T("ext.battery.care.rejected.ok"),
                                DefaultButton = ContentDialogButton.Close,
                                RequestedTheme = stack.ActualTheme,
                            };
                            try { await dlg.ShowAsync(); } catch { /* dialog already open */ }
                        });
                    }
                });
            },
            onPreviewChanged: preview =>
            {
                careValueBadge.Text = $"{preview}%";
                careHintText.Text = $"{ForkLoc.T("ext.battery.care.limit.desc")} {CareHintFor(preview)}";
            });

        var sliderPanel = new StackPanel
        {
            Spacing = 6,
            Padding = new Thickness(40, 14, 16, 14),
            Children = { sliderHeader, careSlider, careHintText },
        };

        SettingsExpanderControl? careExpander = null;
        careSwitch = Win11Ui.Switch(cfg.ChargeCareEnabled, on =>
        {
            if (on != ctx.Store.Current.Config.ChargeCareEnabled)
            {
                careSlider.SetEnabled(on && careUsable);
                careExpander?.SetExpanded(on);
                _ = ctx.Backend.ExecuteAsync(new SetChargeCareCommand(on));
            }
        });
        careExpander = Win11Ui.ExpanderCard(
            ForkLoc.T("ext.battery.care.title"),
            ForkLoc.T("ext.battery.care.desc"),
            Win11Ui.WithCapabilityIndicator(
                careSwitch,
                careState,
                "Battery Care charge threshold is not supported by this laptop's firmware.",
                careOverridden),
            [sliderPanel],
            FluentRegularIcon.BatteryCheckmark,
            isExpanded: cfg.ChargeCareEnabled);
        stack.Children.Add(careExpander);

        // Software threshold fallback
        if (cfg.ChargeLimitUnsupported)
        {
            stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.battery.soft")));
            stack.Children.Add(Win11Ui.Note(ForkLoc.T("ext.battery.soft.note"), InfoBarSeverity.Warning));
            int[] steps = [.. Enumerable.Range(0, 10).Select(i => 50 + i * 5)];
            var softCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth, IsEnabled = cfg.SoftChargeAlert };
            foreach (int s in steps) softCombo.Items.Add($"{s}%");
            softCombo.SelectedIndex = Math.Max(0, Array.IndexOf(steps, Math.Clamp(cfg.SoftChargeLimitPercent, 50, 95)));
            softCombo.SelectionChanged += (_, _) =>
            {
                if (softCombo.SelectedIndex >= 0)
                    _ = ctx.Backend.ExecuteAsync(new SetSoftChargeOptionsCommand(LimitPercent: steps[softCombo.SelectedIndex]));
            };
            var softSoundSwitch = Win11Ui.Switch(cfg.SoftChargeAlertSound, on => _ = ctx.Backend.ExecuteAsync(new SetSoftChargeOptionsCommand(AlertSound: on)), cfg.SoftChargeAlert);

            stack.Children.Add(Win11Ui.Card(Loc.T("settings.battery.soft.on"), Loc.T("settings.battery.soft.on.desc"),
                Win11Ui.Switch(cfg.SoftChargeAlert, on =>
                {
                    softCombo.IsEnabled = on;
                    softSoundSwitch.IsEnabled = on;
                    _ = ctx.Backend.ExecuteAsync(new SetSoftChargeOptionsCommand(Enabled: on));
                }),
                FluentRegularIcon.BatteryWarning));
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.battery.soft.limit"), Loc.T("settings.battery.soft.limit.desc"), softCombo));
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.battery.soft.sound"), Loc.T("settings.battery.soft.sound.desc"), softSoundSwitch));
        }

        // Travel Mode (neatly tucked inside a Windows 11 SettingsExpander!)
        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.battery.travel")));
        var trips = cfg.AvailableTravelChoices;
        int TripIndex() => Math.Max(0, trips.IndexOf(ctx.Store.Current.Config.TravelLimitPercent));
        bool tripReverting = false;
        var tripCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth, IsEnabled = trips.Length > 1 };
        foreach (int t in trips) tripCombo.Items.Add($"{t}%");
        tripCombo.SelectedIndex = TripIndex();
        tripCombo.SelectionChanged += (_, _) =>
        {
            if (tripReverting || tripCombo.SelectedIndex < 0) return;
            int target = trips[tripCombo.SelectedIndex];
            _ = Task.Run(async () =>
            {
                await ctx.Backend.ExecuteAsync(new SetTravelLimitCommand(target)).ConfigureAwait(false);
                tripCombo.DispatcherQueue.TryEnqueue(() =>
                {
                    if (tripCombo.SelectedIndex != TripIndex())
                    {
                        tripReverting = true;
                        tripCombo.SelectedIndex = TripIndex();
                        tripReverting = false;
                    }
                });
            });
        };

        var soundBox = new TextBox
        {
            Text = cfg.TravelSoundFile ?? "",
            PlaceholderText = "%USERPROFILE%\\Music\\ready.wav",
            Width = 220,
        };
        soundBox.LostFocus += (_, _) =>
            _ = ctx.Backend.ExecuteAsync(new SetTravelOptionsCommand(TravelSoundFile: soundBox.Text, UpdateTravelSoundFile: true));

        var browseBtn = new Button { Content = Loc.T("settings.browse") };
        browseBtn.Click += async (_, _) =>
        {
            try
            {
                var picker = new FileOpenPicker();
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowInterop.GetHwnd(ownerWindow));
                picker.FileTypeFilter.Add(".wav");
                var file = await picker.PickSingleFileAsync();
                if (file is not null)
                {
                    soundBox.Text = file.Path;
                    _ = ctx.Backend.ExecuteAsync(new SetTravelOptionsCommand(TravelSoundFile: file.Path, UpdateTravelSoundFile: true));
                }
            }
            catch (Exception ex) { AppLog.Ex("BatteryPage.BrowseWav", ex); }
        };
        var soundRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        soundRow.Children.Add(soundBox);
        soundRow.Children.Add(browseBtn);

        string travelHeaderDesc = cfg.TravelModeEnabled
            ? $"{ForkLoc.T("ext.battery.travel.active")} · {ForkLoc.T("ext.battery.travel.desc")}"
            : ForkLoc.T("ext.battery.travel.desc");
        stack.Children.Add(Win11Ui.ExpanderCard(
            Loc.T("settings.travel.limit"),
            travelHeaderDesc,
            tripCombo,
            [
                Win11Ui.ChildCard(Loc.T("settings.travel.sound"), Loc.T("settings.travel.sound.desc"),
                    Win11Ui.Switch(cfg.TravelSound, on => _ = ctx.Backend.ExecuteAsync(new SetTravelOptionsCommand(TravelSound: on)))),
                Win11Ui.ChildCard(Loc.T("settings.travel.file"), Loc.T("settings.travel.file.desc"), soundRow),
                Win11Ui.ChildCard(Loc.T("settings.travel.lock.sound"), Loc.T("settings.travel.lock.sound.desc"),
                    Win11Ui.Switch(cfg.TravelLockSound, on => _ = ctx.Backend.ExecuteAsync(new SetTravelOptionsCommand(TravelLockSound: on)))),
                Win11Ui.ChildCard(Loc.T("settings.travel.lock.toast"), Loc.T("settings.travel.lock.toast.desc"),
                    Win11Ui.Switch(cfg.TravelLockToast, on => _ = ctx.Backend.ExecuteAsync(new SetTravelOptionsCommand(TravelLockToast: on)))),
            ],
            FluentRegularIcon.Airplane,
            isExpanded: cfg.TravelModeEnabled));
        stack.Children.Add(Win11Ui.Caption(ForkLoc.T("ext.battery.travel.lock.note")));

        // Charger pop-ups
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.battery.charger.group")));
        var (wattsState, wattsOverridden) = caps.ResolveFeature("AdapterWatts", r => r.AdapterWatts, overrides);
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.charger.watts"), ForkLoc.T("ext.battery.charger.watts.desc"),
            Win11Ui.WithCapabilityIndicator(
                Win11Ui.Switch(cfg.ChargerWattsOsd, on => _ = ctx.Backend.ExecuteAsync(new SetChargerOsdOptionsCommand(ShowWattsOsd: on))),
                wattsState,
                "PD adapter wattage telemetry is not supported on this laptop.",
                wattsOverridden),
            FluentRegularIcon.PlugConnected));

        int[] thresholds = [0, 30, 45, 60, 90];
        var weakCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
        foreach (int t in thresholds)
            weakCombo.Items.Add(t == 0 ? Loc.T("settings.act.none") : Loc.T("osd.charger.watts", t));
        weakCombo.SelectedIndex = Math.Max(0, Array.IndexOf(thresholds, cfg.WeakChargerWatts));
        weakCombo.SelectionChanged += (_, _) =>
        {
            if (weakCombo.SelectedIndex >= 0)
                _ = ctx.Backend.ExecuteAsync(new SetChargerOsdOptionsCommand(WeakChargerWatts: thresholds[weakCombo.SelectedIndex]));
        };
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.charger.weak"), Loc.T("settings.charger.weak.desc"), weakCombo, FluentRegularIcon.BatteryWarning));

        var cleanup = new DisposableAction(() =>
        {
            disposed = true;
            ctx.Store.Changed -= OnStoreChanged;
        });
        return new SettingsPageView(stack, cleanup);
    }

    private static int LanguageDisplayOrder(string culture) => culture.ToLowerInvariant() switch
    {
        "en" => 1,
        "en-gb" => 2,
        "fr" => 3,
        "es" => 4,
        "es-419" => 5,
        "de" => 6,
        "zh" => 7,
        "zh-hant" => 8,
        "ja" => 9,
        "ko" => 10,
        "pt-br" => 11,
        "pt-pt" => 12,
        "it" => 13,
        "ru" => 14,
        "pl" => 15,
        "tr" => 16,
        "hi" => 17,
        "id" => 18,
        _ => 100,
    };

    private static string FormatLanguageLabel(string culture, string rawName) => culture.ToLowerInvariant() switch
    {
        "en" => "English (US)",
        "zh" => "简体中文",
        "es" => "Español (España)",
        _ => rawName,
    };
}

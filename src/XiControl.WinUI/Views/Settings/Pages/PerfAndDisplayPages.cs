using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using XiControl.Config;
using XiControl.Contracts;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.Services;
using XiControl.SystemIntegration;
using XiControl.Ui;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;
using XiControl.Wmi;

namespace XiControl.WinUI.Views.Settings.Pages;

internal static class PerfAndDisplayPages
{
    public static SettingsPageView BuildPerformance(
        SettingsContext ctx,
        bool? editingAc,
        Action<bool> setEditingAc,
        Action rebuild)
    {
        var snap = ctx.Store.Current;
        var cfg = snap.Config;
        var st = snap.State;
        var caps = snap.Capabilities;
        var stack = Win11Ui.CreatePageStack(Loc.T("settings.tab.perf"), Loc.T("settings.perf.sub"));

        // Mode visibility matrix (both AC and Battery side-by-side)
        var perfOverrides = ctx.UiPrefs.Current.CapabilityOverrides;
        var (perfState, perfOverridden) = caps.ResolveFeature("PerformanceModes", r => r.PerformanceModes, perfOverrides);
        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.perf.modes")));
        stack.Children.Add(Win11Ui.Caption(ForkLoc.T("ext.perf.modes.note")));

        bool canHideAc = cfg.CanHideMoreModesAc;
        bool canHideBat = cfg.CanHideMoreModesBattery;
        var hiddenAc = cfg.HiddenModesAc;
        var hiddenBat = cfg.HiddenModesBattery;

        var matrixGrid = new Grid
        {
            ColumnSpacing = 12,
            RowSpacing = 2,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = new GridLength(96) },
                new ColumnDefinition { Width = new GridLength(96) },
            },
        };

        // Column header row
        var secondaryTextBrush = Win11Ui.TryGetThemeBrush("TextFillColorSecondaryBrush");
        var dividerBrush = Win11Ui.TryGetThemeBrush("DividerStrokeColorDefaultBrush");

        matrixGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var hdrMode = new TextBlock
        {
            Text = ForkLoc.T("ext.perf.col.mode"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        };
        if (secondaryTextBrush is not null) hdrMode.Foreground = secondaryTextBrush;
        var hdrAc = new TextBlock
        {
            Text = st.IsAcOnline ? $"{ForkLoc.T("ext.perf.col.ac")} ●" : ForkLoc.T("ext.perf.col.ac"),
            FontSize = 12,
            FontWeight = st.IsAcOnline ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        };
        if (!st.IsAcOnline && secondaryTextBrush is not null) hdrAc.Foreground = secondaryTextBrush;
        var hdrBat = new TextBlock
        {
            Text = !st.IsAcOnline ? $"{ForkLoc.T("ext.perf.col.bat")} ●" : ForkLoc.T("ext.perf.col.bat"),
            FontSize = 12,
            FontWeight = !st.IsAcOnline ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        };
        if (st.IsAcOnline && secondaryTextBrush is not null) hdrBat.Foreground = secondaryTextBrush;
        Grid.SetColumn(hdrMode, 0);
        Grid.SetColumn(hdrAc, 1);
        Grid.SetColumn(hdrBat, 2);
        matrixGrid.Children.Add(hdrMode);
        matrixGrid.Children.Add(hdrAc);
        matrixGrid.Children.Add(hdrBat);

        bool perfUsable = perfState != XiControl.SystemIntegration.FeatureSupportState.Unsupported || perfOverridden;
        var acChecks = new List<CheckBox>();
        var batChecks = new List<CheckBox>();

        void RefreshMatrixEnabledState()
        {
            var liveCfg = ctx.Store.Current.Config;
            bool allowHideAc = liveCfg.CanHideMoreModesAc;
            bool allowHideBat = liveCfg.CanHideMoreModesBattery;
            foreach (var cb in acChecks)
                cb.IsEnabled = perfUsable && (cb.IsChecked != true || allowHideAc);
            foreach (var cb in batChecks)
                cb.IsEnabled = perfUsable && (cb.IsChecked != true || allowHideBat);
        }

        int rowIdx = 1;
        foreach (var mode in PerfModeInfo.AllModes)
        {
            var m = mode;
            bool visAc = !hiddenAc.Contains(m);
            bool visBat = !hiddenBat.Contains(m);
            string descKey = m switch
            {
                PerfMode.Eco => "settings.show.eco.desc",
                PerfMode.Quiet => "settings.show.quiet.desc",
                PerfMode.Balance => "settings.show.balance.desc",
                PerfMode.Turbo => "settings.show.turbo.desc",
                PerfMode.FullSpeed => "settings.show.full.desc",
                _ => "settings.show.auto.desc",
            };
            var icon = m switch
            {
                PerfMode.Eco => FluentRegularIcon.LeafTwo,
                PerfMode.Quiet => FluentRegularIcon.WeatherMoon,
                PerfMode.Balance => FluentRegularIcon.Scales,
                PerfMode.Auto => FluentRegularIcon.FlashAuto,
                PerfMode.Turbo => FluentRegularIcon.Gauge,
                PerfMode.FullSpeed => FluentRegularIcon.Rocket,
                _ => FluentRegularIcon.FlashAuto,
            };

            matrixGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Crisp 1px horizontal divider separating rows (matches SettingsExpander child dividers)
            var divider = new Border
            {
                Height = 1,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(-16, 0, -16, 0),
                Background = dividerBrush,
            };
            Grid.SetRow(divider, rowIdx);
            Grid.SetColumn(divider, 0);
            Grid.SetColumnSpan(divider, 3);
            matrixGrid.Children.Add(divider);

            var labelRow = new Grid
            {
                ColumnSpacing = 12,
                Padding = new Thickness(0, 10, 0, 10),
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = GridLength.Auto },
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                },
            };
            labelRow.Children.Add(FluentIcons.CreateRegularIcon(icon, 18));
            var descBlock = new TextBlock { Text = Loc.T(descKey), FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
            if (secondaryTextBrush is not null) descBlock.Foreground = secondaryTextBrush;
            var textCol = new StackPanel
            {
                Spacing = 1,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = Loc.T(PerfModeInfo.LocalizationKey(m) ?? "mode.auto"), FontSize = 13.5 },
                    descBlock,
                },
            };
            Grid.SetColumn(textCol, 1);
            labelRow.Children.Add(textCol);

            var cbAc = new CheckBox
            {
                IsChecked = visAc,
                MinWidth = 0,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = perfUsable && (!visAc || canHideAc),
            };
            acChecks.Add(cbAc);
            cbAc.Click += (_, _) =>
            {
                bool on = cbAc.IsChecked == true;
                _ = Task.Run(async () =>
                {
                    await ctx.Backend.ExecuteAsync(new SetModeVisibilityCommand(m, on, ForAc: true)).ConfigureAwait(false);
                    stack.DispatcherQueue.TryEnqueue(RefreshMatrixEnabledState);
                });
            };

            var cbBat = new CheckBox
            {
                IsChecked = visBat,
                MinWidth = 0,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = perfUsable && (!visBat || canHideBat),
            };
            batChecks.Add(cbBat);
            cbBat.Click += (_, _) =>
            {
                bool on = cbBat.IsChecked == true;
                _ = Task.Run(async () =>
                {
                    await ctx.Backend.ExecuteAsync(new SetModeVisibilityCommand(m, on, ForAc: false)).ConfigureAwait(false);
                    stack.DispatcherQueue.TryEnqueue(RefreshMatrixEnabledState);
                });
            };

            Grid.SetRow(labelRow, rowIdx); Grid.SetColumn(labelRow, 0);
            Grid.SetRow(cbAc, rowIdx); Grid.SetColumn(cbAc, 1);
            Grid.SetRow(cbBat, rowIdx); Grid.SetColumn(cbBat, 2);
            matrixGrid.Children.Add(labelRow);
            matrixGrid.Children.Add(cbAc);
            matrixGrid.Children.Add(cbBat);
            rowIdx++;
        }

        var matrixBorder = new Border
        {
            Padding = new Thickness(16, 12, 16, 10),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Child = matrixGrid,
        };
        if (Application.Current.Resources.TryGetValue("CardBackgroundFillColorDefaultBrush", out var cardBg) && cardBg is Microsoft.UI.Xaml.Media.Brush bgBrush)
            matrixBorder.Background = bgBrush;
        if (Application.Current.Resources.TryGetValue("CardStrokeColorDefaultBrush", out var cardStroke) && cardStroke is Microsoft.UI.Xaml.Media.Brush strokeBrush)
            matrixBorder.BorderBrush = strokeBrush;
        if (perfOverridden || perfState != XiControl.SystemIntegration.FeatureSupportState.Supported)
            stack.Children.Add(Win11Ui.WithCapabilityIndicator(matrixBorder, perfState, "Performance mode control is not supported by this laptop's firmware.", perfOverridden));
        else
            stack.Children.Add(matrixBorder);

        // Startup mode (separated from Automatic AC/Battery switching; updated in-place — no page rebuild)
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.perf.start.group")));
        var curStrat = cfg.StartStrategy;
        bool usingProfiles = curStrat == StartStrategy.Profiles;
        bool suppressStratSync = false;
        var startupRadios = new List<(StartStrategy Strat, RadioButton Radio)>();
        ToggleSwitch? profilesSwitch = null;
        SettingsExpanderControl? profilesExpander = null;
        var acProfileCombo = BuildProfileCombo(ctx, true, usingProfiles);
        var batProfileCombo = BuildProfileCombo(ctx, false, usingProfiles);

        void SyncProfilesUi(bool on)
        {
            acProfileCombo.IsEnabled = on;
            batProfileCombo.IsEnabled = on;
            profilesExpander?.SetExpanded(on);
        }

        (StartStrategy Strat, string TitleKey, string DescKey)[] strategies =
        [
            (StartStrategy.None, "settings.start.none", "settings.start.none.desc"),
            (StartStrategy.Restore, "settings.start.restore", "settings.start.restore.desc"),
            (StartStrategy.Pin, "settings.start.pin", "settings.start.pin.desc"),
        ];

        foreach (var (strat, titleKey, descKey) in strategies)
        {
            var s = strat;
            var rb = new RadioButton
            {
                GroupName = "StartStrategy",
                IsChecked = curStrat == s,
                MinWidth = 0,
            };
            startupRadios.Add((s, rb));
            rb.Checked += (_, _) =>
            {
                if (suppressStratSync) return;
                suppressStratSync = true;
                if (profilesSwitch?.Tag is Action<bool> setProf) setProf(false);
                SyncProfilesUi(false);
                suppressStratSync = false;
                if (ctx.Store.Current.Config.StartStrategy != s)
                    _ = ctx.Backend.ExecuteAsync(new SetStartStrategyCommand(s));
            };
            var card = Win11Ui.Card(Loc.T(titleKey), Loc.T(descKey), rb);
            card.Tapped += (_, _) => rb.IsChecked = true;
            stack.Children.Add(card);
        }

        // Automatic switching by power source (maps to StartStrategy.Profiles)
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.perf.profiles.group")));
        profilesSwitch = Win11Ui.Switch(usingProfiles, on =>
        {
            if (suppressStratSync) return;
            var target = on ? StartStrategy.Profiles : StartStrategy.Restore;
            suppressStratSync = true;
            SyncProfilesUi(on);
            if (on)
            {
                foreach (var (_, r) in startupRadios) r.IsChecked = false;
            }
            else
            {
                foreach (var (stKey, r) in startupRadios) r.IsChecked = stKey == StartStrategy.Restore;
            }
            suppressStratSync = false;
            if (ctx.Store.Current.Config.StartStrategy != target)
                _ = ctx.Backend.ExecuteAsync(new SetStartStrategyCommand(target));
        });
        profilesExpander = Win11Ui.ExpanderCard(
            ForkLoc.T("ext.perf.profiles.toggle"),
            ForkLoc.T("ext.perf.profiles.toggle.desc"),
            profilesSwitch,
            [
                Win11Ui.ChildCard(Loc.T("settings.profile.ac"), ForkLoc.T("ext.perf.profiles.ac.desc"), acProfileCombo),
                Win11Ui.ChildCard(Loc.T("settings.profile.battery"), ForkLoc.T("ext.perf.profiles.bat.desc"), batProfileCombo),
            ],
            FluentRegularIcon.PlugConnected,
            isExpanded: usingProfiles);
        stack.Children.Add(profilesExpander);

        // Windows Power Mode Sync (one-way) + Windows Energy Saver <-> Eco Mode sync (two-way)
        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.perf.winpower")));
        bool blocked = caps.PowerModeSyncBlockedByOemService;
        stack.Children.Add(Win11Ui.Card(
            ForkLoc.T("ext.perf.winpower.title"),
            blocked
                ? ForkLoc.T("ext.perf.winpower.blocked")
                : ForkLoc.T("ext.perf.winpower.desc"),
            Win11Ui.Switch(cfg.WindowsPowerModeSync, on => _ = ctx.Backend.ExecuteAsync(new SetWindowsPowerModeSyncCommand(on)), isEnabled: !blocked),
            FluentRegularIcon.Gauge));

        stack.Children.Add(Win11Ui.Card(
            ForkLoc.T("ext.perf.energysaver"),
            ForkLoc.T("ext.perf.energysaver.desc"),
            Win11Ui.Switch(cfg.EnergySaverEcoSync, on => _ = ctx.Backend.ExecuteAsync(new SetEnergySaverEcoSyncCommand(on))),
            FluentRegularIcon.BatterySaver));
        stack.Children.Add(Win11Ui.Caption(ForkLoc.T("ext.perf.energysaver.note")));

        if (blocked)
        {
            var openDrivers = new Button { Content = Loc.T("settings.perf.winpower.open") };
            openDrivers.Click += (_, _) => ctx.Navigator.OpenSettings("drivers");
            stack.Children.Add(Win11Ui.Note(ForkLoc.T("ext.perf.winpower.blocked"), InfoBarSeverity.Warning, openDrivers));
        }

        stack.Children.Add(Win11Ui.ExternalLinkCard(
            ForkLoc.T("ext.winsettings.perf.power.title"),
            ForkLoc.T("ext.winsettings.perf.power.desc"),
            FluentRegularIcon.BatteryCharge,
            () => DesktopLaunchService.OpenWindowsSettings("ms-settings:powersleep")));
        stack.Children.Add(Win11Ui.ExternalLinkCard(
            ForkLoc.T("ext.winsettings.battery.saver.title"),
            ForkLoc.T("ext.winsettings.battery.saver.desc"),
            FluentRegularIcon.BatterySaver,
            () => DesktopLaunchService.OpenWindowsSettings("ms-settings:batterysaver")));

        // Power & sleep (Keep Awake / Owl moved here from System & drivers)
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.perf.sleep.group")));
        stack.Children.Add(Win11Ui.Card(
            Loc.T("settings.owl.feature"),
            Loc.T("settings.owl.feature.desc"),
            Win11Ui.Switch(cfg.OwlFeatureEnabled, on => _ = ctx.Backend.ExecuteAsync(new SetOwlFeatureCommand(on))),
            FluentRegularIcon.WeatherMoon));

        // Thermal sensor (DPTF Temperature Domain — live-updated every 2 s even while dropdown is open)
        bool perfDisposed = false;
        var thermalHost = new StackPanel { Spacing = 4 };
        thermalHost.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.sec.thermal")));
        thermalHost.Children.Add(Win11Ui.Caption(ForkLoc.T("ext.perf.temp.loading")));
        stack.Children.Add(thermalHost);

        int?[]? thermalValues = null;
        TextBlock[]? thermalItemLabels = null;
        Microsoft.UI.Dispatching.DispatcherQueueTimer? thermalTimer = null;
        int thermalPollInFlight = 0;

        void UpdateThermalLabels(IReadOnlyList<ThermalDomainSnapshot> domains)
        {
            if (thermalValues is null || thermalItemLabels is null) return;
            for (int i = 0; i < thermalValues.Length && i < thermalItemLabels.Length; i++)
                thermalItemLabels[i].Text = DomainLabel(thermalValues[i], domains);
        }

        _ = Task.Run(async () =>
        {
            var domains = await ctx.Backend.GetThermalDomainsAsync().ConfigureAwait(false);
            int? selected = ctx.Store.Current.Config.TemperatureDomainIndex;
            int[] indexes = [.. domains.Where(d => d.IsPlausible).Select(d => d.Index)];
            if (selected is int sel && !indexes.Contains(sel)) indexes = [.. indexes, sel];

            thermalHost.DispatcherQueue.TryEnqueue(() =>
            {
                if (perfDisposed) return;
                thermalHost.Children.Clear();
                if (indexes.Length == 0) return;

                thermalHost.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.sec.thermal")));
                thermalValues = [null, .. indexes.Select(i => (int?)i)];
                thermalItemLabels = new TextBlock[thermalValues.Length];
                var tempCombo = new ComboBox { MinWidth = Win11Ui.ComboWideWidth };
                for (int i = 0; i < thermalValues.Length; i++)
                {
                    var tb = new TextBlock { Text = DomainLabel(thermalValues[i], domains) };
                    thermalItemLabels[i] = tb;
                    tempCombo.Items.Add(tb);
                }
                tempCombo.SelectedIndex = Math.Max(0, Array.IndexOf(thermalValues, selected));
                tempCombo.SelectionChanged += (_, _) =>
                {
                    if (tempCombo.SelectedIndex >= 0 && tempCombo.SelectedIndex < thermalValues.Length)
                        _ = ctx.Backend.ExecuteAsync(new SetTemperatureDomainCommand(thermalValues[tempCombo.SelectedIndex]));
                };
                thermalHost.Children.Add(Win11Ui.Card(Loc.T("settings.temp.sensor"), ForkLoc.T("ext.perf.temp.desc"), tempCombo, FluentRegularIcon.Temperature));

                thermalTimer = thermalHost.DispatcherQueue.CreateTimer();
                thermalTimer.Interval = TimeSpan.FromSeconds(2);
                thermalTimer.IsRepeating = true;
                thermalTimer.Tick += (_, _) =>
                {
                    if (perfDisposed || Interlocked.Exchange(ref thermalPollInFlight, 1) != 0) return;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var latest = await ctx.Backend.GetThermalDomainsAsync().ConfigureAwait(false);
                            thermalHost.DispatcherQueue.TryEnqueue(() =>
                            {
                                if (!perfDisposed) UpdateThermalLabels(latest);
                            });
                        }
                        finally { Interlocked.Exchange(ref thermalPollInFlight, 0); }
                    });
                };
                thermalTimer.Start();
            });
        });

        var perfCleanup = new DisposableAction(() =>
        {
            perfDisposed = true;
            thermalTimer?.Stop();
            thermalTimer = null;
        });
        return new SettingsPageView(stack, perfCleanup);

        static string DomainLabel(int? index, IReadOnlyList<ThermalDomainSnapshot> domains)
        {
            if (index is not int n) return Loc.T("settings.temp.sensor.hottest");
            var d = domains.FirstOrDefault(x => x.Index == n);
            return d.IsPlausible && d.Index == n
                ? Loc.T("settings.temp.sensor.n", n, d.Celsius)
                : Loc.T("settings.temp.sensor.silent", n);
        }
    }

    public static SettingsPageView BuildDisplay(
        SettingsContext ctx,
        bool? displayEditingAc,
        Action<bool> setDisplayEditingAc,
        Action rebuild)
    {
        var snap = ctx.Store.Current;
        var cfg = snap.Config;
        var st = snap.State;
        var caps = snap.Capabilities;
        var stack = Win11Ui.CreatePageStack(Loc.T("settings.tab.display"), Loc.T("settings.display.sub"));
        IDisposable? luxSub = null;
        Action? storeCleanup = null;

        // Brightness Cap
        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.bright.group")));
        var capAcCombo = PercentCombo(cfg.BrightnessCapAc, cfg.BrightnessCapEnabled,
            v => _ = ctx.Backend.ExecuteAsync(new SetBrightnessCapCommand(AcCap: v)));
        var capBatCombo = PercentCombo(cfg.BrightnessCapBattery, cfg.BrightnessCapEnabled,
            v => _ = ctx.Backend.ExecuteAsync(new SetBrightnessCapCommand(BatteryCap: v)));
        SettingsExpanderControl? capExpander = null;
        var dispOverrides = ctx.UiPrefs.Current.CapabilityOverrides;
        var (briState, briOverridden) = caps.ResolveFeature("ScreenBrightness", r => r.ScreenBrightness, dispOverrides);
        capExpander = Win11Ui.ExpanderCard(
            Loc.T("settings.bright.cap"),
            ForkLoc.T("ext.display.cap.desc"),
            Win11Ui.WithCapabilityIndicator(
                Win11Ui.Switch(cfg.BrightnessCapEnabled, on =>
                {
                    capAcCombo.IsEnabled = on;
                    capBatCombo.IsEnabled = on;
                    capExpander?.SetExpanded(on);
                    _ = ctx.Backend.ExecuteAsync(new SetBrightnessCapCommand(Enabled: on));
                }),
                briState,
                "Screen brightness control is not supported on this display.",
                briOverridden),
            [
                Win11Ui.ChildCard(Loc.T("settings.bright.cap.ac"), Loc.T("settings.bright.cap.ac.desc"), capAcCombo),
                Win11Ui.ChildCard(Loc.T("settings.bright.cap.battery"), Loc.T("settings.bright.cap.battery.desc"), capBatCombo),
            ],
            FluentRegularIcon.BrightnessHigh,
            isExpanded: cfg.BrightnessCapEnabled);
        stack.Children.Add(capExpander);

        // Remember screen brightness placed right with manual brightness controls
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.profile.brightness"), Loc.T("settings.brightness.desc"),
            Win11Ui.Switch(cfg.RememberBrightness, on => _ = ctx.Backend.ExecuteAsync(new SetRememberBrightnessCommand(on)), isEnabled: !cfg.AutoBrightnessEnabled),
            FluentRegularIcon.Lightbulb));

        // Ambient Light Sensor Auto-Brightness (grouped in a single SettingsExpander)
        if (caps.HasAmbientLightSensor)
        {
            var (autoBriState, autoBriOverridden) = caps.ResolveFeature("AutoBrightness", r => r.AutoBrightness, dispOverrides);
            float latestLux = st.CurrentAmbientLux;
            var luxLabel = Win11Ui.ValueText(FormatLux(latestLux));
            var (alsState, alsOverridden) = caps.ResolveFeature("AmbientLightSensor", r => r.AmbientLightSensor, dispOverrides);

            var autoChildren = new List<UIElement>();
            CurveEditorControl? curveEditor = null;
            if (cfg.AutoBrightnessEnabled)
            {
                string?[] revertValues = [null, "battery", "off"];
                var revertCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth, IsEnabled = !cfg.AutoBrightnessLearning };
                revertCombo.Items.Add(Loc.T("settings.bright.revert.always"));
                revertCombo.Items.Add(Loc.T("settings.bright.revert.battery"));
                revertCombo.Items.Add(Loc.T("settings.bright.revert.off"));
                revertCombo.SelectedIndex = Math.Max(0, Array.IndexOf(revertValues, cfg.AutoBrightnessRevertMode?.ToLowerInvariant()));
                revertCombo.SelectionChanged += (_, _) =>
                {
                    if (revertCombo.SelectedIndex >= 0)
                        _ = ctx.Backend.ExecuteAsync(new SetAutoBrightnessOptionsCommand(
                            RevertMode: revertValues[revertCombo.SelectedIndex],
                            UpdateRevertMode: true));
                };

                autoChildren.Add(Win11Ui.ChildCard(Loc.T("settings.bright.learn"), Loc.T("settings.bright.learn.desc"),
                    Win11Ui.Switch(cfg.AutoBrightnessLearning, on =>
                    {
                        revertCombo.IsEnabled = !on;
                        _ = ctx.Backend.ExecuteAsync(new SetAutoBrightnessOptionsCommand(Learning: on));
                    })));
                autoChildren.Add(Win11Ui.ChildCard(Loc.T("settings.bright.revert"), Loc.T("settings.bright.revert.desc"), revertCombo));

                int[] medPresets = [0, 5, 10, 20, 30, 60];
                int[] medSecs = medPresets.Contains(cfg.AutoBrightnessMedianSec) ? medPresets : [cfg.AutoBrightnessMedianSec, .. medPresets];
                var medCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
                foreach (int s in medSecs)
                    medCombo.Items.Add(s == 0 ? Loc.T("settings.bright.median.off") : Loc.T("settings.bright.median.val", s));
                medCombo.SelectedIndex = Math.Max(0, Array.IndexOf(medSecs, cfg.AutoBrightnessMedianSec));
                medCombo.SelectionChanged += (_, _) =>
                {
                    if (medCombo.SelectedIndex >= 0)
                        _ = ctx.Backend.ExecuteAsync(new SetAutoBrightnessOptionsCommand(MedianSec: medSecs[medCombo.SelectedIndex]));
                };
                autoChildren.Add(Win11Ui.ChildCard(ForkLoc.T("ext.display.median"), ForkLoc.T("ext.display.median.desc"), medCombo));

                bool editAc = displayEditingAc ?? st.IsAcOnline;
                if (displayEditingAc is null) setDisplayEditingAc(editAc);
                curveEditor = new CurveEditorControl(
                    cfg,
                    latestLux,
                    editAc,
                    (forAc, pts) => _ = ctx.Backend.ExecuteAsync(new SetBrightnessCurveCommand(forAc, [.. pts.Select(BrightnessCurvePointDto.From)])),
                    isAcOnline: () => ctx.Store.Current.State.IsAcOnline);

                var curvePanel = new StackPanel { Spacing = 8, Padding = new Thickness(40, 10, 16, 10) };
                curvePanel.Children.Add(new TextBlock { Text = Loc.T("settings.bright.curve.group"), FontSize = 13.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                curvePanel.Children.Add(new SegmentedSwitchControl(
                    Loc.T("settings.bright.curve.ac"),
                    Loc.T("settings.bright.curve.battery"),
                    editAc,
                    picked => { setDisplayEditingAc(picked); curveEditor.SetSource(picked); }));
                curvePanel.Children.Add(curveEditor);
                var curveHintBlock = new TextBlock
                {
                    Text = ForkLoc.T("ext.display.curve.hint"),
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                };
                if (Win11Ui.TryGetThemeBrush("TextFillColorSecondaryBrush") is Microsoft.UI.Xaml.Media.Brush curveHintBrush)
                    curveHintBlock.Foreground = curveHintBrush;
                curvePanel.Children.Add(curveHintBlock);
                autoChildren.Add(curvePanel);

                var resetBtn = new Button { Content = Loc.T("settings.bright.curve.reset.btn") };
                resetBtn.Click += (_, _) => _ = ctx.Backend.ExecuteAsync(new ResetBrightnessCurveCommand());
                autoChildren.Add(Win11Ui.ChildCard(Loc.T("settings.bright.curve.reset"), Loc.T("settings.bright.curve.reset.desc"), resetBtn));
            }

            stack.Children.Add(Win11Ui.ExpanderCard(
                Loc.T("settings.bright.auto"),
                ForkLoc.T("ext.display.auto.desc"),
                Win11Ui.WithCapabilityIndicator(
                    Win11Ui.Switch(cfg.AutoBrightnessEnabled, on =>
                    {
                        _ = Task.Run(async () =>
                        {
                            await ctx.Backend.ExecuteAsync(new SetAutoBrightnessCommand(on)).ConfigureAwait(false);
                            stack.DispatcherQueue.TryEnqueue(() => rebuild());
                        });
                    }),
                    autoBriState,
                    "Automatic brightness requires both an ambient light sensor and controllable screen brightness.",
                    autoBriOverridden),
                autoChildren,
                FluentRegularIcon.WeatherSunny,
                isExpanded: cfg.AutoBrightnessEnabled));

            // Keep live ambient light readout visible even when Auto-brightness is off
            stack.Children.Add(Win11Ui.Card(
                Loc.T("settings.bright.lux"),
                Loc.T("settings.bright.lux.desc"),
                Win11Ui.WithCapabilityIndicator(
                    luxLabel,
                    alsState,
                    "No ambient light sensor was detected on this laptop.",
                    alsOverridden),
                FluentRegularIcon.Eye));

            var luxDq = luxLabel.DispatcherQueue;
            luxSub = ctx.Backend.SubscribeAmbientLux("DisplayPage", lux =>
            {
                latestLux = lux;
                luxDq.TryEnqueue(() =>
                {
                    if (luxSub is null) return;
                    luxLabel.Text = FormatLux(lux);
                    curveEditor?.UpdateLiveState(ctx.Store.Current.Config, lux);
                });
            });

            void OnStoreChanged(BackendSnapshot next, SnapshotChangeFlags flags)
            {
                if ((flags & SnapshotChangeFlags.Config) != 0)
                    curveEditor?.UpdateLiveState(next.Config, latestLux);
            }
            ctx.Store.Changed += OnStoreChanged;
            storeCleanup = () => ctx.Store.Changed -= OnStoreChanged;
        }

        if ((cfg.BrightnessCapEnabled || cfg.AutoBrightnessEnabled) && st.IsAdaptiveBrightnessEnabledInWindows)
        {
            var openDisplayBtn = new Button { Content = ForkLoc.T("ext.winsettings.display.open") };
            openDisplayBtn.Click += (_, _) => DesktopLaunchService.OpenWindowsSettings("ms-settings:display");
            stack.Children.Add(Win11Ui.Note(Loc.T("settings.bright.adaptive"), InfoBarSeverity.Warning, openDisplayBtn));
        }

        stack.Children.Add(Win11Ui.ExternalLinkCard(
            ForkLoc.T("ext.winsettings.display.hdr.title"),
            ForkLoc.T("ext.winsettings.display.hdr.desc"),
            FluentRegularIcon.Sparkle,
            () => DesktopLaunchService.OpenWindowsSettings("ms-settings:display-hdr")));
        stack.Children.Add(Win11Ui.ExternalLinkCard(
            ForkLoc.T("ext.winsettings.display.nightlight.title"),
            ForkLoc.T("ext.winsettings.display.nightlight.desc"),
            FluentRegularIcon.WeatherMoon,
            () => DesktopLaunchService.OpenWindowsSettings("ms-settings:nightlight")));
        stack.Children.Add(Win11Ui.ExternalLinkCard(
            ForkLoc.T("ext.winsettings.display.color.title"),
            ForkLoc.T("ext.winsettings.display.color.desc"),
            FluentRegularIcon.Color,
            () => DesktopLaunchService.OpenWindowsSettings("ms-settings:display")));

        // Refresh Rate Section
        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.hz.group")));
        var hzState = caps.FeatureCapabilities is { } hzCaps
            ? (hzCaps.SupportedRefreshRatesHz.Length > 1
                ? XiControl.SystemIntegration.FeatureSupportState.Supported
                : XiControl.SystemIntegration.FeatureSupportState.Unsupported)
            : XiControl.SystemIntegration.FeatureSupportState.Unknown;
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.refresh.feature"), Loc.T("settings.refresh.feature.desc"),
            Win11Ui.WithCapabilityIndicator(
                Win11Ui.Switch(cfg.RefreshRateFeatureEnabled, on =>
                {
                    _ = Task.Run(async () =>
                    {
                        await ctx.Backend.ExecuteAsync(new SetRefreshRateFeatureCommand(on)).ConfigureAwait(false);
                        stack.DispatcherQueue.TryEnqueue(() => rebuild());
                    });
                }),
                hzState,
                "This display only exposes a single refresh rate."),
            FluentRegularIcon.DesktopPulse));

        if (cfg.RefreshRateFeatureEnabled)
        {
            var holdSwitch = Win11Ui.Switch(cfg.HoldRefreshRate,
                on => _ = ctx.Backend.ExecuteAsync(new SetHoldRefreshRateCommand(on)),
                isEnabled: cfg.AutoRefreshRateEnabled);
            stack.Children.Add(Win11Ui.Card(ForkLoc.T("ext.display.hz.auto"), Loc.T("settings.hz.auto.desc"),
                Win11Ui.Switch(cfg.AutoRefreshRateEnabled, on =>
                {
                    holdSwitch.IsEnabled = on;
                    _ = ctx.Backend.ExecuteAsync(new SetAutoRefreshRateCommand(on));
                }), FluentRegularIcon.DesktopSync));
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.hz.hold"), Loc.T("settings.hz.hold.desc"), holdSwitch));

            stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.hz.rates")));
            int[] supported = [.. caps.SupportedRefreshRatesHz];
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.hz.ac"), Loc.T("settings.hz.ac.desc"),
                HzCombo(cfg.AcRefreshRateHz, supported, hz => _ = ctx.Backend.ExecuteAsync(new SetRefreshRatesCommand(hz, ctx.Store.Current.Config.BatteryRefreshRateHz)))));
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.hz.battery"), Loc.T("settings.hz.battery.desc"),
                HzCombo(cfg.BatteryRefreshRateHz, supported, hz => _ = ctx.Backend.ExecuteAsync(new SetRefreshRatesCommand(ctx.Store.Current.Config.AcRefreshRateHz, hz)))));
            stack.Children.Add(Win11Ui.Caption(Loc.T("settings.hz.note")));

            if (supported.Length >= 3)
            {
                var chosen = cfg.CycleRefreshRatesHz;
                var chipRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
                foreach (int hz in supported)
                {
                    int rate = hz;
                    bool on = chosen.Length == 0 || chosen.Contains(rate);
                    var cb = new CheckBox
                    {
                        Content = $"{rate} {Loc.T("settings.hz.unit")}",
                        IsChecked = on,
                        MinWidth = 0,
                    };
                    cb.Click += (_, _) => _ = ctx.Backend.ExecuteAsync(new SetCycleRefreshRateCommand(rate, cb.IsChecked == true));
                    chipRow.Children.Add(cb);
                }
                stack.Children.Add(Win11Ui.Card(
                    Loc.T("settings.hz.cycle"),
                    ForkLoc.T("ext.display.hz.cycle.desc"),
                    chipRow,
                    FluentRegularIcon.DesktopPulse));
            }
        }

        stack.Children.Add(Win11Ui.ExternalLinkCard(
            ForkLoc.T("ext.winsettings.display.adv.title"),
            ForkLoc.T("ext.winsettings.display.adv.desc"),
            FluentRegularIcon.Desktop,
            () => DesktopLaunchService.OpenWindowsSettings("ms-settings:display-advanced")));
        stack.Children.Add(Win11Ui.ExternalLinkCard(
            ForkLoc.T("ext.winsettings.display.gfx.title"),
            ForkLoc.T("ext.winsettings.display.gfx.desc"),
            FluentRegularIcon.DeveloperBoard,
            () => DesktopLaunchService.OpenWindowsSettings("ms-settings:display-advancedgraphics")));

        // Touchscreen control (moved here from System & drivers)
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.display.touch.group")));
        var tsKeepSwitch = Win11Ui.Switch(cfg.TouchscreenKeepOff,
            on => _ = ctx.Backend.ExecuteAsync(new SetTouchscreenFeatureCommand(KeepOff: on)),
            cfg.TouchscreenFeatureEnabled);
        SettingsExpanderControl? tsExpander = null;
        tsExpander = Win11Ui.ExpanderCard(
            Loc.T("settings.touchscreen.feature"),
            Loc.T("settings.touchscreen.feature.desc"),
            Win11Ui.Switch(cfg.TouchscreenFeatureEnabled, on =>
            {
                tsKeepSwitch.IsEnabled = on;
                tsExpander?.SetExpanded(on);
                _ = ctx.Backend.ExecuteAsync(new SetTouchscreenFeatureCommand(Enabled: on));
            }),
            [Win11Ui.ChildCard(Loc.T("settings.keepoff"), Loc.T("settings.keepoff.note"), tsKeepSwitch)],
            FluentRegularIcon.Tablet,
            isExpanded: cfg.TouchscreenFeatureEnabled);
        stack.Children.Add(tsExpander);

        IDisposable? cleanup = (luxSub is not null || storeCleanup is not null)
            ? new DisposableAction(() => { luxSub?.Dispose(); storeCleanup?.Invoke(); })
            : null;
        return new SettingsPageView(stack, cleanup);

        static string FormatLux(float lux) =>
            float.IsNaN(lux) ? "—" : Loc.T("settings.bright.lux.val", Math.Round(lux));
    }

    private static ComboBox BuildProfileCombo(SettingsContext ctx, bool ac, bool enabled)
    {
        var cfg = ctx.Store.Current.Config;
        var cur = ac ? cfg.AcPerfMode : cfg.BatteryPerfMode;
        var hidden = ac ? cfg.HiddenModesAc : cfg.HiddenModesBattery;
        var visible = PerfModeInfo.AllModes.Where(m => !hidden.Contains(m)).ToHashSet();
        var modes = PerfModeInfo.AllModes.Where(m => m == cur || visible.Contains(m)).ToArray();

        var combo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth, IsEnabled = enabled };
        combo.Items.Add(Loc.T("settings.profile.nochange"));
        foreach (var m in modes) combo.Items.Add(Loc.T(PerfModeInfo.LocalizationKey(m) ?? "mode.auto"));
        combo.SelectedIndex = cur is PerfMode pm ? Array.FindIndex(modes, m => m == pm) + 1 : 0;
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex >= 0)
                _ = ctx.Backend.ExecuteAsync(new SetProfileModeCommand(ac, combo.SelectedIndex == 0 ? null : modes[combo.SelectedIndex - 1]));
        };
        return combo;
    }

    private static ComboBox PercentCombo(int current, bool enabled, Action<int> apply)
    {
        int[] presets = [.. Enumerable.Range(0, 15).Select(i => 100 - i * 5)];
        int[] caps = presets.Contains(current) ? presets : [current, .. presets];
        var combo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth, IsEnabled = enabled };
        foreach (int c in caps) combo.Items.Add($"{c}%");
        combo.SelectedIndex = Math.Max(0, Array.IndexOf(caps, current));
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex >= 0) apply(caps[combo.SelectedIndex]);
        };
        return combo;
    }

    private static ComboBox HzCombo(int current, int[] supported, Action<int> apply)
    {
        int[] rates = supported.Contains(current) ? supported : [.. supported.Append(current).Order()];
        var combo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
        foreach (int r in rates) combo.Items.Add($"{r} {Loc.T("settings.hz.unit")}");
        combo.SelectedIndex = Math.Max(0, Array.IndexOf(rates, current));
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex >= 0) apply(rates[combo.SelectedIndex]);
        };
        return combo;
    }
}

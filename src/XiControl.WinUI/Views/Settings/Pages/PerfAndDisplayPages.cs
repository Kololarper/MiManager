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

        var dq = stack.DispatcherQueue;
        int perfDisposed = 0;
        bool suppressUiSync = false;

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
        var primaryTextBrush = Win11Ui.TryGetThemeBrush("TextFillColorPrimaryBrush");
        var secondaryTextBrush = Win11Ui.TryGetThemeBrush("TextFillColorSecondaryBrush");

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
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        };
        var hdrBat = new TextBlock
        {
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        };
        void SyncSourceHeaders(bool isAcOnline)
        {
            hdrAc.Text = isAcOnline ? $"{ForkLoc.T("ext.perf.col.ac")} ●" : ForkLoc.T("ext.perf.col.ac");
            hdrAc.FontWeight = isAcOnline ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            if ((isAcOnline ? primaryTextBrush : secondaryTextBrush) is { } acBrush) hdrAc.Foreground = acBrush;

            hdrBat.Text = !isAcOnline ? $"{ForkLoc.T("ext.perf.col.bat")} ●" : ForkLoc.T("ext.perf.col.bat");
            hdrBat.FontWeight = !isAcOnline ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            if ((!isAcOnline ? primaryTextBrush : secondaryTextBrush) is { } batBrush) hdrBat.Foreground = batBrush;
        }
        SyncSourceHeaders(st.IsAcOnline);
        Grid.SetColumn(hdrMode, 0);
        Grid.SetColumn(hdrAc, 1);
        Grid.SetColumn(hdrBat, 2);
        matrixGrid.Children.Add(hdrMode);
        matrixGrid.Children.Add(hdrAc);
        matrixGrid.Children.Add(hdrBat);

        bool perfUsable = perfState != XiControl.SystemIntegration.FeatureSupportState.Unsupported || perfOverridden;
        var modeCheckRows = new List<(PerfMode Mode, CheckBox Ac, CheckBox Bat)>();

        void RefreshMatrixState(HardwareConfigSnapshot liveCfg)
        {
            bool allowHideAc = liveCfg.CanHideMoreModesAc;
            bool allowHideBat = liveCfg.CanHideMoreModesBattery;
            var hAc = liveCfg.HiddenModesAc;
            var hBat = liveCfg.HiddenModesBattery;
            foreach (var (mode, cbAc, cbBat) in modeCheckRows)
            {
                bool vAc = !hAc.Contains(mode);
                bool vBat = !hBat.Contains(mode);
                if (cbAc.IsChecked != vAc) cbAc.IsChecked = vAc;
                if (cbBat.IsChecked != vBat) cbBat.IsChecked = vBat;
                cbAc.IsEnabled = perfUsable && (!vAc || allowHideAc);
                cbBat.IsEnabled = perfUsable && (!vBat || allowHideBat);
            }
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
            var divider = Win11Ui.RowDivider();
            divider.Margin = new Thickness(-16, 0, -16, 0);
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
            cbAc.Click += (_, _) =>
            {
                bool on = cbAc.IsChecked == true;
                _ = Task.Run(async () =>
                {
                    await ctx.Backend.ExecuteAsync(new SetModeVisibilityCommand(m, on, ForAc: true)).ConfigureAwait(false);
                    dq.TryEnqueue(() =>
                    {
                        if (Volatile.Read(ref perfDisposed) == 0)
                            RefreshMatrixState(ctx.Store.Current.Config);
                    });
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
            cbBat.Click += (_, _) =>
            {
                bool on = cbBat.IsChecked == true;
                _ = Task.Run(async () =>
                {
                    await ctx.Backend.ExecuteAsync(new SetModeVisibilityCommand(m, on, ForAc: false)).ConfigureAwait(false);
                    dq.TryEnqueue(() =>
                    {
                        if (Volatile.Read(ref perfDisposed) == 0)
                            RefreshMatrixState(ctx.Store.Current.Config);
                    });
                });
            };
            modeCheckRows.Add((m, cbAc, cbBat));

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
            Child = matrixGrid,
        };
        Win11Ui.ApplyStyle(matrixBorder, "SettingsPanelSurfaceStyle");
        if (perfOverridden || perfState != XiControl.SystemIntegration.FeatureSupportState.Supported)
            stack.Children.Add(Win11Ui.WithCapabilityIndicator(matrixBorder, perfState, "Performance mode control is not supported by this laptop's firmware.", perfOverridden));
        else
            stack.Children.Add(matrixBorder);

        // Startup mode (separated from Automatic AC/Battery switching; updated in-place — no page rebuild)
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.perf.start.group")));
        var curStrat = cfg.StartStrategy;
        bool usingProfiles = curStrat == StartStrategy.Profiles;
        var startupRadios = new List<(StartStrategy Strat, RadioButton Radio)>();
        ToggleSwitch? profilesSwitch = null;
        SettingsExpanderControl? profilesExpander = null;
        var (acProfileCombo, syncAcProfile) = BuildProfileCombo(ctx, true, usingProfiles, () => suppressUiSync);
        var (batProfileCombo, syncBatProfile) = BuildProfileCombo(ctx, false, usingProfiles, () => suppressUiSync);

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
                if (suppressUiSync) return;
                suppressUiSync = true;
                if (profilesSwitch?.Tag is Action<bool> setProf) setProf(false);
                SyncProfilesUi(false);
                suppressUiSync = false;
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
            if (suppressUiSync) return;
            var target = on ? StartStrategy.Profiles : StartStrategy.Restore;
            suppressUiSync = true;
            SyncProfilesUi(on);
            if (on)
            {
                foreach (var (_, r) in startupRadios) r.IsChecked = false;
            }
            else
            {
                foreach (var (stKey, r) in startupRadios) r.IsChecked = stKey == StartStrategy.Restore;
            }
            suppressUiSync = false;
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
        var winPowerSwitch = Win11Ui.Switch(cfg.WindowsPowerModeSync, on => _ = ctx.Backend.ExecuteAsync(new SetWindowsPowerModeSyncCommand(on)), isEnabled: !blocked);
        stack.Children.Add(Win11Ui.Card(
            ForkLoc.T("ext.perf.winpower.title"),
            blocked
                ? ForkLoc.T("ext.perf.winpower.blocked")
                : ForkLoc.T("ext.perf.winpower.desc"),
            winPowerSwitch,
            FluentRegularIcon.Gauge));

        var energySaverSwitch = Win11Ui.Switch(cfg.EnergySaverEcoSync, on => _ = ctx.Backend.ExecuteAsync(new SetEnergySaverEcoSyncCommand(on)));
        stack.Children.Add(Win11Ui.Card(
            ForkLoc.T("ext.perf.energysaver"),
            ForkLoc.T("ext.perf.energysaver.desc"),
            energySaverSwitch,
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
        var owlSwitch = Win11Ui.Switch(cfg.OwlFeatureEnabled, on => _ = ctx.Backend.ExecuteAsync(new SetOwlFeatureCommand(on)));
        stack.Children.Add(Win11Ui.Card(
            Loc.T("settings.owl.feature"),
            Loc.T("settings.owl.feature.desc"),
            owlSwitch,
            FluentRegularIcon.WeatherMoon));

        // Thermal sensor (DPTF Temperature Domain — live-updated every 2 s even while dropdown is open)
        var thermalHost = new StackPanel { Spacing = 4 };
        thermalHost.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.sec.thermal")));
        thermalHost.Children.Add(Win11Ui.Caption(ForkLoc.T("ext.perf.temp.loading")));
        stack.Children.Add(thermalHost);

        int?[]? thermalValues = null;
        TextBlock[]? thermalItemLabels = null;
        ComboBox? tempCombo = null;
        Microsoft.UI.Dispatching.DispatcherQueueTimer? thermalTimer = null;
        int thermalPollInFlight = 0;
        bool thermalLoaded = false;
        int thermalLoadInFlight = 0;

        void UpdateThermalLabels(IReadOnlyList<ThermalDomainSnapshot> domains)
        {
            if (thermalValues is null || thermalItemLabels is null) return;
            for (int i = 0; i < thermalValues.Length && i < thermalItemLabels.Length; i++)
                thermalItemLabels[i].Text = DomainLabel(thermalValues[i], domains);
        }

        void SyncTempSelection(int? selected)
        {
            if (tempCombo is null || thermalValues is null) return;
            int idx = Math.Max(0, Array.IndexOf(thermalValues, selected));
            if (tempCombo.SelectedIndex == idx) return;
            suppressUiSync = true;
            try { tempCombo.SelectedIndex = idx; }
            finally { suppressUiSync = false; }
        }

        void LoadThermalDomains()
        {
            if (Volatile.Read(ref perfDisposed) != 0 || Interlocked.Exchange(ref thermalLoadInFlight, 1) != 0) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    var domains = await ctx.Backend.GetThermalDomainsAsync().ConfigureAwait(false);
                    var curSnap = ctx.Store.Current;
                    int? selected = curSnap.Config.TemperatureDomainIndex;
                    int[] indexes = [.. domains.Where(d => d.IsPlausible).Select(d => d.Index)];
                    if (selected is int sel && !indexes.Contains(sel)) indexes = [.. indexes, sel];

                    dq.TryEnqueue(() =>
                    {
                        if (Volatile.Read(ref perfDisposed) != 0) return;
                        if (indexes.Length == 0)
                        {
                            if (curSnap.Revision > 0)
                            {
                                thermalLoaded = true;
                                thermalHost.Children.Clear();
                            }
                            return;
                        }

                        thermalLoaded = true;
                        thermalHost.Children.Clear();
                        thermalHost.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.sec.thermal")));
                        thermalValues = [null, .. indexes.Select(i => (int?)i)];
                        thermalItemLabels = new TextBlock[thermalValues.Length];
                        tempCombo = new ComboBox { MinWidth = Win11Ui.ComboWideWidth };
                        for (int i = 0; i < thermalValues.Length; i++)
                        {
                            var tb = new TextBlock { Text = DomainLabel(thermalValues[i], domains) };
                            thermalItemLabels[i] = tb;
                            tempCombo.Items.Add(tb);
                        }
                        tempCombo.SelectedIndex = Math.Max(0, Array.IndexOf(thermalValues, selected));
                        tempCombo.SelectionChanged += (_, _) =>
                        {
                            if (suppressUiSync || tempCombo.SelectedIndex < 0 || tempCombo.SelectedIndex >= thermalValues.Length) return;
                            _ = ctx.Backend.ExecuteAsync(new SetTemperatureDomainCommand(thermalValues[tempCombo.SelectedIndex]));
                        };
                        thermalHost.Children.Add(Win11Ui.Card(Loc.T("settings.temp.sensor"), ForkLoc.T("ext.perf.temp.desc"), tempCombo, FluentRegularIcon.Temperature));

                        thermalTimer?.Stop();
                        thermalTimer = dq.CreateTimer();
                        thermalTimer.Interval = TimeSpan.FromSeconds(2);
                        thermalTimer.IsRepeating = true;
                        thermalTimer.Tick += (_, _) =>
                        {
                            if (Volatile.Read(ref perfDisposed) != 0 || Interlocked.Exchange(ref thermalPollInFlight, 1) != 0) return;
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    var latest = await ctx.Backend.GetThermalDomainsAsync().ConfigureAwait(false);
                                    dq.TryEnqueue(() =>
                                    {
                                        if (Volatile.Read(ref perfDisposed) == 0) UpdateThermalLabels(latest);
                                    });
                                }
                                finally { Interlocked.Exchange(ref thermalPollInFlight, 0); }
                            });
                        };
                        thermalTimer.Start();
                    });
                }
                finally { Interlocked.Exchange(ref thermalLoadInFlight, 0); }
            });
        }
        LoadThermalDomains();

        var lastPerfState = perfState;
        var lastPerfOverridden = perfOverridden;
        bool lastBlocked = blocked;

        void OnPerfStoreChanged(BackendSnapshot next, SnapshotChangeFlags flags)
        {
            if (Volatile.Read(ref perfDisposed) != 0) return;
            if ((flags & (SnapshotChangeFlags.State | SnapshotChangeFlags.Config | SnapshotChangeFlags.Capabilities)) == 0) return;
            dq.TryEnqueue(() =>
            {
                if (Volatile.Read(ref perfDisposed) != 0) return;
                var ov = ctx.UiPrefs.Current.CapabilityOverrides;
                var (nPerfState, nPerfOv) = next.Capabilities.ResolveFeature("PerformanceModes", r => r.PerformanceModes, ov);
                bool nBlocked = next.Capabilities.PowerModeSyncBlockedByOemService;
                if (nPerfState != lastPerfState || nPerfOv != lastPerfOverridden || nBlocked != lastBlocked)
                {
                    rebuild();
                    return;
                }

                suppressUiSync = true;
                try
                {
                    if ((flags & SnapshotChangeFlags.State) != 0)
                        SyncSourceHeaders(next.State.IsAcOnline);

                    if ((flags & SnapshotChangeFlags.Config) != 0)
                    {
                        var nc = next.Config;
                        RefreshMatrixState(nc);

                        bool profOn = nc.StartStrategy == StartStrategy.Profiles;
                        if (profilesSwitch?.Tag is Action<bool> setProf) setProf(profOn);
                        SyncProfilesUi(profOn);
                        foreach (var (s, r) in startupRadios)
                        {
                            bool shouldCheck = !profOn && nc.StartStrategy == s;
                            if (r.IsChecked != shouldCheck) r.IsChecked = shouldCheck;
                        }
                        syncAcProfile(nc, profOn);
                        syncBatProfile(nc, profOn);

                        if (winPowerSwitch.Tag is Action<bool> setWp) setWp(nc.WindowsPowerModeSync);
                        if (energySaverSwitch.Tag is Action<bool> setEs) setEs(nc.EnergySaverEcoSync);
                        if (owlSwitch.Tag is Action<bool> setOwl) setOwl(nc.OwlFeatureEnabled);
                        SyncTempSelection(nc.TemperatureDomainIndex);
                    }
                }
                finally { suppressUiSync = false; }

                if (next.Revision > 0 && !thermalLoaded)
                    LoadThermalDomains();
            });
        }

        void OnPerfUiPrefsChanged(UiPreferencesSnapshot nextPrefs)
        {
            if (Volatile.Read(ref perfDisposed) != 0) return;
            dq.TryEnqueue(() =>
            {
                if (Volatile.Read(ref perfDisposed) != 0) return;
                var (nPerfState, nPerfOv) = ctx.Store.Current.Capabilities.ResolveFeature("PerformanceModes", r => r.PerformanceModes, nextPrefs.CapabilityOverrides);
                if (nPerfState != lastPerfState || nPerfOv != lastPerfOverridden)
                    rebuild();
            });
        }

        ctx.Store.Changed += OnPerfStoreChanged;
        ctx.UiPrefs.Changed += OnPerfUiPrefsChanged;

        var perfCleanup = new DisposableAction(() =>
        {
            Interlocked.Exchange(ref perfDisposed, 1);
            ctx.Store.Changed -= OnPerfStoreChanged;
            ctx.UiPrefs.Changed -= OnPerfUiPrefsChanged;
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
        var dq = stack.DispatcherQueue;
        int disposed = 0;
        bool suppressSync = false;
        IDisposable? luxSub = null;
        float latestLux = st.CurrentAmbientLux;
        CurveEditorControl? curveEditor = null;
        TextBlock? luxLabel = null;
        ToggleSwitch? learnSwitch = null;
        ComboBox? revertCombo = null;
        string?[]? revertValues = null;
        ComboBox? medCombo = null;
        int[]? medSecs = null;

        // Brightness Cap
        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.bright.group")));
        var (capAcCombo, capAcVals) = PercentCombo(cfg.BrightnessCapAc, cfg.BrightnessCapEnabled,
            v => _ = ctx.Backend.ExecuteAsync(new SetBrightnessCapCommand(AcCap: v)), () => suppressSync);
        var (capBatCombo, capBatVals) = PercentCombo(cfg.BrightnessCapBattery, cfg.BrightnessCapEnabled,
            v => _ = ctx.Backend.ExecuteAsync(new SetBrightnessCapCommand(BatteryCap: v)), () => suppressSync);
        SettingsExpanderControl? capExpander = null;
        var dispOverrides = ctx.UiPrefs.Current.CapabilityOverrides;
        var (briState, briOverridden) = caps.ResolveFeature("ScreenBrightness", r => r.ScreenBrightness, dispOverrides);
        var capSwitch = Win11Ui.Switch(cfg.BrightnessCapEnabled, on =>
        {
            capAcCombo.IsEnabled = on;
            capBatCombo.IsEnabled = on;
            capExpander?.SetExpanded(on);
            _ = ctx.Backend.ExecuteAsync(new SetBrightnessCapCommand(Enabled: on));
        });
        capExpander = Win11Ui.ExpanderCard(
            Loc.T("settings.bright.cap"),
            ForkLoc.T("ext.display.cap.desc"),
            Win11Ui.WithCapabilityIndicator(
                capSwitch,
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
        var rememberSwitch = Win11Ui.Switch(cfg.RememberBrightness, on => _ = ctx.Backend.ExecuteAsync(new SetRememberBrightnessCommand(on)), isEnabled: !cfg.AutoBrightnessEnabled);
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.profile.brightness"), Loc.T("settings.brightness.desc"),
            rememberSwitch,
            FluentRegularIcon.Lightbulb));

        // Ambient Light Sensor Auto-Brightness (grouped in a single SettingsExpander)
        bool initHasAls = caps.HasAmbientLightSensor;
        bool initAutoBri = cfg.AutoBrightnessEnabled;
        var (initAutoBriState, initAutoBriOverridden) = caps.ResolveFeature("AutoBrightness", r => r.AutoBrightness, dispOverrides);
        var (initAlsState, initAlsOverridden) = caps.ResolveFeature("AmbientLightSensor", r => r.AmbientLightSensor, dispOverrides);
        if (initHasAls)
        {
            luxLabel = Win11Ui.ValueText(FormatLux(latestLux));

            var autoChildren = new List<UIElement>();
            if (initAutoBri)
            {
                revertValues = [null, "battery", "off"];
                revertCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth, IsEnabled = !cfg.AutoBrightnessLearning };
                revertCombo.Items.Add(Loc.T("settings.bright.revert.always"));
                revertCombo.Items.Add(Loc.T("settings.bright.revert.battery"));
                revertCombo.Items.Add(Loc.T("settings.bright.revert.off"));
                revertCombo.SelectedIndex = Math.Max(0, Array.IndexOf(revertValues, cfg.AutoBrightnessRevertMode?.ToLowerInvariant()));
                revertCombo.SelectionChanged += (_, _) =>
                {
                    if (suppressSync || revertCombo.SelectedIndex < 0) return;
                    _ = ctx.Backend.ExecuteAsync(new SetAutoBrightnessOptionsCommand(
                        RevertMode: revertValues[revertCombo.SelectedIndex],
                        UpdateRevertMode: true));
                };

                learnSwitch = Win11Ui.Switch(cfg.AutoBrightnessLearning, on =>
                {
                    if (revertCombo is not null) revertCombo.IsEnabled = !on;
                    _ = ctx.Backend.ExecuteAsync(new SetAutoBrightnessOptionsCommand(Learning: on));
                });
                autoChildren.Add(Win11Ui.ChildCard(Loc.T("settings.bright.learn"), Loc.T("settings.bright.learn.desc"), learnSwitch));
                autoChildren.Add(Win11Ui.ChildCard(Loc.T("settings.bright.revert"), Loc.T("settings.bright.revert.desc"), revertCombo));

                int[] medPresets = [0, 5, 10, 20, 30, 60];
                medSecs = medPresets.Contains(cfg.AutoBrightnessMedianSec) ? medPresets : [cfg.AutoBrightnessMedianSec, .. medPresets];
                medCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
                foreach (int s in medSecs)
                    medCombo.Items.Add(s == 0 ? Loc.T("settings.bright.median.off") : Loc.T("settings.bright.median.val", s));
                medCombo.SelectedIndex = Math.Max(0, Array.IndexOf(medSecs, cfg.AutoBrightnessMedianSec));
                medCombo.SelectionChanged += (_, _) =>
                {
                    if (suppressSync || medCombo.SelectedIndex < 0) return;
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

                var curvePanel = new StackPanel { Spacing = 8 };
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
                autoChildren.Add(Win11Ui.InlineExpanderPanel(curvePanel));

                var resetBtn = new Button { Content = Loc.T("settings.bright.curve.reset.btn") };
                resetBtn.Click += (_, _) => _ = ctx.Backend.ExecuteAsync(new ResetBrightnessCurveCommand());
                autoChildren.Add(Win11Ui.ChildCard(Loc.T("settings.bright.curve.reset"), Loc.T("settings.bright.curve.reset.desc"), resetBtn));
            }

            stack.Children.Add(Win11Ui.ExpanderCard(
                Loc.T("settings.bright.auto"),
                ForkLoc.T("ext.display.auto.desc"),
                Win11Ui.WithCapabilityIndicator(
                    Win11Ui.Switch(initAutoBri, on =>
                    {
                        _ = Task.Run(async () =>
                        {
                            await ctx.Backend.ExecuteAsync(new SetAutoBrightnessCommand(on)).ConfigureAwait(false);
                            dq.TryEnqueue(() => { if (Volatile.Read(ref disposed) == 0) rebuild(); });
                        });
                    }),
                    initAutoBriState,
                    "Automatic brightness requires both an ambient light sensor and controllable screen brightness.",
                    initAutoBriOverridden),
                autoChildren,
                FluentRegularIcon.WeatherSunny,
                isExpanded: initAutoBri));

            // Keep live ambient light readout visible even when Auto-brightness is off
            stack.Children.Add(Win11Ui.Card(
                Loc.T("settings.bright.lux"),
                Loc.T("settings.bright.lux.desc"),
                Win11Ui.WithCapabilityIndicator(
                    luxLabel,
                    initAlsState,
                    "No ambient light sensor was detected on this laptop.",
                    initAlsOverridden),
                FluentRegularIcon.Eye));

            luxSub = ctx.Backend.SubscribeAmbientLux("DisplayPage", lux =>
            {
                latestLux = lux;
                dq.TryEnqueue(() =>
                {
                    if (Volatile.Read(ref disposed) != 0) return;
                    if (luxLabel is not null) luxLabel.Text = FormatLux(lux);
                    curveEditor?.UpdateLiveState(ctx.Store.Current.Config, lux);
                });
            });
        }

        bool initShowAdaptiveWarn = (cfg.BrightnessCapEnabled || cfg.AutoBrightnessEnabled) && st.IsAdaptiveBrightnessEnabledInWindows;
        if (initShowAdaptiveWarn)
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

        // Panel Profiles (Hardware 3D LUT via Intel IGCL + optional user-imported .m3d/.icc)
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.display.panel.group")));
        var discoveredProfiles = XiControl.SystemIntegration.PanelProfileEngine.DiscoverProfiles(caps.PanelId).ToList();
        var profileCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
        bool suppressProfileEvt = false;

        void PopulateProfiles(string selectedId)
        {
            suppressProfileEvt = true;
            profileCombo.Items.Clear();
            discoveredProfiles = XiControl.SystemIntegration.PanelProfileEngine.DiscoverProfiles(caps.PanelId).ToList();
            int selIdx = 0;
            for (int i = 0; i < discoveredProfiles.Count; i++)
            {
                var p = discoveredProfiles[i];
                string label = p.SourceKind switch
                {
                    "xiaomi" => $"{p.DisplayName} (Xiaomi)",
                    "local" => $"{p.DisplayName} (Local)",
                    _ => p.Id switch
                    {
                        "native" => ForkLoc.T("ext.display.panel.native"),
                        "eyecare" => ForkLoc.T("ext.display.panel.eyecare"),
                        "reading" => ForkLoc.T("ext.display.panel.reading"),
                        "coding" => ForkLoc.T("ext.display.panel.coding"),
                        "vivid" => ForkLoc.T("ext.display.panel.vivid"),
                        _ => p.DisplayName,
                    },
                };
                profileCombo.Items.Add(label);
                if (string.Equals(p.Id, selectedId, StringComparison.OrdinalIgnoreCase))
                    selIdx = i;
            }
            profileCombo.SelectedIndex = selIdx;
            suppressProfileEvt = false;
        }

        PopulateProfiles(st.ActivePanelProfile);
        profileCombo.SelectionChanged += (_, _) =>
        {
            if (suppressProfileEvt || profileCombo.SelectedIndex < 0 || profileCombo.SelectedIndex >= discoveredProfiles.Count)
                return;
            var chosen = discoveredProfiles[profileCombo.SelectedIndex];
            _ = ctx.Backend.ExecuteAsync(new SetPanelProfileCommand(chosen.Id));
        };

        var panelActionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var importProfileBtn = new Button { Content = ForkLoc.T("ext.display.panel.import") };
        importProfileBtn.Click += async (_, _) =>
        {
            try
            {
                var picker = new Windows.Storage.Pickers.FileOpenPicker();
                picker.FileTypeFilter.Add(".m3d");
                picker.FileTypeFilter.Add(".icc");
                picker.FileTypeFilter.Add(".icm");
                if (stack.XamlRoot?.ContentIslandEnvironment?.AppWindowId is { } winId)
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, Microsoft.UI.Win32Interop.GetWindowFromWindowId(winId));
                var picked = await picker.PickSingleFileAsync();
                if (picked is null) return;
                string? imported = XiControl.SystemIntegration.PanelProfileEngine.ImportProfileFile(picked.Path);
                if (imported is null) return;
                if (imported.EndsWith(".m3d", StringComparison.OrdinalIgnoreCase))
                {
                    string newId = $"file:{imported}";
                    PopulateProfiles(newId);
                    _ = ctx.Backend.ExecuteAsync(new SetPanelProfileCommand(newId));
                }
                else
                {
                    XiControl.SystemIntegration.PanelProfileEngine.InstallAndApplyColorProfile(imported);
                }
            }
            catch { /* picker cancelled or unavailable */ }
        };
        var openProfilesDirBtn = new Button { Content = ForkLoc.T("ext.display.panel.openfolder") };
        openProfilesDirBtn.Click += (_, _) =>
        {
            string dir = XiControl.SystemIntegration.PanelProfileEngine.UserProfilesDirectory;
            Directory.CreateDirectory(dir);
            DesktopLaunchService.OpenUrl(dir);
        };
        var panelGuideBtn = new Button { Content = ForkLoc.T("ext.display.panel.guide") };
        panelGuideBtn.Click += (_, _) =>
            DesktopLaunchService.OpenUrl("https://github.com/Kololarper/MiManager#panel-profiles");
        panelActionRow.Children.Add(importProfileBtn);
        panelActionRow.Children.Add(openProfilesDirBtn);
        panelActionRow.Children.Add(panelGuideBtn);

        string panelDesc = !string.IsNullOrWhiteSpace(caps.PanelId)
            ? $"Panel {caps.PanelId} · {(caps.HasPanel3DLut ? "Intel IGCL 3D LUT" : "IGCL unavailable")}"
            : ForkLoc.T("ext.display.panel.desc");

        stack.Children.Add(Win11Ui.ExpanderCard(
            ForkLoc.T("ext.display.panel.mode"),
            panelDesc,
            profileCombo,
            [Win11Ui.ChildCard(ForkLoc.T("ext.display.panel.custom"), ForkLoc.T("ext.display.panel.note"), panelActionRow)],
            FluentRegularIcon.Color,
            isExpanded: false));

        // Refresh Rate Section
        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.hz.group")));
        var initHzState = caps.FeatureCapabilities is { } hzCaps
            ? (hzCaps.SupportedRefreshRatesHz.Length > 1
                ? XiControl.SystemIntegration.FeatureSupportState.Supported
                : XiControl.SystemIntegration.FeatureSupportState.Unsupported)
            : XiControl.SystemIntegration.FeatureSupportState.Unknown;
        bool initHzEnabled = cfg.RefreshRateFeatureEnabled;
        string initSupportedHz = string.Join(",", caps.SupportedRefreshRatesHz);
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.refresh.feature"), Loc.T("settings.refresh.feature.desc"),
            Win11Ui.WithCapabilityIndicator(
                Win11Ui.Switch(initHzEnabled, on =>
                {
                    _ = Task.Run(async () =>
                    {
                        await ctx.Backend.ExecuteAsync(new SetRefreshRateFeatureCommand(on)).ConfigureAwait(false);
                        dq.TryEnqueue(() => { if (Volatile.Read(ref disposed) == 0) rebuild(); });
                    });
                }),
                initHzState,
                "This display only exposes a single refresh rate."),
            FluentRegularIcon.DesktopPulse));

        ToggleSwitch? autoHzSwitch = null;
        ToggleSwitch? holdSwitch = null;
        ComboBox? acHzCombo = null;
        int[]? acHzVals = null;
        ComboBox? batHzCombo = null;
        int[]? batHzVals = null;
        var cycleCheckboxes = new List<(int Rate, CheckBox Cb)>();

        if (initHzEnabled)
        {
            holdSwitch = Win11Ui.Switch(cfg.HoldRefreshRate,
                on => _ = ctx.Backend.ExecuteAsync(new SetHoldRefreshRateCommand(on)),
                isEnabled: cfg.AutoRefreshRateEnabled);
            autoHzSwitch = Win11Ui.Switch(cfg.AutoRefreshRateEnabled, on =>
            {
                holdSwitch.IsEnabled = on;
                _ = ctx.Backend.ExecuteAsync(new SetAutoRefreshRateCommand(on));
            });
            stack.Children.Add(Win11Ui.Card(ForkLoc.T("ext.display.hz.auto"), Loc.T("settings.hz.auto.desc"),
                autoHzSwitch, FluentRegularIcon.DesktopSync));
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.hz.hold"), Loc.T("settings.hz.hold.desc"), holdSwitch));

            stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.hz.rates")));
            int[] supported = [.. caps.SupportedRefreshRatesHz];
            (acHzCombo, acHzVals) = HzCombo(cfg.AcRefreshRateHz, supported,
                hz => _ = ctx.Backend.ExecuteAsync(new SetRefreshRatesCommand(hz, ctx.Store.Current.Config.BatteryRefreshRateHz)), () => suppressSync);
            (batHzCombo, batHzVals) = HzCombo(cfg.BatteryRefreshRateHz, supported,
                hz => _ = ctx.Backend.ExecuteAsync(new SetRefreshRatesCommand(ctx.Store.Current.Config.AcRefreshRateHz, hz)), () => suppressSync);
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.hz.ac"), Loc.T("settings.hz.ac.desc"), acHzCombo));
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.hz.battery"), Loc.T("settings.hz.battery.desc"), batHzCombo));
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
                    cycleCheckboxes.Add((rate, cb));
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
        var tsSwitch = Win11Ui.Switch(cfg.TouchscreenFeatureEnabled, on =>
        {
            tsKeepSwitch.IsEnabled = on;
            tsExpander?.SetExpanded(on);
            _ = ctx.Backend.ExecuteAsync(new SetTouchscreenFeatureCommand(Enabled: on));
        });
        tsExpander = Win11Ui.ExpanderCard(
            Loc.T("settings.touchscreen.feature"),
            Loc.T("settings.touchscreen.feature.desc"),
            tsSwitch,
            [Win11Ui.ChildCard(Loc.T("settings.keepoff"), Loc.T("settings.keepoff.note"), tsKeepSwitch)],
            FluentRegularIcon.Tablet,
            isExpanded: cfg.TouchscreenFeatureEnabled);
        stack.Children.Add(tsExpander);

        void OnDisplayStoreChanged(BackendSnapshot next, SnapshotChangeFlags flags)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            if ((flags & (SnapshotChangeFlags.State | SnapshotChangeFlags.Config | SnapshotChangeFlags.Capabilities)) == 0) return;
            dq.TryEnqueue(() =>
            {
                if (Volatile.Read(ref disposed) != 0) return;
                var nc = next.Config;
                var ns = next.State;
                var nCaps = next.Capabilities;
                var ov = ctx.UiPrefs.Current.CapabilityOverrides;

                var (nBriState, nBriOv) = nCaps.ResolveFeature("ScreenBrightness", r => r.ScreenBrightness, ov);
                var (nAutoBriState, nAutoBriOv) = nCaps.ResolveFeature("AutoBrightness", r => r.AutoBrightness, ov);
                var (nAlsState, nAlsOv) = nCaps.ResolveFeature("AmbientLightSensor", r => r.AmbientLightSensor, ov);
                var nHzState = nCaps.FeatureCapabilities is { } nHzCaps
                    ? (nHzCaps.SupportedRefreshRatesHz.Length > 1
                        ? XiControl.SystemIntegration.FeatureSupportState.Supported
                        : XiControl.SystemIntegration.FeatureSupportState.Unsupported)
                    : XiControl.SystemIntegration.FeatureSupportState.Unknown;
                bool nShowAdaptive = (nc.BrightnessCapEnabled || nc.AutoBrightnessEnabled) && ns.IsAdaptiveBrightnessEnabledInWindows;
                string nSupportedHz = string.Join(",", nCaps.SupportedRefreshRatesHz);

                if (nCaps.HasAmbientLightSensor != initHasAls
                    || nc.AutoBrightnessEnabled != initAutoBri
                    || nShowAdaptive != initShowAdaptiveWarn
                    || nc.RefreshRateFeatureEnabled != initHzEnabled
                    || !string.Equals(nSupportedHz, initSupportedHz, StringComparison.Ordinal)
                    || nBriState != briState || nBriOv != briOverridden
                    || (initHasAls && (nAutoBriState != initAutoBriState || nAutoBriOv != initAutoBriOverridden
                        || nAlsState != initAlsState || nAlsOv != initAlsOverridden))
                    || nHzState != initHzState)
                {
                    rebuild();
                    return;
                }

                if ((flags & SnapshotChangeFlags.State) != 0 && float.IsNaN(latestLux) && !float.IsNaN(ns.CurrentAmbientLux))
                {
                    latestLux = ns.CurrentAmbientLux;
                    if (luxLabel is not null) luxLabel.Text = FormatLux(latestLux);
                }

                if ((flags & (SnapshotChangeFlags.State | SnapshotChangeFlags.Config)) != 0)
                    curveEditor?.UpdateLiveState(nc, latestLux);

                if ((flags & SnapshotChangeFlags.Config) == 0) return;

                suppressSync = true;
                try
                {
                    if (capSwitch.Tag is Action<bool> setCap) setCap(nc.BrightnessCapEnabled);
                    capAcCombo.IsEnabled = nc.BrightnessCapEnabled;
                    capBatCombo.IsEnabled = nc.BrightnessCapEnabled;
                    capExpander.SetExpanded(nc.BrightnessCapEnabled);
                    int acCapIdx = Array.IndexOf(capAcVals, nc.BrightnessCapAc);
                    int batCapIdx = Array.IndexOf(capBatVals, nc.BrightnessCapBattery);
                    if (acCapIdx < 0 || batCapIdx < 0) { rebuild(); return; }
                    if (capAcCombo.SelectedIndex != acCapIdx) capAcCombo.SelectedIndex = acCapIdx;
                    if (capBatCombo.SelectedIndex != batCapIdx) capBatCombo.SelectedIndex = batCapIdx;

                    if (rememberSwitch.Tag is Action<bool> setRem) setRem(nc.RememberBrightness);
                    rememberSwitch.IsEnabled = !nc.AutoBrightnessEnabled;

                    if (learnSwitch?.Tag is Action<bool> setLearn) setLearn(nc.AutoBrightnessLearning);
                    if (revertCombo is not null && revertValues is not null)
                    {
                        revertCombo.IsEnabled = !nc.AutoBrightnessLearning;
                        int revIdx = Math.Max(0, Array.IndexOf(revertValues, nc.AutoBrightnessRevertMode?.ToLowerInvariant()));
                        if (revertCombo.SelectedIndex != revIdx) revertCombo.SelectedIndex = revIdx;
                    }
                    if (medCombo is not null && medSecs is not null)
                    {
                        int medIdx = Array.IndexOf(medSecs, nc.AutoBrightnessMedianSec);
                        if (medIdx < 0) { rebuild(); return; }
                        if (medCombo.SelectedIndex != medIdx) medCombo.SelectedIndex = medIdx;
                    }

                    if (autoHzSwitch?.Tag is Action<bool> setAutoHz) setAutoHz(nc.AutoRefreshRateEnabled);
                    if (holdSwitch is not null)
                    {
                        holdSwitch.IsEnabled = nc.AutoRefreshRateEnabled;
                        if (holdSwitch.Tag is Action<bool> setHold) setHold(nc.HoldRefreshRate);
                    }
                    if (acHzCombo is not null && acHzVals is not null)
                    {
                        int idx = Array.IndexOf(acHzVals, nc.AcRefreshRateHz);
                        if (idx < 0) { rebuild(); return; }
                        if (acHzCombo.SelectedIndex != idx) acHzCombo.SelectedIndex = idx;
                    }
                    if (batHzCombo is not null && batHzVals is not null)
                    {
                        int idx = Array.IndexOf(batHzVals, nc.BatteryRefreshRateHz);
                        if (idx < 0) { rebuild(); return; }
                        if (batHzCombo.SelectedIndex != idx) batHzCombo.SelectedIndex = idx;
                    }
                    var chosen = nc.CycleRefreshRatesHz;
                    foreach (var (rate, cb) in cycleCheckboxes)
                    {
                        bool on = chosen.Length == 0 || chosen.Contains(rate);
                        if (cb.IsChecked != on) cb.IsChecked = on;
                    }

                    if (tsSwitch.Tag is Action<bool> setTs) setTs(nc.TouchscreenFeatureEnabled);
                    tsKeepSwitch.IsEnabled = nc.TouchscreenFeatureEnabled;
                    if (tsKeepSwitch.Tag is Action<bool> setTsKeep) setTsKeep(nc.TouchscreenKeepOff);
                    tsExpander.SetExpanded(nc.TouchscreenFeatureEnabled);
                }
                finally { suppressSync = false; }
            });
        }

        void OnDisplayUiPrefsChanged(UiPreferencesSnapshot nextPrefs)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            dq.TryEnqueue(() =>
            {
                if (Volatile.Read(ref disposed) != 0) return;
                var c = ctx.Store.Current.Capabilities;
                var ov = nextPrefs.CapabilityOverrides;
                var (nBriState, nBriOv) = c.ResolveFeature("ScreenBrightness", r => r.ScreenBrightness, ov);
                var (nAutoBriState, nAutoBriOv) = c.ResolveFeature("AutoBrightness", r => r.AutoBrightness, ov);
                var (nAlsState, nAlsOv) = c.ResolveFeature("AmbientLightSensor", r => r.AmbientLightSensor, ov);
                if (nBriState != briState || nBriOv != briOverridden
                    || (initHasAls && (nAutoBriState != initAutoBriState || nAutoBriOv != initAutoBriOverridden
                        || nAlsState != initAlsState || nAlsOv != initAlsOverridden)))
                    rebuild();
            });
        }

        ctx.Store.Changed += OnDisplayStoreChanged;
        ctx.UiPrefs.Changed += OnDisplayUiPrefsChanged;

        return new SettingsPageView(stack, new DisposableAction(() =>
        {
            Interlocked.Exchange(ref disposed, 1);
            luxSub?.Dispose();
            ctx.Store.Changed -= OnDisplayStoreChanged;
            ctx.UiPrefs.Changed -= OnDisplayUiPrefsChanged;
        }));

        static string FormatLux(float lux) =>
            float.IsNaN(lux) ? "—" : Loc.T("settings.bright.lux.val", Math.Round(lux));
    }

    private static (ComboBox Combo, Action<HardwareConfigSnapshot, bool> Sync) BuildProfileCombo(
        SettingsContext ctx, bool ac, bool enabled, Func<bool> isSuppressed)
    {
        var combo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth, IsEnabled = enabled };
        PerfMode[] modes = [];
        string lastModeKey = "";

        void Sync(HardwareConfigSnapshot cfg, bool isEnabled)
        {
            combo.IsEnabled = isEnabled;
            var cur = ac ? cfg.AcPerfMode : cfg.BatteryPerfMode;
            var hidden = ac ? cfg.HiddenModesAc : cfg.HiddenModesBattery;
            var visible = PerfModeInfo.AllModes.Where(m => !hidden.Contains(m)).ToHashSet();
            var nextModes = PerfModeInfo.AllModes.Where(m => m == cur || visible.Contains(m)).ToArray();
            string key = string.Join(",", nextModes);
            if (!string.Equals(key, lastModeKey, StringComparison.Ordinal))
            {
                lastModeKey = key;
                modes = nextModes;
                combo.Items.Clear();
                combo.Items.Add(Loc.T("settings.profile.nochange"));
                foreach (var m in modes) combo.Items.Add(Loc.T(PerfModeInfo.LocalizationKey(m) ?? "mode.auto"));
            }
            int idx = cur is PerfMode pm ? Array.FindIndex(modes, m => m == pm) + 1 : 0;
            if (combo.SelectedIndex != idx) combo.SelectedIndex = idx;
        }

        Sync(ctx.Store.Current.Config, enabled);
        combo.SelectionChanged += (_, _) =>
        {
            if (isSuppressed() || combo.SelectedIndex < 0 || combo.SelectedIndex > modes.Length) return;
            _ = ctx.Backend.ExecuteAsync(new SetProfileModeCommand(ac, combo.SelectedIndex == 0 ? null : modes[combo.SelectedIndex - 1]));
        };
        return (combo, Sync);
    }

    private static (ComboBox Combo, int[] Values) PercentCombo(int current, bool enabled, Action<int> apply, Func<bool> isSuppressed)
    {
        int[] presets = [.. Enumerable.Range(0, 15).Select(i => 100 - i * 5)];
        int[] caps = presets.Contains(current) ? presets : [current, .. presets];
        var combo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth, IsEnabled = enabled };
        foreach (int c in caps) combo.Items.Add($"{c}%");
        combo.SelectedIndex = Math.Max(0, Array.IndexOf(caps, current));
        combo.SelectionChanged += (_, _) =>
        {
            if (!isSuppressed() && combo.SelectedIndex >= 0) apply(caps[combo.SelectedIndex]);
        };
        return (combo, caps);
    }

    private static (ComboBox Combo, int[] Values) HzCombo(int current, int[] supported, Action<int> apply, Func<bool> isSuppressed)
    {
        int[] rates = supported.Contains(current) ? supported : [.. supported.Append(current).Order()];
        var combo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
        foreach (int r in rates) combo.Items.Add($"{r} {Loc.T("settings.hz.unit")}");
        combo.SelectedIndex = Math.Max(0, Array.IndexOf(rates, current));
        combo.SelectionChanged += (_, _) =>
        {
            if (!isSuppressed() && combo.SelectedIndex >= 0) apply(rates[combo.SelectedIndex]);
        };
        return (combo, rates);
    }
}

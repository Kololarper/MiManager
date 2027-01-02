using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MiManager.Config;
using MiManager.Contracts;
using MiManager.Extensions;
using MiManager.Localization;
using MiManager.Services;
using MiManager.SystemIntegration;
using MiManager.Ui;
using MiManager.WinUI.Controls;
using MiManager.WinUI.Helpers;
using MiManager.WinUI.Services;
using MiManager.Wmi;

namespace MiManager.WinUI.Views.Settings.Pages;

internal static class PerformancePage
{
    public static SettingsPageView Build(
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

        bool perfUsable = perfState != MiManager.SystemIntegration.FeatureSupportState.Unsupported || perfOverridden;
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
        if (perfOverridden || perfState != MiManager.SystemIntegration.FeatureSupportState.Supported)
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
            FluentRegularIcon.Owl));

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

}

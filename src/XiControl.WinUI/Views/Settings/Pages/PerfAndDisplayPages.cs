using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using XiControl.Config;
using XiControl.Contracts;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.SystemIntegration;
using XiControl.Ui;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;
using XiControl.Wmi;

namespace XiControl.WinUI.Views.Settings.Pages;

internal static class PerfAndDisplayPages
{
    public static UIElement BuildPerformance(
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

        // Mode visibility per power source
        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.perf.modes")));
        string activeSourceLabel = st.IsAcOnline ? Loc.T("settings.perf.modes.ac") : Loc.T("settings.perf.modes.battery");
        stack.Children.Add(Win11Ui.Caption($"{Loc.T("settings.perf.modes.note")}  (Currently: {activeSourceLabel})"));

        bool ac = editingAc ?? st.IsAcOnline;
        if (editingAc is null) setEditingAc(ac);
        stack.Children.Add(new SegmentedSwitchControl(
            Loc.T("settings.perf.modes.ac"),
            Loc.T("settings.perf.modes.battery"),
            ac,
            picked => { setEditingAc(picked); rebuild(); }));

        bool canHide = ac ? cfg.CanHideMoreModesAc : cfg.CanHideMoreModesBattery;
        var hidden = ac ? cfg.HiddenModesAc : cfg.HiddenModesBattery;
        foreach (var mode in PerfModeInfo.AllModes)
        {
            var m = mode;
            bool visible = !hidden.Contains(m);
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
            var sw = Win11Ui.Switch(visible, on =>
            {
                _ = Task.Run(async () =>
                {
                    await ctx.Backend.ExecuteAsync(new SetModeVisibilityCommand(m, on, ac)).ConfigureAwait(false);
                    stack.DispatcherQueue.TryEnqueue(() => rebuild());
                });
            }, isEnabled: !visible || canHide);
            var (perfState, perfOverridden) = caps.ResolveFeature("PerformanceModes", r => r.PerformanceModes, ctx.UiPrefs.Current.CapabilityOverrides);
            stack.Children.Add(Win11Ui.Card(
                Loc.T(PerfModeInfo.LocalizationKey(m) ?? "mode.auto"),
                Loc.T(descKey),
                Win11Ui.WithCapabilityIndicator(sw, perfState, "Performance mode control is not supported by this laptop's firmware.", perfOverridden),
                icon));
        }

        // Startup strategy
        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.startmode")));
        var curStrat = cfg.StartStrategy;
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
            rb.Checked += (_, _) =>
            {
                if (ctx.Store.Current.Config.StartStrategy != s)
                {
                    _ = Task.Run(async () =>
                    {
                        await ctx.Backend.ExecuteAsync(new SetStartStrategyCommand(s)).ConfigureAwait(false);
                        stack.DispatcherQueue.TryEnqueue(() => rebuild());
                    });
                }
            };
            var card = Win11Ui.Card(Loc.T(titleKey), Loc.T(descKey), rb);
            card.Tapped += (_, _) => rb.IsChecked = true;
            stack.Children.Add(card);
        }

        var profilesRb = new RadioButton
        {
            GroupName = "StartStrategy",
            IsChecked = curStrat == StartStrategy.Profiles,
            MinWidth = 0,
        };
        profilesRb.Checked += (_, _) =>
        {
            if (ctx.Store.Current.Config.StartStrategy != StartStrategy.Profiles)
            {
                _ = Task.Run(async () =>
                {
                    await ctx.Backend.ExecuteAsync(new SetStartStrategyCommand(StartStrategy.Profiles)).ConfigureAwait(false);
                    stack.DispatcherQueue.TryEnqueue(() => rebuild());
                });
            }
        };
        stack.Children.Add(Win11Ui.ExpanderCard(
            Loc.T("settings.start.profiles"),
            Loc.T("settings.start.profiles.desc"),
            profilesRb,
            [
                Win11Ui.ChildCard(Loc.T("settings.profile.ac"), Loc.T("settings.bright.curve.ac"), BuildProfileCombo(ctx, true, curStrat == StartStrategy.Profiles)),
                Win11Ui.ChildCard(Loc.T("settings.profile.battery"), Loc.T("settings.bright.curve.battery"), BuildProfileCombo(ctx, false, curStrat == StartStrategy.Profiles)),
            ],
            isExpanded: curStrat == StartStrategy.Profiles));

        // Windows Power Mode Sync (one-way) + Windows Energy Saver <-> Eco Mode sync (two-way)
        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.perf.winpower")));
        bool blocked = caps.PowerModeSyncBlockedByOemService;
        stack.Children.Add(Win11Ui.Card(
            $"{Loc.T("settings.perf.winpower.sync")} (one-way)",
            blocked
                ? Loc.T("settings.perf.winpower.blocked")
                : $"{Loc.T("settings.perf.winpower.sync.desc")}  Maps Eco/Quiet → Efficiency, Auto/Balance → Balanced, Turbo/Full → Performance.",
            Win11Ui.Switch(cfg.WindowsPowerModeSync, on => _ = ctx.Backend.ExecuteAsync(new SetWindowsPowerModeSyncCommand(on)), isEnabled: !blocked),
            FluentRegularIcon.Gauge));

        stack.Children.Add(Win11Ui.Card(
            $"{ForkLoc.T("ext.perf.energysaver")} (two-way)",
            $"{ForkLoc.T("ext.perf.energysaver.desc")}  Separate from Windows Power Mode above; controls the Energy Saver toggle (leaf icon).",
            Win11Ui.Switch(cfg.EnergySaverEcoSync, on => _ = ctx.Backend.ExecuteAsync(new SetEnergySaverEcoSyncCommand(on))),
            FluentRegularIcon.BatterySaver));
        stack.Children.Add(Win11Ui.Caption(
            "Note: On some Windows 11 builds, the Energy Saver threshold cannot automatically engage Energy Saver while plugged in (AC). Windows Power Mode sync above continues to apply Best power efficiency in Eco mode on AC."));

        if (blocked)
        {
            var openDrivers = new Button { Content = Loc.T("settings.perf.winpower.open") };
            openDrivers.Click += (_, _) => ctx.Navigator.OpenSettings("drivers");
            stack.Children.Add(Win11Ui.Note(Loc.T("settings.perf.winpower.blocked"), InfoBarSeverity.Warning, openDrivers));
        }

        // Thermal sensor (DPTF Temperature Domain — loaded async via backend)
        var thermalHost = new StackPanel { Spacing = 4 };
        stack.Children.Add(thermalHost);
        _ = Task.Run(async () =>
        {
            var domains = await ctx.Backend.GetThermalDomainsAsync().ConfigureAwait(false);
            int? selected = ctx.Store.Current.Config.TemperatureDomainIndex;
            int[] indexes = [.. domains.Where(d => d.IsPlausible).Select(d => d.Index)];
            if (selected is int sel && !indexes.Contains(sel)) indexes = [.. indexes, sel];
            if (indexes.Length == 0) return;

            thermalHost.DispatcherQueue.TryEnqueue(() =>
            {
                thermalHost.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.sec.thermal")));
                int?[] values = [null, .. indexes.Select(i => (int?)i)];
                var tempCombo = new ComboBox { MinWidth = 210 };
                foreach (var v in values) tempCombo.Items.Add(DomainLabel(v, domains));
                tempCombo.SelectedIndex = Math.Max(0, Array.IndexOf(values, selected));
                tempCombo.SelectionChanged += (_, _) =>
                {
                    if (tempCombo.SelectedIndex >= 0 && tempCombo.SelectedIndex < values.Length)
                        _ = ctx.Backend.ExecuteAsync(new SetTemperatureDomainCommand(values[tempCombo.SelectedIndex]));
                };
                thermalHost.Children.Add(Win11Ui.Card(Loc.T("settings.temp.sensor"), Loc.T("settings.temp.sensor.desc"), tempCombo, FluentRegularIcon.Temperature));
            });
        });

        return stack;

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
            Loc.T("settings.bright.cap.desc"),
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

        // Ambient Light Sensor Auto-Brightness
        if (caps.HasAmbientLightSensor)
        {
            var (autoBriState, autoBriOverridden) = caps.ResolveFeature("AutoBrightness", r => r.AutoBrightness, dispOverrides);
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.bright.auto"), Loc.T("settings.bright.auto.desc"),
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
                FluentRegularIcon.WeatherSunny));

            float latestLux = st.CurrentAmbientLux;
            var luxLabel = Win11Ui.ValueText(FormatLux(latestLux));
            var (alsState, alsOverridden) = caps.ResolveFeature("AmbientLightSensor", r => r.AmbientLightSensor, dispOverrides);
            stack.Children.Add(Win11Ui.Card(
                Loc.T("settings.bright.lux"),
                Loc.T("settings.bright.lux.desc"),
                Win11Ui.WithCapabilityIndicator(
                    luxLabel,
                    alsState,
                    "No ambient light sensor was detected on this laptop.",
                    alsOverridden)));

            CurveEditorControl? curveEditor = null;
            if (cfg.AutoBrightnessEnabled)
            {
                stack.Children.Add(Win11Ui.Card(Loc.T("settings.bright.learn"), Loc.T("settings.bright.learn.desc"),
                    Win11Ui.Switch(cfg.AutoBrightnessLearning, on =>
                    {
                        _ = Task.Run(async () =>
                        {
                            await ctx.Backend.ExecuteAsync(new SetAutoBrightnessOptionsCommand(Learning: on)).ConfigureAwait(false);
                            stack.DispatcherQueue.TryEnqueue(() => rebuild());
                        });
                    })));

                string?[] revertValues = [null, "battery", "off"];
                var revertCombo = new ComboBox { MinWidth = 176, IsEnabled = !cfg.AutoBrightnessLearning };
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
                stack.Children.Add(Win11Ui.Card(Loc.T("settings.bright.revert"), Loc.T("settings.bright.revert.desc"), revertCombo));

                int[] medPresets = [0, 5, 10, 20, 30, 60];
                int[] medSecs = medPresets.Contains(cfg.AutoBrightnessMedianSec) ? medPresets : [cfg.AutoBrightnessMedianSec, .. medPresets];
                var medCombo = new ComboBox { MinWidth = 140 };
                foreach (int s in medSecs)
                    medCombo.Items.Add(s == 0 ? Loc.T("settings.bright.median.off") : Loc.T("settings.bright.median.val", s));
                medCombo.SelectedIndex = Math.Max(0, Array.IndexOf(medSecs, cfg.AutoBrightnessMedianSec));
                medCombo.SelectionChanged += (_, _) =>
                {
                    if (medCombo.SelectedIndex >= 0)
                        _ = ctx.Backend.ExecuteAsync(new SetAutoBrightnessOptionsCommand(MedianSec: medSecs[medCombo.SelectedIndex]));
                };
                stack.Children.Add(Win11Ui.Card(Loc.T("settings.bright.median"), Loc.T("settings.bright.median.desc"), medCombo));

                stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.bright.curve.group")));
                bool editAc = displayEditingAc ?? st.IsAcOnline;
                if (displayEditingAc is null) setDisplayEditingAc(editAc);
                curveEditor = new CurveEditorControl(
                    cfg,
                    latestLux,
                    editAc,
                    (forAc, pts) => _ = ctx.Backend.ExecuteAsync(new SetBrightnessCurveCommand(forAc, [.. pts.Select(BrightnessCurvePointDto.From)])));
                stack.Children.Add(new SegmentedSwitchControl(
                    Loc.T("settings.bright.curve.ac"),
                    Loc.T("settings.bright.curve.battery"),
                    editAc,
                    picked => { setDisplayEditingAc(picked); curveEditor.SetSource(picked); }));
                stack.Children.Add(curveEditor);
                stack.Children.Add(Win11Ui.Caption(Loc.T("settings.bright.curve.edit")));

                var resetBtn = new Button { Content = Loc.T("settings.bright.curve.reset.btn") };
                resetBtn.Click += (_, _) => _ = ctx.Backend.ExecuteAsync(new ResetBrightnessCurveCommand());
                stack.Children.Add(Win11Ui.Card(Loc.T("settings.bright.curve.reset"), Loc.T("settings.bright.curve.reset.desc"), resetBtn, FluentRegularIcon.ArrowReset));
            }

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
            stack.Children.Add(Win11Ui.Note(Loc.T("settings.bright.adaptive"), InfoBarSeverity.Warning));

        stack.Children.Add(Win11Ui.Card(Loc.T("settings.profile.brightness"), Loc.T("settings.brightness.desc"),
            Win11Ui.Switch(cfg.RememberBrightness, on => _ = ctx.Backend.ExecuteAsync(new SetRememberBrightnessCommand(on)), isEnabled: !cfg.AutoBrightnessEnabled)));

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
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.hz.auto"), Loc.T("settings.hz.auto.desc"),
                Win11Ui.Switch(cfg.AutoRefreshRateEnabled, on =>
                {
                    _ = Task.Run(async () =>
                    {
                        await ctx.Backend.ExecuteAsync(new SetAutoRefreshRateCommand(on)).ConfigureAwait(false);
                        stack.DispatcherQueue.TryEnqueue(() => rebuild());
                    });
                }), FluentRegularIcon.DesktopSync));
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.hz.hold"), Loc.T("settings.hz.hold.desc"),
                Win11Ui.Switch(cfg.HoldRefreshRate, on => _ = ctx.Backend.ExecuteAsync(new SetHoldRefreshRateCommand(on)), isEnabled: cfg.AutoRefreshRateEnabled)));

            stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.hz.rates")));
            int[] supported = [.. caps.SupportedRefreshRatesHz];
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.hz.ac"), Loc.T("settings.hz.ac.desc"),
                HzCombo(cfg.AcRefreshRateHz, supported, hz => _ = ctx.Backend.ExecuteAsync(new SetRefreshRatesCommand(hz, ctx.Store.Current.Config.BatteryRefreshRateHz)))));
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.hz.battery"), Loc.T("settings.hz.battery.desc"),
                HzCombo(cfg.BatteryRefreshRateHz, supported, hz => _ = ctx.Backend.ExecuteAsync(new SetRefreshRatesCommand(ctx.Store.Current.Config.AcRefreshRateHz, hz)))));
            stack.Children.Add(Win11Ui.Caption(Loc.T("settings.hz.note")));

            if (supported.Length >= 3)
            {
                stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.hz.cycle")));
                stack.Children.Add(Win11Ui.Caption(Loc.T("settings.hz.cycle.note")));
                var chosen = cfg.CycleRefreshRatesHz;
                foreach (int hz in supported)
                {
                    int rate = hz;
                    bool on = chosen.Length == 0 || chosen.Contains(rate);
                    stack.Children.Add(Win11Ui.Card(
                        Loc.T("settings.hz.cycle.rate", rate),
                        Loc.T("settings.hz.cycle.rate.desc"),
                        Win11Ui.Switch(on, v => _ = ctx.Backend.ExecuteAsync(new SetCycleRefreshRateCommand(rate, v)))));
                }
            }
        }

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

        var combo = new ComboBox { MinWidth = 160, IsEnabled = enabled };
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
        var combo = new ComboBox { MinWidth = 128, IsEnabled = enabled };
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
        var combo = new ComboBox { MinWidth = 128 };
        foreach (int r in rates) combo.Items.Add($"{r} {Loc.T("settings.hz.unit")}");
        combo.SelectedIndex = Math.Max(0, Array.IndexOf(rates, current));
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex >= 0) apply(rates[combo.SelectedIndex]);
        };
        return combo;
    }
}

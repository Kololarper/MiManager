using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using XiControl.Contracts;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.SystemIntegration;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;

namespace XiControl.WinUI.Views.QuickPanel.SubPages;

/// <summary>
/// Registry-backed coordinator for all Quick Settings inline sub-pages:
/// Charge Limit, Travel Mode, Energy Saver, Refresh Rate, Keep Awake (Owl),
/// Touchpad, Quick Share Provider, Auto-Brightness, and Tray Live Metric.
/// All sub-pages share <see cref="QuickSubPageUi"/>, <see cref="QuickSubPageContext"/>,
/// and per-session async cancellation via <see cref="QuickSubPageSessionHost"/>.
/// </summary>
internal sealed class QuickPanelSubPages
{
    private readonly QuickSubPageRegistry _registry;
    private readonly QuickSubPageSessionHost _host;

    public string? ActiveId => _host.ActiveId;

    public QuickPanelSubPages(
        QuickPanelPalette palette,
        QuickPanelViewModel vm,
        DispatcherQueue dispatcher,
        Action<string> openSettingsRoute,
        Action hideAndLaunchQuickShare)
    {
        _registry = new QuickSubPageRegistry(
        [
            new ChargeLimitSubPage(),
            new TravelModeSubPage(),
            new EnergySaverSubPage(),
            new RefreshRateSubPage(),
            new OwlAwakeSubPage(),
            new TouchpadSubPage(),
            new QuickShareSubPage(),
            new AutoBrightnessSubPage(),
            new TrayMetricSubPage(),
        ]);
        _host = new QuickSubPageSessionHost(
            _registry,
            palette,
            vm,
            dispatcher,
            openSettingsRoute,
            hideAndLaunchQuickShare);
    }

    public string GetTitle(string subPageId, QuickPanelViewModel vm) =>
        _registry.Find(subPageId)?.GetTitle(vm) ?? "";

    public bool IsAvailable(string subPageId, QuickPanelViewModel vm) =>
        _registry.IsAvailable(subPageId, vm);

    public bool Build(string subPageId, StackPanel host) =>
        _host.Build(subPageId, host);

    public QuickSubPageSyncResult SyncActive(StackPanel host, bool forceRebuild = false) =>
        _host.SyncActive(host, forceRebuild);

    public void ClearActive(StackPanel? host = null) =>
        _host.DisposeActive(host);

    private sealed class ChargeLimitSubPage : IQuickSubPage
    {
        public string Id => QuickSettingsModules.SubPageChargeLimit;

        public string GetTitle(QuickPanelViewModel vm) => Loc.T("panel.charge");

        public bool IsAvailable(QuickPanelViewModel vm) => true;

        public string GetStructuralKey(QuickPanelViewModel vm)
        {
            var presets = vm.Snapshot.Capabilities.ChargeCarePresets;
            string presetKey = presets.Length > 0 ? string.Join(",", presets) : "40,50,60,70,80";
            return $"{Loc.Current}|{presetKey}";
        }

        public QuickSubPageView Build(QuickSubPageContext ctx)
        {
            var palette = ctx.Palette;
            var vm = ctx.ViewModel;
            var cfg = vm.Snapshot.Config;
            var caps = vm.Snapshot.Capabilities;

            var root = new StackPanel { Spacing = 10 };

            var (toggleCard, setToggleState) = QuickSubPageUi.ToggleRow(
                palette,
                ForkLoc.T("ext.battery.care.title"),
                cfg.ChargeCareEnabled,
                isEnabled: true,
                onUserToggled: _ => vm.ToggleChargeCare());
            root.Children.Add(toggleCard);

            var sliderHeader = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto },
                },
            };
            sliderHeader.Children.Add(QuickSubPageUi.SectionHeader(palette, ForkLoc.T("ext.qp.mod.carepicker")));
            var valueText = new TextBlock
            {
                Text = $"{cfg.CareLimitPercent}%",
                FontFamily = QuickSubPageUi.BodyFont,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = palette.Accent,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(valueText, 1);
            sliderHeader.Children.Add(valueText);

            var hintText = QuickSubPageUi.InfoCaption(palette, CareHintFor(cfg.CareLimitPercent));
            var (errorCard, showError, clearError) = QuickSubPageUi.ErrorBanner(palette);

            bool IsCareUsable(CapabilitiesSnapshot c)
            {
                var (state, overridden) = c.ResolveFeature("BatteryCare", r => r.BatteryCare, vm.Preferences.CapabilityOverrides);
                return state != FeatureSupportState.Unsupported || overridden;
            }

            var presets = caps.ChargeCarePresets.Length > 0 ? caps.ChargeCarePresets : [40, 50, 60, 70, 80];
            int commitSeq = 0;

            ChargeLimitSliderControl? slider = null;
            slider = new ChargeLimitSliderControl(
                presets,
                cfg.CareLimitPercent,
                cfg.ChargeCareEnabled && IsCareUsable(caps),
                () => palette.IsDark,
                onCommitted: target =>
                {
                    int reqSeq = Interlocked.Increment(ref commitSeq);
                    clearError();
                    valueText.Text = $"{target}%";
                    hintText.Text = CareHintFor(target);

                    _ = Task.Run(async () =>
                    {
                        var res = await vm.SetCareLimitWithResultAsync(target).ConfigureAwait(false);
                        int actual = vm.Snapshot.Config.CareLimitPercent;
                        if (!res.Succeeded || actual != target)
                        {
                            ctx.EnqueueIfCurrent(() =>
                            {
                                if (Volatile.Read(ref commitSeq) != reqSeq) return;
                                slider?.SetValue(actual, animate: true);
                                valueText.Text = $"{actual}%";
                                hintText.Text = CareHintFor(actual);
                                showError(string.Format(ForkLoc.T("ext.battery.care.rejected.body"), target, actual));
                            });
                        }
                    }, ctx.SessionToken);
                },
                onPreviewChanged: preview =>
                {
                    valueText.Text = $"{preview}%";
                    hintText.Text = CareHintFor(preview);
                },
                compact: true);

            var sliderStack = new StackPanel { Spacing = 6, Children = { sliderHeader, slider, hintText } };
            root.Children.Add(QuickSubPageUi.WrapCard(palette, sliderStack));
            root.Children.Add(errorCard);
            root.Children.Add(QuickSubPageUi.SettingsFooterButton(
                palette, ForkLoc.T("ext.qp.sub.openbattery"), "battery", ctx.OpenSettingsRoute));

            bool lastCareEnabled = cfg.ChargeCareEnabled;
            int lastCareLimit = cfg.CareLimitPercent;

            void UpdateInPlace()
            {
                var nc = vm.Snapshot.Config;
                var nCaps = vm.Snapshot.Capabilities;

                if (nc.ChargeCareEnabled != lastCareEnabled || nc.CareLimitPercent != lastCareLimit)
                {
                    lastCareEnabled = nc.ChargeCareEnabled;
                    lastCareLimit = nc.CareLimitPercent;
                    clearError();
                }

                setToggleState(nc.ChargeCareEnabled, true);
                slider.SetEnabled(nc.ChargeCareEnabled && IsCareUsable(nCaps));
                slider.SetValue(nc.CareLimitPercent, animate: true);
                slider.RefreshTheme();
                valueText.Text = $"{nc.CareLimitPercent}%";
                hintText.Text = CareHintFor(nc.CareLimitPercent);
            }

            return new QuickSubPageView(
                root,
                UpdateInPlace,
                new QuickSubPageUi.ActionDisposable(() => Interlocked.Increment(ref commitSeq)));
        }

        private static string CareHintFor(int pct) => pct switch
        {
            <= 50 => ForkLoc.T("ext.battery.care.hint.low"),
            <= 70 => ForkLoc.T("ext.battery.care.hint.mid"),
            _ => ForkLoc.T("ext.battery.care.hint.high"),
        };
    }

    private sealed class TravelModeSubPage : IQuickSubPage
    {
        public string Id => QuickSettingsModules.SubPageTravelMode;

        public string GetTitle(QuickPanelViewModel vm) => Loc.T("panel.travel");

        public bool IsAvailable(QuickPanelViewModel vm) =>
            vm.Snapshot.Config.ChargeCareEnabled;

        public string GetStructuralKey(QuickPanelViewModel vm)
        {
            var choices = vm.Snapshot.Config.AvailableTravelChoices;
            return $"{Loc.Current}|{string.Join(",", choices)}";
        }

        public QuickSubPageView Build(QuickSubPageContext ctx)
        {
            var palette = ctx.Palette;
            var vm = ctx.ViewModel;
            var cfg = vm.Snapshot.Config;
            int[] choices = cfg.AvailableTravelChoices.Length > 0 ? [.. cfg.AvailableTravelChoices] : [100];

            var root = new StackPanel { Spacing = 10 };

            var (toggleCard, setToggle) = QuickSubPageUi.ToggleRow(
                palette,
                ForkLoc.T("ext.battery.travel.title"),
                cfg.TravelModeEnabled,
                isEnabled: cfg.ChargeCareEnabled,
                onUserToggled: _ => vm.ToggleTravelMode());
            root.Children.Add(toggleCard);

            var (limitCard, updateLimits) = QuickSubPageUi.ChipGrid(
                palette,
                Loc.T("settings.travel.limit"),
                choices,
                p => $"{p}%",
                p => vm.Snapshot.Config.TravelLimitPercent == p,
                _ => vm.Snapshot.Config.ChargeCareEnabled,
                vm.SetTravelLimit);
            root.Children.Add(limitCard);

            var (soundCard, setSound) = QuickSubPageUi.ToggleRow(
                palette,
                Loc.T("settings.travel.sound"),
                cfg.TravelSound,
                isEnabled: true,
                onUserToggled: on => vm.SetTravelOptions(travelSound: on));
            root.Children.Add(soundCard);

            var (lockSoundCard, setLockSound) = QuickSubPageUi.ToggleRow(
                palette,
                Loc.T("settings.travel.lock.sound"),
                cfg.TravelLockSound,
                isEnabled: true,
                onUserToggled: on => vm.SetTravelOptions(travelLockSound: on));
            root.Children.Add(lockSoundCard);

            var (lockToastCard, setLockToast) = QuickSubPageUi.ToggleRow(
                palette,
                Loc.T("settings.travel.lock.toast"),
                cfg.TravelLockToast,
                isEnabled: true,
                onUserToggled: on => vm.SetTravelOptions(travelLockToast: on));
            root.Children.Add(lockToastCard);

            root.Children.Add(QuickSubPageUi.SettingsFooterButton(
                palette, ForkLoc.T("ext.qp.sub.openbattery"), "battery", ctx.OpenSettingsRoute));

            void UpdateInPlace()
            {
                var nc = vm.Snapshot.Config;
                setToggle(nc.TravelModeEnabled, nc.ChargeCareEnabled);
                updateLimits();
                setSound(nc.TravelSound, true);
                setLockSound(nc.TravelLockSound, true);
                setLockToast(nc.TravelLockToast, true);
            }

            return new QuickSubPageView(root, UpdateInPlace, new QuickSubPageUi.ActionDisposable(() => { }));
        }
    }

    private sealed class EnergySaverSubPage : IQuickSubPage
    {
        public string Id => QuickSettingsModules.SubPageEnergySaver;

        public string GetTitle(QuickPanelViewModel vm) => ForkLoc.T("ext.perf.energysaver.label");

        public bool IsAvailable(QuickPanelViewModel vm) => true;

        public string GetStructuralKey(QuickPanelViewModel vm) =>
            $"{Loc.Current}|{vm.Snapshot.Capabilities.PowerModeSyncBlockedByOemService}";

        public QuickSubPageView Build(QuickSubPageContext ctx)
        {
            var palette = ctx.Palette;
            var vm = ctx.ViewModel;
            var cfg = vm.Snapshot.Config;
            bool blocked = vm.Snapshot.Capabilities.PowerModeSyncBlockedByOemService;

            var root = new StackPanel { Spacing = 10 };

            var (esCard, setEs) = QuickSubPageUi.ToggleRow(
                palette,
                ForkLoc.T("ext.perf.energysaver.label"),
                vm.EnergySaverOn,
                isEnabled: true,
                onUserToggled: _ => vm.ToggleEnergySaver());
            root.Children.Add(esCard);

            var (ecoSyncCard, setEcoSync) = QuickSubPageUi.ToggleRow(
                palette,
                ForkLoc.T("ext.perf.energysaver"),
                cfg.EnergySaverEcoSync,
                isEnabled: true,
                onUserToggled: vm.SetEnergySaverEcoSync);
            root.Children.Add(ecoSyncCard);

            var (winPowerCard, setWinPower) = QuickSubPageUi.ToggleRow(
                palette,
                ForkLoc.T("ext.perf.winpower.title"),
                cfg.WindowsPowerModeSync,
                isEnabled: !blocked,
                onUserToggled: vm.SetWindowsPowerModeSync);
            root.Children.Add(winPowerCard);

            if (blocked)
                root.Children.Add(QuickSubPageUi.InfoCaption(palette, ForkLoc.T("ext.perf.winpower.blocked")));

            root.Children.Add(QuickSubPageUi.SettingsFooterButton(
                palette, Loc.T("settings.tab.perf"), "perf", ctx.OpenSettingsRoute));

            void UpdateInPlace()
            {
                var nc = vm.Snapshot.Config;
                bool blk = vm.Snapshot.Capabilities.PowerModeSyncBlockedByOemService;
                setEs(vm.EnergySaverOn, true);
                setEcoSync(nc.EnergySaverEcoSync, true);
                setWinPower(nc.WindowsPowerModeSync, !blk);
            }

            return new QuickSubPageView(root, UpdateInPlace, new QuickSubPageUi.ActionDisposable(() => { }));
        }
    }

    private sealed class RefreshRateSubPage : IQuickSubPage
    {
        public string Id => QuickSettingsModules.SubPageRefreshRate;

        public string GetTitle(QuickPanelViewModel vm) => ForkLoc.T("ext.qp.mod.hz");

        public bool IsAvailable(QuickPanelViewModel vm) =>
            vm.Snapshot.Config.RefreshRateFeatureEnabled;

        public string GetStructuralKey(QuickPanelViewModel vm)
        {
            var rates = vm.Snapshot.Capabilities.SupportedRefreshRatesHz;
            string rateKey = rates.Length > 0 ? string.Join(",", rates.Distinct().Order()) : "60,120";
            return $"{Loc.Current}|{rateKey}";
        }

        public QuickSubPageView Build(QuickSubPageContext ctx)
        {
            var palette = ctx.Palette;
            var vm = ctx.ViewModel;
            var cfg = vm.Snapshot.Config;
            var caps = vm.Snapshot.Capabilities;
            int[] rates = caps.SupportedRefreshRatesHz.Length > 0
                ? [.. caps.SupportedRefreshRatesHz.Distinct().Order()]
                : [60, 120];
            string hzUnit = Loc.T("settings.hz.unit");

            var root = new StackPanel { Spacing = 10 };

            var (toggleCard, setToggleState) = QuickSubPageUi.ToggleRow(
                palette,
                ForkLoc.T("ext.display.hz.auto"),
                cfg.AutoRefreshRateEnabled,
                isEnabled: cfg.RefreshRateFeatureEnabled,
                onUserToggled: _ => vm.ToggleAutoRefreshRate());
            root.Children.Add(toggleCard);

            var (holdCard, setHoldState) = QuickSubPageUi.ToggleRow(
                palette,
                Loc.T("settings.hz.hold"),
                cfg.HoldRefreshRate,
                isEnabled: cfg.RefreshRateFeatureEnabled && cfg.AutoRefreshRateEnabled,
                onUserToggled: _ => vm.ToggleHoldRefreshRate());
            root.Children.Add(holdCard);

            var (acCard, updateAc) = QuickSubPageUi.ChipGrid(
                palette,
                ForkLoc.T("ext.perf.col.ac"),
                rates,
                hz => $"{hz} {hzUnit}",
                hz => vm.Snapshot.Config.AcRefreshRateHz == hz,
                _ => vm.Snapshot.Config.RefreshRateFeatureEnabled,
                hz => vm.SetRefreshRates(hz, vm.Snapshot.Config.BatteryRefreshRateHz));
            root.Children.Add(acCard);

            var (batCard, updateBat) = QuickSubPageUi.ChipGrid(
                palette,
                ForkLoc.T("ext.perf.col.bat"),
                rates,
                hz => $"{hz} {hzUnit}",
                hz => vm.Snapshot.Config.BatteryRefreshRateHz == hz,
                _ => vm.Snapshot.Config.RefreshRateFeatureEnabled,
                hz => vm.SetRefreshRates(vm.Snapshot.Config.AcRefreshRateHz, hz));
            root.Children.Add(batCard);

            root.Children.Add(QuickSubPageUi.SettingsFooterButton(
                palette, ForkLoc.T("ext.qp.sub.opendisplay"), "display", ctx.OpenSettingsRoute));

            void UpdateInPlace()
            {
                var nc = vm.Snapshot.Config;
                setToggleState(nc.AutoRefreshRateEnabled, nc.RefreshRateFeatureEnabled);
                setHoldState(nc.HoldRefreshRate, nc.RefreshRateFeatureEnabled && nc.AutoRefreshRateEnabled);
                updateAc();
                updateBat();
            }

            return new QuickSubPageView(root, UpdateInPlace, new QuickSubPageUi.ActionDisposable(() => { }));
        }
    }

    private sealed class OwlAwakeSubPage : IQuickSubPage
    {
        private static readonly int?[] Presets = [null, 30, 60, 120];

        public string Id => QuickSettingsModules.SubPageOwlAwake;

        public string GetTitle(QuickPanelViewModel vm) => Loc.T("panel.awake");

        public bool IsAvailable(QuickPanelViewModel vm) =>
            vm.Snapshot.Config.OwlFeatureEnabled;

        public string GetStructuralKey(QuickPanelViewModel vm) => Loc.Current;

        public QuickSubPageView Build(QuickSubPageContext ctx)
        {
            var palette = ctx.Palette;
            var vm = ctx.ViewModel;
            var cfg = vm.Snapshot.Config;

            var root = new StackPanel { Spacing = 10 };

            var (toggleCard, setToggle) = QuickSubPageUi.ToggleRow(
                palette,
                Loc.T("panel.awake"),
                cfg.AwakeActive,
                isEnabled: cfg.OwlFeatureEnabled,
                onUserToggled: _ => vm.ToggleAwake());
            root.Children.Add(toggleCard);

            var remainingText = QuickSubPageUi.InfoCaption(palette, "");
            void SyncRemaining()
            {
                int? rem = vm.Snapshot.Config.AwakeActive ? vm.AwakeRemainingMinutes : null;
                remainingText.Text = rem is int m ? string.Format(ForkLoc.T("ext.qp.owl.remaining"), m) : "";
                remainingText.Visibility = rem.HasValue ? Visibility.Visible : Visibility.Collapsed;
            }

            string FormatPreset(int? m) => m switch
            {
                null => ForkLoc.T("ext.qp.owl.indef"),
                30 => "30 min",
                60 => "1 h",
                120 => "2 h",
                _ => $"{m} min",
            };

            var (timerCard, updateTimers) = QuickSubPageUi.ChipGrid(
                palette,
                ForkLoc.T("ext.qp.owl.timer"),
                Presets,
                FormatPreset,
                m => vm.Snapshot.Config.AwakeActive && vm.AwakeTimerMinutes == m,
                _ => vm.Snapshot.Config.OwlFeatureEnabled,
                vm.SetAwakeTimerMinutes);
            root.Children.Add(timerCard);
            root.Children.Add(remainingText);
            SyncRemaining();

            var tick = ctx.Dispatcher.CreateTimer();
            tick.Interval = TimeSpan.FromSeconds(15);
            tick.IsRepeating = true;
            tick.Tick += (_, _) =>
            {
                if (!ctx.IsSessionCurrent) return;
                SyncRemaining();
            };
            tick.Start();

            root.Children.Add(QuickSubPageUi.SettingsFooterButton(
                palette, Loc.T("settings.tab.perf"), "perf", ctx.OpenSettingsRoute));

            void UpdateInPlace()
            {
                var nc = vm.Snapshot.Config;
                setToggle(nc.AwakeActive, nc.OwlFeatureEnabled);
                updateTimers();
                SyncRemaining();
            }

            return new QuickSubPageView(root, UpdateInPlace, new QuickSubPageUi.ActionDisposable(() => tick.Stop()));
        }
    }

    private sealed class TouchpadSubPage : IQuickSubPage
    {
        public string Id => QuickSettingsModules.SubPageTouchpad;

        public string GetTitle(QuickPanelViewModel vm) => Loc.T("panel.touchpad");

        public bool IsAvailable(QuickPanelViewModel vm) => vm.TouchpadAvailable;

        public string GetStructuralKey(QuickPanelViewModel vm) =>
            $"{Loc.Current}|{vm.Snapshot.State.TouchpadHaptics is not null}";

        public QuickSubPageView Build(QuickSubPageContext ctx)
        {
            var palette = ctx.Palette;
            var vm = ctx.ViewModel;
            var cfg = vm.Snapshot.Config;
            var haptics = vm.Snapshot.State.TouchpadHaptics;

            var root = new StackPanel { Spacing = 10 };

            var (edgesCard, setEdges) = QuickSubPageUi.ToggleRow(
                palette,
                Loc.T("settings.touchpad.edges"),
                cfg.TouchpadEdgeSlidersEnabled,
                isEnabled: true,
                onUserToggled: vm.SetTouchpadEdgeSliders);
            root.Children.Add(edgesCard);

            var (pinchCard, setPinch) = QuickSubPageUi.ToggleRow(
                palette,
                ForkLoc.T("ext.tp.pinch"),
                cfg.FiveFingerPinchScreenshot,
                isEnabled: true,
                onUserToggled: on =>
                {
                    if (on != vm.Snapshot.Config.FiveFingerPinchScreenshot)
                        vm.ToggleFiveFingerPinch();
                });
            root.Children.Add(pinchCard);

            var (deadCard, setDead) = QuickSubPageUi.ToggleRow(
                palette,
                Loc.T("settings.touchpad.deadzone"),
                cfg.TouchpadDeadZoneEnabled,
                isEnabled: true,
                onUserToggled: on => vm.SetTouchpadDeadZone(enabled: on));
            root.Children.Add(deadCard);

            int[] mmPresets = [.. TouchpadContractPresets.DeadZonePresetsMm];
            string mmUnit = Loc.T("settings.touchpad.deadzone.unit");
            var (mmCard, updateMm) = QuickSubPageUi.ChipGrid(
                palette,
                Loc.T("settings.touchpad.deadzone.size"),
                mmPresets,
                mm => $"{mm} {mmUnit}",
                mm => TouchpadContractPresets.NormalizeDeadZoneMm(vm.Snapshot.Config.TouchpadDeadZoneMm) == mm,
                _ => vm.Snapshot.Config.TouchpadDeadZoneEnabled,
                mm => vm.SetTouchpadDeadZone(sizeMm: mm));
            root.Children.Add(mmCard);

            Action? updateVib = null;
            Action? updatePress = null;
            if (haptics is not null)
            {
                var vibLevels = Enum.GetValues<HapticsVibration>();
                var (vibCard, uVib) = QuickSubPageUi.ChipGrid(
                    palette,
                    Loc.T("settings.touchpad.vibration"),
                    vibLevels,
                    l => Loc.T($"settings.touchpad.vibration.{l.ToString().ToLowerInvariant()}"),
                    l => vm.Snapshot.State.TouchpadHaptics?.Vibration == l,
                    _ => true,
                    l => vm.SetTouchpadHaptics(vibration: l));
                updateVib = uVib;
                root.Children.Add(vibCard);

                int[] pressPresets = [.. TouchpadContractPresets.PressurePresets];
                var (pressCard, uPress) = QuickSubPageUi.ChipGrid(
                    palette,
                    Loc.T("settings.touchpad.pressure"),
                    pressPresets,
                    v => Loc.T($"settings.touchpad.pressure.{v}"),
                    v => vm.Snapshot.State.TouchpadHaptics?.Pressure == v,
                    _ => true,
                    v => vm.SetTouchpadHaptics(pressure: v));
                updatePress = uPress;
                root.Children.Add(pressCard);
            }

            root.Children.Add(QuickSubPageUi.SettingsFooterButton(
                palette, Loc.T("settings.tab.touchpad"), "touchpad", ctx.OpenSettingsRoute));

            void UpdateInPlace()
            {
                var nc = vm.Snapshot.Config;
                setEdges(nc.TouchpadEdgeSlidersEnabled, true);
                setPinch(nc.FiveFingerPinchScreenshot, true);
                setDead(nc.TouchpadDeadZoneEnabled, true);
                updateMm();
                updateVib?.Invoke();
                updatePress?.Invoke();
            }

            return new QuickSubPageView(root, UpdateInPlace, new QuickSubPageUi.ActionDisposable(() => { }));
        }
    }

    private sealed class QuickShareSubPage : IQuickSubPage
    {
        public string Id => QuickSettingsModules.SubPageQuickShare;

        public string GetTitle(QuickPanelViewModel vm) => ForkLoc.T("ext.qp.mod.quickshare");

        public bool IsAvailable(QuickPanelViewModel vm) =>
            vm.QuickShareResult?.HasBoth == true;

        public string GetStructuralKey(QuickPanelViewModel vm) => Loc.Current;

        public QuickSubPageView Build(QuickSubPageContext ctx)
        {
            var palette = ctx.Palette;
            var vm = ctx.ViewModel;
            var det = vm.QuickShareResult;
            bool isSamsung = string.Equals(vm.Preferences.QuickShareProvider, "samsung", StringComparison.OrdinalIgnoreCase);

            var root = new StackPanel { Spacing = 10 };
            root.Children.Add(QuickSubPageUi.InfoCaption(palette, ForkLoc.T("ext.qs.provider.desc")));

            Action<bool, string?>? updateGoogle = null;
            Action<bool, string?>? updateSamsung = null;

            string? FormatVer(string? ver) => string.IsNullOrWhiteSpace(ver) ? null : $"v{ver}";

            var (googleBtn, setGoogle) = QuickSubPageUi.RadioOptionRow(
                palette,
                ForkLoc.T("ext.qs.google"),
                FormatVer(det?.Google?.Version),
                selected: !isSamsung,
                onSelect: () => vm.SetQuickShareProvider("google"));
            updateGoogle = setGoogle;
            root.Children.Add(googleBtn);

            var (samsungBtn, setSamsung) = QuickSubPageUi.RadioOptionRow(
                palette,
                ForkLoc.T("ext.qs.samsung"),
                FormatVer(det?.Samsung?.Version),
                selected: isSamsung,
                onSelect: () => vm.SetQuickShareProvider("samsung"));
            updateSamsung = setSamsung;
            root.Children.Add(samsungBtn);

            root.Children.Add(QuickSubPageUi.ActionButton(
                palette,
                ForkLoc.T("ext.qp.sub.launch"),
                FluentRegularIcon.Share,
                ctx.HideAndLaunchQuickShare));

            root.Children.Add(QuickSubPageUi.SettingsFooterButton(
                palette, ForkLoc.T("ext.nav.personalization"), "personalization", ctx.OpenSettingsRoute));

            void UpdateInPlace()
            {
                var latest = vm.QuickShareResult;
                bool sam = string.Equals(vm.Preferences.QuickShareProvider, "samsung", StringComparison.OrdinalIgnoreCase);
                updateGoogle?.Invoke(!sam, FormatVer(latest?.Google?.Version));
                updateSamsung?.Invoke(sam, FormatVer(latest?.Samsung?.Version));
            }

            return new QuickSubPageView(root, UpdateInPlace, new QuickSubPageUi.ActionDisposable(() => { }));
        }
    }

    private sealed class AutoBrightnessSubPage : IQuickSubPage
    {
        private static readonly (string? Value, string LabelKey)[] RevertModes =
        [
            (null, "settings.bright.revert.always"),
            ("battery", "settings.bright.revert.battery"),
            ("off", "settings.bright.revert.off"),
        ];

        public string Id => QuickSettingsModules.SubPageAutoBrightness;

        public string GetTitle(QuickPanelViewModel vm) => ForkLoc.T("ext.qp.mod.autobright");

        public bool IsAvailable(QuickPanelViewModel vm) =>
            vm.Snapshot.Capabilities.HasAmbientLightSensor;

        public string GetStructuralKey(QuickPanelViewModel vm) => Loc.Current;

        public QuickSubPageView Build(QuickSubPageContext ctx)
        {
            var palette = ctx.Palette;
            var vm = ctx.ViewModel;
            var cfg = vm.Snapshot.Config;
            var st = vm.Snapshot.State;

            var root = new StackPanel { Spacing = 10 };

            var (autoCard, setAuto) = QuickSubPageUi.ToggleRow(
                palette,
                Loc.T("settings.bright.auto"),
                cfg.AutoBrightnessEnabled,
                isEnabled: true,
                onUserToggled: _ => vm.ToggleAutoBrightness());
            root.Children.Add(autoCard);

            static string FormatLux(float lux) =>
                float.IsNaN(lux) ? "—" : Loc.T("settings.bright.lux.val", Math.Round(lux));

            var luxRow = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto },
                },
            };
            luxRow.Children.Add(QuickSubPageUi.SectionHeader(palette, Loc.T("settings.bright.lux")));
            var luxText = new TextBlock
            {
                Text = FormatLux(st.CurrentAmbientLux),
                FontFamily = QuickSubPageUi.BodyFont,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = palette.PrimaryText,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(luxText, 1);
            luxRow.Children.Add(luxText);
            root.Children.Add(QuickSubPageUi.WrapCard(palette, luxRow));

            var (learnCard, setLearn) = QuickSubPageUi.ToggleRow(
                palette,
                Loc.T("settings.bright.learn"),
                cfg.AutoBrightnessLearning,
                isEnabled: cfg.AutoBrightnessEnabled,
                onUserToggled: vm.SetAutoBrightnessLearning);
            root.Children.Add(learnCard);

            var (revertCard, updateRevert) = QuickSubPageUi.ChipGrid(
                palette,
                Loc.T("settings.bright.revert"),
                RevertModes,
                m => Loc.T(m.LabelKey),
                m => string.Equals(vm.Snapshot.Config.AutoBrightnessRevertMode, m.Value, StringComparison.OrdinalIgnoreCase),
                _ => vm.Snapshot.Config.AutoBrightnessEnabled && !vm.Snapshot.Config.AutoBrightnessLearning,
                m => vm.SetAutoBrightnessRevertMode(m.Value));
            root.Children.Add(revertCard);

            var luxSub = vm.SubscribeAmbientLux("QuickPanelAutoBrightness", lux =>
                ctx.EnqueueIfCurrent(() => luxText.Text = FormatLux(lux)));

            root.Children.Add(QuickSubPageUi.SettingsFooterButton(
                palette, ForkLoc.T("ext.qp.sub.opendisplay"), "display", ctx.OpenSettingsRoute));

            void UpdateInPlace()
            {
                var nc = vm.Snapshot.Config;
                setAuto(nc.AutoBrightnessEnabled, true);
                setLearn(nc.AutoBrightnessLearning, nc.AutoBrightnessEnabled);
                updateRevert();
            }

            return new QuickSubPageView(root, UpdateInPlace, luxSub);
        }
    }

    private sealed class TrayMetricSubPage : IQuickSubPage
    {
        private static readonly int[] Periods = [1, 2, 5, 10];

        public string Id => QuickSettingsModules.SubPageTrayMetric;

        public string GetTitle(QuickPanelViewModel vm) => ForkLoc.T("ext.qp.mod.traymetric");

        public bool IsAvailable(QuickPanelViewModel vm) => true;

        public string GetStructuralKey(QuickPanelViewModel vm) =>
            $"{Loc.Current}|{vm.Snapshot.Capabilities.HasNpuTelemetry}";

        public QuickSubPageView Build(QuickSubPageContext ctx)
        {
            var palette = ctx.Palette;
            var vm = ctx.ViewModel;
            var cfg = vm.Snapshot.Config;
            bool hasNpu = vm.Snapshot.Capabilities.HasNpuTelemetry;
            string[] metrics = hasNpu
                ? ["power", "cpu", "gpu", "npu", "ram", "temp"]
                : ["power", "cpu", "gpu", "ram", "temp"];

            var root = new StackPanel { Spacing = 10 };

            var (toggleCard, setToggle) = QuickSubPageUi.ToggleRow(
                palette,
                Loc.T("settings.traymetric"),
                cfg.TrayMetricEnabled,
                isEnabled: true,
                onUserToggled: on => vm.SetTrayMetricPreferences(enabled: on));
            root.Children.Add(toggleCard);

            var (metricCard, updateMetric) = QuickSubPageUi.ChipGrid(
                palette,
                Loc.T("settings.traymetric.metric"),
                metrics,
                k => Loc.T("traymetric." + k),
                k => string.Equals(vm.Snapshot.Config.TrayMetricKind ?? "power", k, StringComparison.OrdinalIgnoreCase),
                _ => vm.Snapshot.Config.TrayMetricEnabled,
                k => vm.SetTrayMetricPreferences(kind: k));
            root.Children.Add(metricCard);

            var (periodCard, updatePeriod) = QuickSubPageUi.ChipGrid(
                palette,
                Loc.T("settings.traymetric.period"),
                Periods,
                p => Loc.T("settings.traymetric.sec", p),
                p => vm.Snapshot.Config.TrayMetricPeriodSec == p,
                _ => vm.Snapshot.Config.TrayMetricEnabled,
                p => vm.SetTrayMetricPreferences(periodSec: p));
            root.Children.Add(periodCard);

            root.Children.Add(QuickSubPageUi.SettingsFooterButton(
                palette, ForkLoc.T("ext.nav.personalization"), "personalization", ctx.OpenSettingsRoute));

            void UpdateInPlace()
            {
                var nc = vm.Snapshot.Config;
                setToggle(nc.TrayMetricEnabled, true);
                updateMetric();
                updatePeriod();
            }

            return new QuickSubPageView(root, UpdateInPlace, new QuickSubPageUi.ActionDisposable(() => { }));
        }
    }
}

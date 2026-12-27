using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using XiControl.Contracts;
using XiControl.Diagnostics;
using XiControl.Extensions;
using XiControl.Localization;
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

        var langs = caps.AvailableLanguages;
        string curCulture = cfg.Language;
        int curIdx = 0;
        for (int i = 0; i < langs.Length; i++)
            if (string.Equals(langs[i].Culture, curCulture, StringComparison.OrdinalIgnoreCase)) { curIdx = i; break; }

        var langCombo = new ComboBox { MinWidth = 176 };
        foreach (var l in langs) langCombo.Items.Add(l.Name);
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
        var appThemeCombo = new ComboBox { MinWidth = 176 };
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

        string?[] flyoutThemeValues = [null, "light", "system"];
        var flyoutThemeCombo = new ComboBox { MinWidth = 176 };
        flyoutThemeCombo.Items.Add(Loc.T("theme.dark"));
        flyoutThemeCombo.Items.Add(Loc.T("theme.light"));
        flyoutThemeCombo.Items.Add(Loc.T("theme.system"));
        flyoutThemeCombo.SelectedIndex = Math.Max(0, Array.IndexOf(flyoutThemeValues, cfg.FlyoutTheme));
        flyoutThemeCombo.SelectionChanged += (_, _) =>
        {
            if (flyoutThemeCombo.SelectedIndex >= 0)
                _ = ctx.Backend.ExecuteAsync(new SetFlyoutThemeCommand(flyoutThemeValues[flyoutThemeCombo.SelectedIndex]));
        };
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.flyout.theme"), Loc.T("settings.flyout.theme.desc"), flyoutThemeCombo, FluentRegularIcon.Color));

        var openQpBtn = new Button { Content = ForkLoc.T("ext.home.quickpanel") };
        openQpBtn.Click += (_, _) => ctx.Navigator.ToggleQuickPanel();
        stack.Children.Add(Win11Ui.Card(
            ForkLoc.T("ext.qp.edit"),
            ForkLoc.T("ext.home.rec.qpcustom.desc"),
            openQpBtn,
            FluentRegularIcon.PanelBottom));

        // Taskbar & Tray Metric Indicator
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.sec.taskbar")));

        string[] metricValues = caps.HasNpuTelemetry
            ? ["power", "cpu", "gpu", "npu", "ram", "temp"]
            : ["power", "cpu", "gpu", "ram", "temp"];
        var metricCombo = new ComboBox { MinWidth = 176, IsEnabled = cfg.TrayMetricEnabled };
        foreach (var v in metricValues) metricCombo.Items.Add(Loc.T("traymetric." + v));
        metricCombo.SelectedIndex = Math.Max(0, Array.IndexOf(metricValues, cfg.TrayMetricKind ?? "power"));
        metricCombo.SelectionChanged += (_, _) =>
        {
            if (metricCombo.SelectedIndex >= 0)
                _ = ctx.Backend.ExecuteAsync(new SetTrayMetricPreferencesCommand(Kind: metricValues[metricCombo.SelectedIndex]));
        };

        int[] periods = [1, 2, 5, 10];
        var periodCombo = new ComboBox { MinWidth = 176, IsEnabled = cfg.TrayMetricEnabled };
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
            Loc.T("settings.traymetric.desc"),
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

        bool disposed = false;
        var dq = stack.DispatcherQueue;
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
            });
        }
        ctx.Store.Changed += OnStoreChanged;

        var overrides = ctx.UiPrefs.Current.CapabilityOverrides;
        // Charge threshold
        var (careState, careOverridden) = caps.ResolveFeature("BatteryCare", r => r.BatteryCare, overrides);
        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.battery.care")));
        stack.Children.Add(Win11Ui.Card(
            Loc.T("settings.battery.care"),
            ForkLoc.T("ext.home.rec.care.desc"),
            Win11Ui.WithCapabilityIndicator(
                Win11Ui.Switch(cfg.ChargeCareEnabled, on =>
                {
                    if (on != ctx.Store.Current.Config.ChargeCareEnabled)
                    {
                        _ = Task.Run(async () =>
                        {
                            await ctx.Backend.ExecuteAsync(new SetChargeCareCommand(on)).ConfigureAwait(false);
                            wattLabel.DispatcherQueue.TryEnqueue(() => rebuild());
                        });
                    }
                }),
                careState,
                "Battery Care charge threshold is not supported by this laptop's firmware.",
                careOverridden),
            FluentRegularIcon.BatteryCheckmark));

        var presets = caps.ChargeCarePresets;
        int PresetIndex() => Math.Max(0, presets.IndexOf(ctx.Store.Current.Config.CareLimitPercent));
        bool reverting = false;
        var limitCombo = new ComboBox { MinWidth = 128 };
        foreach (int p2 in presets) limitCombo.Items.Add($"{p2}%");
        limitCombo.SelectedIndex = PresetIndex();
        limitCombo.SelectionChanged += (_, _) =>
        {
            if (reverting || limitCombo.SelectedIndex < 0) return;
            int target = presets[limitCombo.SelectedIndex];
            _ = Task.Run(async () =>
            {
                await ctx.Backend.ExecuteAsync(new SetCareLimitCommand(target)).ConfigureAwait(false);
                limitCombo.DispatcherQueue.TryEnqueue(() =>
                {
                    if (limitCombo.SelectedIndex != PresetIndex())
                    {
                        reverting = true;
                        limitCombo.SelectedIndex = PresetIndex();
                        reverting = false;
                    }
                    rebuild();
                });
            });
        };
        stack.Children.Add(Win11Ui.Card(
            Loc.T("settings.battery.care.limit"),
            Loc.T("settings.battery.care.limit.desc"),
            Win11Ui.WithCapabilityIndicator(limitCombo, careState, "Battery Care charge threshold is not supported by this laptop's firmware.", careOverridden),
            FluentRegularIcon.BatterySaver));

        string hintKey = cfg.CareLimitPercent switch
        {
            <= 50 => "settings.battery.care.hint.low",
            <= 70 => "settings.battery.care.hint.mid",
            _ => "settings.battery.care.hint.high",
        };
        stack.Children.Add(Win11Ui.Caption($"{Loc.T(hintKey)} {Loc.T("settings.battery.note")}"));

        // Software threshold fallback
        if (cfg.ChargeLimitUnsupported)
        {
            stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.battery.soft")));
            stack.Children.Add(Win11Ui.Note(Loc.T("settings.battery.soft.note"), InfoBarSeverity.Warning));
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.battery.soft.on"), Loc.T("settings.battery.soft.on.desc"),
                Win11Ui.Switch(cfg.SoftChargeAlert, on =>
                {
                    _ = Task.Run(async () =>
                    {
                        await ctx.Backend.ExecuteAsync(new SetSoftChargeOptionsCommand(Enabled: on)).ConfigureAwait(false);
                        wattLabel.DispatcherQueue.TryEnqueue(() => rebuild());
                    });
                }),
                FluentRegularIcon.BatteryWarning));

            int[] steps = [.. Enumerable.Range(0, 10).Select(i => 50 + i * 5)];
            var softCombo = new ComboBox { MinWidth = 128, IsEnabled = cfg.SoftChargeAlert };
            foreach (int s in steps) softCombo.Items.Add($"{s}%");
            softCombo.SelectedIndex = Math.Max(0, Array.IndexOf(steps, Math.Clamp(cfg.SoftChargeLimitPercent, 50, 95)));
            softCombo.SelectionChanged += (_, _) =>
            {
                if (softCombo.SelectedIndex >= 0)
                    _ = ctx.Backend.ExecuteAsync(new SetSoftChargeOptionsCommand(LimitPercent: steps[softCombo.SelectedIndex]));
            };
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.battery.soft.limit"), Loc.T("settings.battery.soft.limit.desc"), softCombo));
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.battery.soft.sound"), Loc.T("settings.battery.soft.sound.desc"),
                Win11Ui.Switch(cfg.SoftChargeAlertSound, on => _ = ctx.Backend.ExecuteAsync(new SetSoftChargeOptionsCommand(AlertSound: on)), cfg.SoftChargeAlert)));
        }

        // Travel Mode (neatly tucked inside a Windows 11 SettingsExpander!)
        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.battery.travel")));
        var trips = cfg.AvailableTravelChoices;
        int TripIndex() => Math.Max(0, trips.IndexOf(ctx.Store.Current.Config.TravelLimitPercent));
        bool tripReverting = false;
        var tripCombo = new ComboBox { MinWidth = 128, IsEnabled = trips.Length > 1 };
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

        stack.Children.Add(Win11Ui.ExpanderCard(
            Loc.T("settings.travel.limit"),
            Loc.T("settings.travel.limit.desc"),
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
        stack.Children.Add(Win11Ui.Caption(Loc.T("settings.travel.lock.note")));

        // Charger OSD
        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.charger")));
        var (wattsState, wattsOverridden) = caps.ResolveFeature("AdapterWatts", r => r.AdapterWatts, overrides);
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.charger.watts"), Loc.T("settings.charger.watts.desc"),
            Win11Ui.WithCapabilityIndicator(
                Win11Ui.Switch(cfg.ChargerWattsOsd, on => _ = ctx.Backend.ExecuteAsync(new SetChargerOsdOptionsCommand(ShowWattsOsd: on))),
                wattsState,
                "PD adapter wattage telemetry is not supported on this laptop.",
                wattsOverridden),
            FluentRegularIcon.PlugConnected));

        int[] thresholds = [0, 30, 45, 60, 90];
        var weakCombo = new ComboBox { MinWidth = 136 };
        foreach (int t in thresholds)
            weakCombo.Items.Add(t == 0 ? Loc.T("settings.act.none") : Loc.T("osd.charger.watts", t));
        weakCombo.SelectedIndex = Math.Max(0, Array.IndexOf(thresholds, cfg.WeakChargerWatts));
        weakCombo.SelectionChanged += (_, _) =>
        {
            if (weakCombo.SelectedIndex >= 0)
                _ = ctx.Backend.ExecuteAsync(new SetChargerOsdOptionsCommand(WeakChargerWatts: thresholds[weakCombo.SelectedIndex]));
        };
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.charger.weak"), Loc.T("settings.charger.weak.desc"), weakCombo, FluentRegularIcon.BatteryWarning));

        // Battery Health Report (loaded async off UI thread via backend)
        var healthHost = new StackPanel { Spacing = 4 };
        stack.Children.Add(healthHost);
        _ = Task.Run(async () =>
        {
            var bat = await ctx.Backend.GetBatteryHealthAsync().ConfigureAwait(false);
            if (bat.HealthPercent is null && bat.Cycles is null && bat.DesignWh <= 0) return;
            healthHost.DispatcherQueue.TryEnqueue(() =>
            {
                healthHost.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.battery.state")));
                if (bat.HealthPercent is int hp)
                {
                    var (healthState, healthOverridden) = caps.ResolveFeature("BatteryHealth", r => r.BatteryHealth, overrides);
                    healthHost.Children.Add(Win11Ui.Card(
                        Loc.T("settings.battery.health"),
                        Loc.T("settings.battery.health.desc"),
                        Win11Ui.WithCapabilityIndicator(
                            Win11Ui.ValueText($"{hp}%"),
                            healthState,
                            "Battery health (SOH) telemetry is not supported by this laptop's firmware.",
                            healthOverridden)));
                }
                if (bat.Cycles is int cy)
                    healthHost.Children.Add(Win11Ui.Card(Loc.T("settings.battery.cycles"), Loc.T("settings.battery.cycles.desc"), Win11Ui.ValueText($"{cy}")));
                if (bat.DesignWh > 0 && bat.FullWh > 0)
                {
                    healthHost.Children.Add(Win11Ui.Card(Loc.T("settings.battery.capacity"), Loc.T("settings.battery.capacity.desc"),
                        Win11Ui.ValueText(Loc.T("settings.battery.capacity.val", bat.FullWh, bat.DesignWh))));
                }
            });
        });

        var cleanup = new DisposableAction(() =>
        {
            disposed = true;
            ctx.Store.Changed -= OnStoreChanged;
        });
        return new SettingsPageView(stack, cleanup);
    }
}

using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using MiManager.Contracts;
using MiManager.Diagnostics;
using MiManager.Extensions;
using MiManager.Localization;
using MiManager.Services;
using MiManager.WinUI.Controls;
using MiManager.WinUI.Helpers;
using MiManager.WinUI.Services;

namespace MiManager.WinUI.Views.Settings.Pages;

internal static class BatteryPage
{
    public static SettingsPageView Build(Window ownerWindow, SettingsContext ctx, Action rebuild)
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
        SettingsExpanderControl? careExpander = null;
        ComboBox? tripCombo = null;
        SettingsExpanderControl? travelExpander = null;
        ToggleSwitch? travelSoundSwitch = null;
        ToggleSwitch? travelLockSoundSwitch = null;
        ToggleSwitch? travelLockToastSwitch = null;
        ToggleSwitch? chargerWattsSwitch = null;
        ComboBox? weakCombo = null;
        TextBox? soundBox = null;
        int[] weakThresholds = [0, 30, 45, 60, 90];
        bool initialSoftSection = cfg.ChargeLimitUnsupported;
        bool batteryHealthLoaded = false;
        int batteryHealthInFlight = 0;
        bool suppressBatSync = false;

        string CareHintFor(int pct) => ForkLoc.T(pct switch
        {
            <= 50 => "ext.battery.care.hint.low",
            <= 70 => "ext.battery.care.hint.mid",
            _ => "ext.battery.care.hint.high",
        });

        void LoadBatteryHealthIfNeeded()
        {
            if (Volatile.Read(ref disposed) || batteryHealthLoaded) return;
            if (Interlocked.Exchange(ref batteryHealthInFlight, 1) != 0) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    var bat = await ctx.Backend.GetBatteryHealthAsync().ConfigureAwait(false);
                    bool got = bat.HealthPercent.HasValue || bat.Cycles.HasValue || bat.DesignWh > 0;
                    if (got) batteryHealthLoaded = true;
                    healthHost.DispatcherQueue.TryEnqueue(() =>
                    {
                        if (Volatile.Read(ref disposed)) return;
                        healthHost.Children.Clear();
                        if (!got) return;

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
                            var (healthState, healthOverridden) = ctx.Store.Current.Capabilities.ResolveFeature("BatteryHealth", r => r.BatteryHealth, ctx.UiPrefs.Current.CapabilityOverrides);
                            if (healthOverridden || healthState != MiManager.SystemIntegration.FeatureSupportState.Supported)
                                ToolTipService.SetToolTip(statGrid, "Battery health (SOH) telemetry status is overridden or unconfirmed.");
                        }
                        healthHost.Children.Add(statGrid);
                    });
                }
                finally { Volatile.Write(ref batteryHealthInFlight, 0); }
            });
        }

        string lastTripsKey = string.Join(",", cfg.AvailableTravelChoices);
        void OnStoreChanged(BackendSnapshot next, SnapshotChangeFlags flags)
        {
            if (Volatile.Read(ref disposed)) return;
            if ((flags & (SnapshotChangeFlags.State | SnapshotChangeFlags.Config | SnapshotChangeFlags.Capabilities)) == 0) return;
            dq.TryEnqueue(() =>
            {
                if (Volatile.Read(ref disposed)) return;
                if (next.Config.ChargeLimitUnsupported != initialSoftSection)
                {
                    rebuild();
                    return;
                }

                suppressBatSync = true;
                try
                {
                    wattLabel.Text = FormatHeroValue(next.State);
                    battBar.Value = next.State.BatteryPercent ?? 0;
                    heroCard.SetDescription(FormatHeroSub(next.State, next.Config));
                    if (next.State.IsAcOnline != lastHeroOnline)
                    {
                        lastHeroOnline = next.State.IsAcOnline;
                        heroCard.SetCustomIcon(FluentIcons.CreateRegularIcon(
                            lastHeroOnline ? FluentRegularIcon.BatteryCharge : FluentRegularIcon.Battery8, 20));
                    }

                    var (liveCareState, liveCareOverridden) = next.Capabilities.ResolveFeature("BatteryCare", r => r.BatteryCare, ctx.UiPrefs.Current.CapabilityOverrides);
                    bool liveCareUsable = liveCareState != MiManager.SystemIntegration.FeatureSupportState.Unsupported || liveCareOverridden;
                    if (careSwitch?.Tag is Action<bool> setCare) setCare(next.Config.ChargeCareEnabled);
                    careExpander?.SetExpanded(next.Config.ChargeCareEnabled);
                    careSlider?.SetEnabled(next.Config.ChargeCareEnabled && liveCareUsable);
                    careSlider?.SetValue(next.Config.CareLimitPercent, animate: true);
                    if (careValueBadge is not null) careValueBadge.Text = $"{next.Config.CareLimitPercent}%";
                    if (careHintText is not null) careHintText.Text = $"{ForkLoc.T("ext.battery.care.limit.desc")} {CareHintFor(next.Config.CareLimitPercent)}";

                    if (tripCombo is not null)
                    {
                        var nextTrips = next.Config.AvailableTravelChoices;
                        string tripsKey = string.Join(",", nextTrips);
                        if (!string.Equals(tripsKey, lastTripsKey, StringComparison.Ordinal))
                        {
                            lastTripsKey = tripsKey;
                            tripCombo.Items.Clear();
                            foreach (int t in nextTrips) tripCombo.Items.Add($"{t}%");
                            tripCombo.IsEnabled = nextTrips.Length > 1;
                        }
                        int nextTripIdx = Math.Max(0, nextTrips.IndexOf(next.Config.TravelLimitPercent));
                        if (nextTrips.Length > 0 && tripCombo.SelectedIndex != nextTripIdx)
                            tripCombo.SelectedIndex = nextTripIdx;
                    }
                    if (travelExpander is not null)
                    {
                        travelExpander.SetDescription(next.Config.TravelModeEnabled
                            ? $"{ForkLoc.T("ext.battery.travel.active")} · {ForkLoc.T("ext.battery.travel.desc")}"
                            : ForkLoc.T("ext.battery.travel.desc"));
                        travelExpander.SetExpanded(next.Config.TravelModeEnabled);
                    }
                    if (travelSoundSwitch?.Tag is Action<bool> setTs) setTs(next.Config.TravelSound);
                    if (travelLockSoundSwitch?.Tag is Action<bool> setTls) setTls(next.Config.TravelLockSound);
                    if (travelLockToastSwitch?.Tag is Action<bool> setTlt) setTlt(next.Config.TravelLockToast);
                    if (soundBox is not null && soundBox.FocusState == FocusState.Unfocused && soundBox.Text != (next.Config.TravelSoundFile ?? ""))
                        soundBox.Text = next.Config.TravelSoundFile ?? "";
                    if (chargerWattsSwitch?.Tag is Action<bool> setCw) setCw(next.Config.ChargerWattsOsd);
                    if (weakCombo is not null)
                    {
                        int wIdx = Math.Max(0, Array.IndexOf(weakThresholds, next.Config.WeakChargerWatts));
                        if (weakCombo.SelectedIndex != wIdx) weakCombo.SelectedIndex = wIdx;
                    }

                    if (next.Revision > 0 && !batteryHealthLoaded)
                        LoadBatteryHealthIfNeeded();
                }
                finally { suppressBatSync = false; }
            });
        }
        ctx.Store.Changed += OnStoreChanged;

        var overrides = ctx.UiPrefs.Current.CapabilityOverrides;
        if (snap.Revision > 0)
            LoadBatteryHealthIfNeeded();

        // Battery Care (single SettingsExpander with full-width Fluent horizontal snapped slider)
        var (careState, careOverridden) = caps.ResolveFeature("BatteryCare", r => r.BatteryCare, overrides);
        bool careUsable = careState != MiManager.SystemIntegration.FeatureSupportState.Unsupported || careOverridden;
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
            Children = { sliderHeader, careSlider, careHintText },
        };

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
            [Win11Ui.InlineExpanderPanel(sliderPanel)],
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
        int TripIndex()
        {
            var cur = ctx.Store.Current.Config.AvailableTravelChoices;
            return Math.Max(0, cur.IndexOf(ctx.Store.Current.Config.TravelLimitPercent));
        }
        bool tripReverting = false;
        tripCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth, IsEnabled = trips.Length > 1 };
        foreach (int t in trips) tripCombo.Items.Add($"{t}%");
        tripCombo.SelectedIndex = TripIndex();
        tripCombo.SelectionChanged += (_, _) =>
        {
            if (suppressBatSync || tripReverting || tripCombo.SelectedIndex < 0) return;
            var liveTrips = ctx.Store.Current.Config.AvailableTravelChoices;
            if (tripCombo.SelectedIndex >= liveTrips.Length) return;
            int target = liveTrips[tripCombo.SelectedIndex];
            _ = Task.Run(async () =>
            {
                await ctx.Backend.ExecuteAsync(new SetTravelLimitCommand(target)).ConfigureAwait(false);
                tripCombo.DispatcherQueue.TryEnqueue(() =>
                {
                    if (Volatile.Read(ref disposed)) return;
                    if (tripCombo.SelectedIndex != TripIndex())
                    {
                        tripReverting = true;
                        tripCombo.SelectedIndex = TripIndex();
                        tripReverting = false;
                    }
                });
            });
        };

        soundBox = new TextBox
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

        travelSoundSwitch = Win11Ui.Switch(cfg.TravelSound, on => { if (!suppressBatSync) _ = ctx.Backend.ExecuteAsync(new SetTravelOptionsCommand(TravelSound: on)); });
        travelLockSoundSwitch = Win11Ui.Switch(cfg.TravelLockSound, on => { if (!suppressBatSync) _ = ctx.Backend.ExecuteAsync(new SetTravelOptionsCommand(TravelLockSound: on)); });
        travelLockToastSwitch = Win11Ui.Switch(cfg.TravelLockToast, on => { if (!suppressBatSync) _ = ctx.Backend.ExecuteAsync(new SetTravelOptionsCommand(TravelLockToast: on)); });

        string travelHeaderDesc = cfg.TravelModeEnabled
            ? $"{ForkLoc.T("ext.battery.travel.active")} · {ForkLoc.T("ext.battery.travel.desc")}"
            : ForkLoc.T("ext.battery.travel.desc");
        travelExpander = Win11Ui.ExpanderCard(
            Loc.T("settings.travel.limit"),
            travelHeaderDesc,
            tripCombo,
            [
                Win11Ui.ChildCard(Loc.T("settings.travel.sound"), Loc.T("settings.travel.sound.desc"), travelSoundSwitch),
                Win11Ui.ChildCard(Loc.T("settings.travel.file"), Loc.T("settings.travel.file.desc"), soundRow),
                Win11Ui.ChildCard(Loc.T("settings.travel.lock.sound"), Loc.T("settings.travel.lock.sound.desc"), travelLockSoundSwitch),
                Win11Ui.ChildCard(Loc.T("settings.travel.lock.toast"), Loc.T("settings.travel.lock.toast.desc"), travelLockToastSwitch),
            ],
            FluentRegularIcon.Airplane,
            isExpanded: cfg.TravelModeEnabled);
        stack.Children.Add(travelExpander);
        stack.Children.Add(Win11Ui.Caption(ForkLoc.T("ext.battery.travel.lock.note")));

        // Charger pop-ups
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.battery.charger.group")));
        var (wattsState, wattsOverridden) = caps.ResolveFeature("AdapterWatts", r => r.AdapterWatts, overrides);
        chargerWattsSwitch = Win11Ui.Switch(cfg.ChargerWattsOsd, on => { if (!suppressBatSync) _ = ctx.Backend.ExecuteAsync(new SetChargerOsdOptionsCommand(ShowWattsOsd: on)); });
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.charger.watts"), ForkLoc.T("ext.battery.charger.watts.desc"),
            Win11Ui.WithCapabilityIndicator(
                chargerWattsSwitch,
                wattsState,
                "PD adapter wattage telemetry is not supported on this laptop.",
                wattsOverridden),
            FluentRegularIcon.PlugConnected));

        weakCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
        foreach (int t in weakThresholds)
            weakCombo.Items.Add(t == 0 ? Loc.T("settings.act.none") : Loc.T("osd.charger.watts", t));
        weakCombo.SelectedIndex = Math.Max(0, Array.IndexOf(weakThresholds, cfg.WeakChargerWatts));
        weakCombo.SelectionChanged += (_, _) =>
        {
            if (!suppressBatSync && weakCombo.SelectedIndex >= 0)
                _ = ctx.Backend.ExecuteAsync(new SetChargerOsdOptionsCommand(WeakChargerWatts: weakThresholds[weakCombo.SelectedIndex]));
        };
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.charger.weak"), Loc.T("settings.charger.weak.desc"), weakCombo, FluentRegularIcon.BatteryWarning));

        var cleanup = new DisposableAction(() =>
        {
            disposed = true;
            ctx.Store.Changed -= OnStoreChanged;
        });
        return new SettingsPageView(stack, cleanup);
    }

}

using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using XiControl.Contracts;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.Services;
using XiControl.SystemIntegration;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;
using XiControl.Wmi;

namespace XiControl.WinUI.Views.Settings.Pages;

/// <summary>
/// Calm, OEM-style Mi Manager 0.11.0 Home page inspired by the Microsoft Surface App and Samsung Settings:
/// - Borderless hero directly over seamless Mica with device render (<see cref="DeviceModelCatalog"/>), model metadata, live battery line &amp; quick actions
/// - Optional single quiet recommendation banner (hidden when everything looks good)
/// - Focused primary hardware controls (Performance Mode, Battery Care, Auto Refresh Rate)
/// - Battery health summary, Drivers &amp; updates shortcut, and expandable Device Specifications.
/// </summary>
internal static class HomePage
{
    public static SettingsPageView Build(
        SettingsContext ctx,
        bool customizeMode,
        Action<bool> setCustomizeMode,
        Action<string> navigate,
        Action rebuild)
    {
        _ = customizeMode;
        _ = setCustomizeMode;

        int disposed = 0;
        var cleanupActions = new List<Action>();
        var stack = Win11Ui.CreatePageStack(ForkLoc.T("ext.nav.home"), showHeader: false);
        var dq = stack.DispatcherQueue;

        var snap = ctx.Store.Current;
        var cfg = snap.Config;
        var st = snap.State;
        var caps = snap.Capabilities;
        var device = DeviceModelCatalog.Resolve(caps.DeviceModelLine, caps.ProductCode);

        // 1. Borderless OEM Hero directly over Mica
        var heroGrid = new Grid
        {
            ColumnSpacing = 28,
            RowSpacing = 12,
            Margin = new Thickness(0, 6, 0, 14),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        FrameworkElement heroVisual;
        var heroImageHost = new ContentControl { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        void ApplyHeroVisual(ResolvedDeviceVisual dev)
        {
            if (!string.IsNullOrEmpty(dev.ImagePath))
            {
                heroImageHost.Content = new Image
                {
                    Source = new BitmapImage(new Uri(dev.ImagePath)),
                    Width = 232,
                    MaxHeight = 148,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
            }
            else
            {
                heroImageHost.Content = new Border
                {
                    Width = 104,
                    Height = 104,
                    CornerRadius = new CornerRadius(14),
                    Background = Win11Ui.TryGetThemeBrush("CardBackgroundFillColorDefaultBrush"),
                    BorderBrush = Win11Ui.TryGetThemeBrush("CardStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(1),
                    Child = FluentIcons.CreateRegularIcon(FluentRegularIcon.Laptop, 46),
                };
            }
        }
        ApplyHeroVisual(device);
        heroVisual = heroImageHost;
        heroGrid.Children.Add(heroVisual);

        var heroInfo = new StackPanel
        {
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var heroTitleText = new TextBlock
        {
            Text = device.DisplayName,
            FontSize = 28,
            FontWeight = FontWeights.SemiBold,
            Foreground = Win11Ui.TryGetThemeBrush("TextFillColorPrimaryBrush"),
            TextWrapping = TextWrapping.Wrap,
        };
        heroInfo.Children.Add(heroTitleText);

        var heroMetaText = new TextBlock
        {
            FontSize = 12.5,
            Foreground = Win11Ui.TryGetThemeBrush("TextFillColorSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Visibility = Visibility.Collapsed,
        };
        heroInfo.Children.Add(heroMetaText);

        var battIcon = new FontIcon
        {
            FontSize = 15,
            Foreground = Win11Ui.TryGetThemeBrush("TextFillColorPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var battText = new TextBlock
        {
            FontSize = 13,
            Foreground = Win11Ui.TryGetThemeBrush("TextFillColorPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        heroInfo.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 2, 0, 4),
            Children = { battIcon, battText },
        });

        var qsBtn = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    FluentIcons.CreateRegularIcon(FluentRegularIcon.PanelBottom, 15),
                    new TextBlock { Text = ForkLoc.T("ext.home.quickpanel"), FontSize = 13 },
                },
            },
            Style = Application.Current.Resources.TryGetValue("AccentButtonStyle", out var abs) && abs is Style accStyle ? accStyle : null,
            Padding = new Thickness(14, 6, 14, 6),
            CornerRadius = new CornerRadius(4),
        };
        qsBtn.Click += (_, _) => ctx.Navigator.ToggleQuickPanel();

        var monBtn = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    FluentIcons.CreateRegularIcon(FluentRegularIcon.Pulse, 15),
                    new TextBlock { Text = ForkLoc.T("ext.home.monitor"), FontSize = 13 },
                },
            },
            Padding = new Thickness(14, 6, 14, 6),
            CornerRadius = new CornerRadius(4),
        };
        monBtn.Click += (_, _) => ctx.Navigator.ToggleMonitor();

        heroInfo.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 4, 0, 0),
            Children = { qsBtn, monBtn },
        });

        Grid.SetColumn(heroInfo, 1);
        heroGrid.Children.Add(heroInfo);
        stack.Children.Add(heroGrid);

        // Responsive collapse for narrow window widths (< 640 DIP)
        void UpdateHeroLayout()
        {
            if (Volatile.Read(ref disposed) != 0) return;
            bool compact = stack.ActualWidth > 0 && stack.ActualWidth < 580;
            if (compact)
            {
                heroGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
                heroGrid.ColumnDefinitions[1].Width = new GridLength(0);
                if (heroGrid.RowDefinitions.Count < 2)
                {
                    heroGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    heroGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                }
                Grid.SetRow(heroVisual, 0); Grid.SetColumn(heroVisual, 0);
                Grid.SetRow(heroInfo, 1); Grid.SetColumn(heroInfo, 0);
                heroInfo.HorizontalAlignment = HorizontalAlignment.Center;
            }
            else
            {
                heroGrid.RowDefinitions.Clear();
                heroGrid.ColumnDefinitions[0].Width = GridLength.Auto;
                heroGrid.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
                Grid.SetRow(heroVisual, 0); Grid.SetColumn(heroVisual, 0);
                Grid.SetRow(heroInfo, 0); Grid.SetColumn(heroInfo, 1);
                heroInfo.HorizontalAlignment = HorizontalAlignment.Stretch;
            }
        }
        stack.SizeChanged += (_, _) => UpdateHeroLayout();

        // 2. Single quiet conditional recommendation (renders nothing when everything looks good)
        var recHost = new StackPanel { Spacing = 0 };
        stack.Children.Add(recHost);
        string? lastRecSignature = null;

        void PopulateRecommendation(BackendSnapshot cur)
        {
            var updState = ctx.Updates.GetMiManagerState();
            var upd = updState.Release;
            bool hasUpd = updState.Status == UpdateStatus.Available && upd is not null;
            bool miUnused = string.Equals(cur.Config.MiDoubleAction ?? "none", "none", StringComparison.OrdinalIgnoreCase)
                && string.Equals(cur.Config.MiHoldAction ?? "none", "none", StringComparison.OrdinalIgnoreCase);
            bool qpDefault = ctx.UiPrefs.Current.QuickPanelModules is not { Length: > 0 };

            var rctx = new RecommendationContext(
                ChargeCare: cur.Config.ChargeCareEnabled,
                CarePercent: cur.Config.CareLimitPercent,
                Online: cur.State.IsAcOnline,
                BrightnessPercent: cur.State.ScreenBrightnessPercent,
                BrightnessCapEnabled: cur.Config.BrightnessCapEnabled,
                EnergySaverEcoSync: cur.Config.EnergySaverEcoSync,
                CurrentMode: cur.State.ActivePerfMode,
                AutoStart: cur.State.IsAutoStartEnabled,
                TouchpadFeature: cur.Config.TouchpadFeatureEnabled,
                TouchpadEdgeSliders: cur.Config.TouchpadEdgeSlidersEnabled,
                MiButtonUnused: miUnused,
                QuickPanelDefault: qpDefault,
                UpdateTag: hasUpd ? upd!.Tag : null,
                UpdateUrl: hasUpd ? upd!.Url : null);

            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var recs = ctx.UiPrefs.EvaluateRecommendations(rctx, nowMs);
            string nextSig = recs.Count == 0
                ? ""
                : $"{recs[0].Id}|{recs[0].TitleKey}|{recs[0].DescKey}|{rctx.UpdateTag}";
            if (string.Equals(nextSig, lastRecSignature, StringComparison.Ordinal))
                return;
            lastRecSignature = nextSig;

            recHost.Children.Clear();
            if (recs.Count == 0) return;

            var rec = recs[0];
            string title = rec.ActionKind == "url" && rctx.UpdateTag is not null
                ? $"Mi Manager {rctx.UpdateTag}"
                : ForkLoc.T(rec.TitleKey);
            string desc = rec.ActionKind == "url" && rctx.UpdateTag is not null
                ? $"Update {rctx.UpdateTag} is available on GitHub Releases."
                : ForkLoc.T(rec.DescKey);

            Action runAction = rec.ActionKind switch
            {
                "enable_care" => () => { _ = ctx.Backend.ExecuteAsync(new ToggleChargeCareCommand()); },
                "open_quicksettings" => () => ctx.Navigator.ToggleQuickPanel(),
                "url" => () => { if (!string.IsNullOrEmpty(rec.Arg)) DesktopLaunchService.OpenUrl(rec.Arg); },
                _ => () => { if (!string.IsNullOrEmpty(rec.Arg)) navigate(rec.Arg); },
            };

            var weekItem = new MenuFlyoutItem { Text = ForkLoc.T("ext.home.rec.dismiss.week"), Icon = FluentIcons.CreateRegularIcon(FluentRegularIcon.Clock, 16) };
            weekItem.Click += (_, _) => { ctx.UiPrefs.DismissRecommendationForOneWeek(rec.Id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); rebuild(); };
            var foreverItem = new MenuFlyoutItem { Text = ForkLoc.T("ext.home.rec.dismiss.forever"), Icon = FluentIcons.CreateRegularIcon(FluentRegularIcon.Dismiss, 16) };
            foreverItem.Click += (_, _) => { ctx.UiPrefs.DismissRecommendationPermanently(rec.Id); rebuild(); };

            var moreBtn = new Button
            {
                Width = 30,
                Height = 30,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(4),
                Content = FluentIcons.CreateRegularIcon(FluentRegularIcon.MoreHorizontal, 16),
                Flyout = new MenuFlyout { Items = { weekItem, foreverItem } },
            };
            ToolTipService.SetToolTip(moreBtn, ForkLoc.T("ext.home.rec.more"));

            var infoBar = new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = rec.Id == "thermal_battery" ? InfoBarSeverity.Warning : InfoBarSeverity.Informational,
                Title = title,
                Message = desc,
                ActionButton = CreateActionBtn(
                    rec.ActionKind == "enable_care" ? ForkLoc.T("ext.battery.care.title")
                    : rec.ActionKind == "open_quicksettings" ? ForkLoc.T("ext.home.quickpanel")
                    : ForkLoc.T("ext.qp.sub.launch"),
                    runAction,
                    primary: true),
            };
            var recRow = new Grid
            {
                ColumnSpacing = 6,
                Margin = new Thickness(0, 0, 0, 6),
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto },
                },
            };
            recRow.Children.Add(infoBar);
            moreBtn.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(moreBtn, 1);
            recRow.Children.Add(moreBtn);
            recHost.Children.Add(recRow);
        }

        // 3. Primary OEM Controls
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.home.power")));

        var modeButtons = new List<(PerfMode Mode, Button Btn)>();
        var modesRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        string? lastModesKey = null;

        void RebuildModeButtons(BackendSnapshot s)
        {
            string key = string.Join(",", s.State.VisiblePerfModes.Select(m => (int)m));
            if (string.Equals(key, lastModesKey, StringComparison.Ordinal))
                return;
            lastModesKey = key;
            modeButtons.Clear();
            modesRow.Children.Clear();
            foreach (var mode in s.State.VisiblePerfModes)
            {
                var m = mode;
                string lbl = Loc.T(PerfModeInfo.LocalizationKey(m) ?? "mode.auto");
                var btn = new Button
                {
                    Content = lbl,
                    Padding = new Thickness(12, 5, 12, 5),
                    CornerRadius = new CornerRadius(4),
                    FontSize = 12.5,
                };
                btn.Click += (_, _) =>
                {
                    SyncModeButtons(modeButtons, m, ctx.UiPrefs.Current.AppTheme);
                    _ = ctx.Backend.ExecuteAsync(new SetPerfModeCommand(m));
                };
                AutomationProperties.SetName(btn, lbl);
                modeButtons.Add((m, btn));
                modesRow.Children.Add(btn);
            }
        }
        RebuildModeButtons(snap);
        var perfCard = Win11Ui.Card(ForkLoc.T("ext.home.mode"), null, modesRow, FluentRegularIcon.Gauge);
        stack.Children.Add(perfCard);

        var careLimitBtn = new Button
        {
            Content = $"{cfg.CareLimitPercent}%",
            Padding = new Thickness(10, 4, 10, 4),
            CornerRadius = new CornerRadius(4),
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        careLimitBtn.Click += (_, _) => navigate("battery");
        var careSwitch = Win11Ui.Switch(cfg.ChargeCareEnabled, on => { _ = ctx.Backend.ExecuteAsync(new SetChargeCareCommand(on)); });
        var careRight = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { careLimitBtn, careSwitch },
        };
        var careCard = Win11Ui.Card(
            ForkLoc.T("ext.battery.care.title"),
            ForkLoc.T("ext.battery.care.desc"),
            careRight,
            FluentRegularIcon.BatteryCheckmark);
        stack.Children.Add(careCard);

        var hzSwitch = Win11Ui.Switch(cfg.AutoRefreshRateEnabled, on => { _ = ctx.Backend.ExecuteAsync(new SetAutoRefreshRateCommand(on)); });
        var hzCard = Win11Ui.Card(
            ForkLoc.T("ext.display.hz.auto"),
            $"{cfg.AcRefreshRateHz} / {cfg.BatteryRefreshRateHz} Hz",
            hzSwitch,
            FluentRegularIcon.DesktopPulse);
        hzCard.Visibility = cfg.RefreshRateFeatureEnabled ? Visibility.Visible : Visibility.Collapsed;
        stack.Children.Add(hzCard);

        // 4. Device Status & Shortcuts
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.home.system")));

        var healthCard = Win11Ui.NavCard(
            Loc.T("settings.battery.health"),
            ForkLoc.T("ext.battery.health.loading"),
            FluentRegularIcon.BatteryCharge,
            () => navigate("battery"));
        stack.Children.Add(healthCard);

        string FormatDriversDesc()
        {
            var u = ctx.Updates.GetMiManagerState();
            return u.Status == UpdateStatus.Available && u.Release is { } rel
                ? $"Mi Manager {rel.Tag} available"
                : ForkLoc.T("ext.nav.system.sub");
        }
        var driversCard = Win11Ui.NavCard(
            ForkLoc.T("ext.nav.system"),
            FormatDriversDesc(),
            FluentRegularIcon.ArrowSync,
            () => navigate("drivers"));
        stack.Children.Add(driversCard);

        // Expandable Device Specifications (backed by CapabilitiesSnapshot — zero UI-thread WMI!)
        var specItemsHost = new List<UIElement>();
        var specsModelVal = Win11Ui.ValueText(caps.DeviceModelLine ?? device.DisplayName, selectable: true);
        var specsBoardVal = Win11Ui.ValueText(caps.ProductCode ?? "—", selectable: true);
        var specsBoardCard = Win11Ui.ChildCard("Board", null, specsBoardVal);
        specsBoardCard.Visibility = string.IsNullOrWhiteSpace(caps.ProductCode) ? Visibility.Collapsed : Visibility.Visible;
        var specsBiosVal = Win11Ui.ValueText(caps.BiosVersionLine ?? "—", selectable: true);
        var specsBiosCard = Win11Ui.ChildCard(Loc.T("settings.about.bios"), null, specsBiosVal);
        specsBiosCard.Visibility = string.IsNullOrWhiteSpace(caps.BiosVersionLine) ? Visibility.Collapsed : Visibility.Visible;

        bool serialRevealed = false;
        string? curSerialFull = caps.SerialFull;
        string? curSerialMasked = caps.SerialMasked;
        var serialTxt = Win11Ui.ValueText(curSerialMasked ?? "••••", selectable: true);
        var revealBtn = new Button { Content = Loc.T("settings.about.serial.show"), Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(4), FontSize = 12 };
        revealBtn.Click += (_, _) =>
        {
            serialRevealed = !serialRevealed;
            serialTxt.Text = serialRevealed ? (curSerialFull ?? "—") : (curSerialMasked ?? "••••");
            revealBtn.Content = serialRevealed ? ForkLoc.T("ext.about.serial.hide") : Loc.T("settings.about.serial.show");
        };
        var copyBtn = new Button { Content = ForkLoc.T("ext.about.serial.copy"), Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(4), FontSize = 12 };
        copyBtn.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(curSerialFull)) return;
            var pkg = new DataPackage();
            pkg.SetText(curSerialFull);
            Clipboard.SetContent(pkg);
        };
        var specsSerialCard = Win11Ui.ChildCard(
            Loc.T("settings.about.serial"),
            null,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { serialTxt, revealBtn, copyBtn } });
        specsSerialCard.Visibility = string.IsNullOrWhiteSpace(curSerialFull) ? Visibility.Collapsed : Visibility.Visible;

        specItemsHost.Add(Win11Ui.ChildCard(Loc.T("settings.about.model"), null, specsModelVal));
        specItemsHost.Add(specsBoardCard);
        specItemsHost.Add(specsBiosCard);
        specItemsHost.Add(specsSerialCard);

        var specsExpander = Win11Ui.ExpanderCard(
            ForkLoc.T("ext.sec.devicespecs"),
            device.DisplayName,
            headerRight: null,
            specItemsHost,
            FluentRegularIcon.Info,
            isExpanded: false);
        stack.Children.Add(specsExpander);

        string? lastDeviceKey = $"{caps.DeviceModelLine}|{caps.ProductCode}|{caps.RawBiosVersion}|{caps.SerialFull}";

        void SyncCapabilities(CapabilitiesSnapshot curCaps)
        {
            string key = $"{curCaps.DeviceModelLine}|{curCaps.ProductCode}|{curCaps.RawBiosVersion}|{curCaps.SerialFull}";
            var resolved = DeviceModelCatalog.Resolve(curCaps.DeviceModelLine, curCaps.ProductCode);
            if (!string.Equals(key, lastDeviceKey, StringComparison.Ordinal))
            {
                lastDeviceKey = key;
                ApplyHeroVisual(resolved);
                heroTitleText.Text = resolved.DisplayName;
                specsModelVal.Text = curCaps.DeviceModelLine ?? resolved.DisplayName;
                specsExpander.SetDescription(resolved.DisplayName);
            }

            var metaParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(curCaps.ProductCode)) metaParts.Add(curCaps.ProductCode);
            if (!string.IsNullOrWhiteSpace(curCaps.RawBiosVersion)) metaParts.Add($"BIOS {curCaps.RawBiosVersion}");
            if (metaParts.Count > 0)
            {
                heroMetaText.Text = string.Join(" · ", metaParts);
                heroMetaText.Visibility = Visibility.Visible;
            }
            else
            {
                heroMetaText.Visibility = Visibility.Collapsed;
            }

            specsBoardVal.Text = curCaps.ProductCode ?? "—";
            specsBoardCard.Visibility = string.IsNullOrWhiteSpace(curCaps.ProductCode) ? Visibility.Collapsed : Visibility.Visible;
            specsBiosVal.Text = curCaps.BiosVersionLine ?? "—";
            specsBiosCard.Visibility = string.IsNullOrWhiteSpace(curCaps.BiosVersionLine) ? Visibility.Collapsed : Visibility.Visible;

            curSerialFull = curCaps.SerialFull;
            curSerialMasked = curCaps.SerialMasked;
            serialTxt.Text = serialRevealed ? (curSerialFull ?? "—") : (curSerialMasked ?? "••••");
            specsSerialCard.Visibility = string.IsNullOrWhiteSpace(curSerialFull) ? Visibility.Collapsed : Visibility.Visible;
        }
        SyncCapabilities(caps);

        // Live sync helpers
        bool batteryHealthLoaded = false;
        int batteryHealthInFlight = 0;
        void LoadBatteryHealthIfNeeded(bool force = false)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            if (!force && batteryHealthLoaded) return;
            if (Interlocked.Exchange(ref batteryHealthInFlight, 1) != 0) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    var bat = await ctx.Backend.GetBatteryHealthAsync().ConfigureAwait(false);
                    bool gotData = bat.HealthPercent.HasValue || bat.Cycles.HasValue || bat.DesignWh > 0 || bat.FullWh > 0;
                    if (gotData)
                        batteryHealthLoaded = true;
                    dq.TryEnqueue(() =>
                    {
                        if (Volatile.Read(ref disposed) != 0) return;
                        var parts = new List<string>();
                        if (bat.HealthPercent is int hp) parts.Add($"{hp}%");
                        if (bat.Cycles is int cy) parts.Add($"{cy} {Loc.T("settings.battery.cycles").ToLowerInvariant()}");
                        if (bat.DesignWh > 0 && bat.FullWh > 0) parts.Add(Loc.T("settings.battery.capacity.val", bat.FullWh, bat.DesignWh));
                        healthCard.SetDescription(parts.Count > 0 ? string.Join(" · ", parts) : "—");
                    });
                }
                catch { /* non-fatal */ }
                finally { Volatile.Write(ref batteryHealthInFlight, 0); }
            });
        }

        void SyncFromSnapshot(BackendSnapshot s)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            var c = s.Config;
            var state = s.State;

            battIcon.Glyph = state.IsAcOnline ? "\uEA93" : "\uE83F";
            string pctStr = state.BatteryPercent is int pct ? $"{pct}%" : "—";
            battText.Text = state.IsAcOnline
                ? (state.AdapterWatts > 0 ? $"{pctStr} · {Loc.T("osd.charger.watts", state.AdapterWatts)}" : $"{pctStr} · {Loc.T("osd.charging")}")
                : pctStr;

            RebuildModeButtons(s);
            SyncModeButtons(modeButtons, state.ActivePerfMode, ctx.UiPrefs.Current.AppTheme);

            if (careSwitch.IsOn != c.ChargeCareEnabled && careSwitch.Tag is Action<bool> setCare)
                setCare(c.ChargeCareEnabled);
            careLimitBtn.Content = $"{c.CareLimitPercent}%";

            hzCard.Visibility = c.RefreshRateFeatureEnabled ? Visibility.Visible : Visibility.Collapsed;
            if (hzSwitch.IsOn != c.AutoRefreshRateEnabled && hzSwitch.Tag is Action<bool> setHz)
                setHz(c.AutoRefreshRateEnabled);
            hzCard.SetDescription($"{c.AcRefreshRateHz} / {c.BatteryRefreshRateHz} Hz");
        }

        SyncFromSnapshot(snap);
        PopulateRecommendation(snap);

        void OnStoreChanged(BackendSnapshot next, SnapshotChangeFlags flags)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            if ((flags & (SnapshotChangeFlags.State | SnapshotChangeFlags.Config | SnapshotChangeFlags.Capabilities)) == 0) return;
            dq.TryEnqueue(() =>
            {
                if (Volatile.Read(ref disposed) != 0) return;
                if ((flags & SnapshotChangeFlags.Capabilities) != 0)
                    SyncCapabilities(next.Capabilities);
                SyncFromSnapshot(next);
                PopulateRecommendation(next);
                if (next.Revision > 0 && !batteryHealthLoaded)
                    LoadBatteryHealthIfNeeded();
            });
        }

        void OnUiPrefsChanged(UiPreferencesSnapshot _) => dq.TryEnqueue(() =>
        {
            if (Volatile.Read(ref disposed) != 0) return;
            PopulateRecommendation(ctx.Store.Current);
        });

        void OnUpdateFound(ReleaseInfo _) => dq.TryEnqueue(() =>
        {
            if (Volatile.Read(ref disposed) != 0) return;
            driversCard.SetDescription(FormatDriversDesc());
            PopulateRecommendation(ctx.Store.Current);
        });

        void OnThemeChanged() => dq.TryEnqueue(() =>
        {
            if (Volatile.Read(ref disposed) != 0) return;
            SyncModeButtons(modeButtons, ctx.Store.Current.State.ActivePerfMode, ctx.UiPrefs.Current.AppTheme);
        });

        ctx.Store.Changed += OnStoreChanged;
        ctx.UiPrefs.Changed += OnUiPrefsChanged;
        ctx.Updates.MiManagerUpdateFound += OnUpdateFound;
        ThemeService.AppThemeChanged += OnThemeChanged;
        cleanupActions.Add(() => ctx.Store.Changed -= OnStoreChanged);
        cleanupActions.Add(() => ctx.UiPrefs.Changed -= OnUiPrefsChanged);
        cleanupActions.Add(() => ctx.Updates.MiManagerUpdateFound -= OnUpdateFound);
        cleanupActions.Add(() => ThemeService.AppThemeChanged -= OnThemeChanged);

        // Initial async battery health summary (retried automatically when snapshot connects)
        if (snap.Revision > 0)
            LoadBatteryHealthIfNeeded();

        return new SettingsPageView(stack, new ActionDisposable(() =>
        {
            Interlocked.Exchange(ref disposed, 1);
            foreach (var a in cleanupActions)
                a();
        }));
    }

    private static void SyncModeButtons(List<(PerfMode Mode, Button Btn)> buttons, PerfMode? activeMode, string? appTheme)
    {
        var accent = ThemeService.GetWindowsAccentColor(ThemeService.ResolveAppIsDark(appTheme));
        bool darkOnAccent = (0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B) > 145;
        var accentBg = new SolidColorBrush(accent);
        var accentFg = new SolidColorBrush(darkOnAccent ? Colors.Black : Colors.White);
        var normalBg = Win11Ui.TryGetThemeBrush("ControlFillColorDefaultBrush");
        var normalFg = Win11Ui.TryGetThemeBrush("TextFillColorPrimaryBrush");

        foreach (var (m, btn) in buttons)
        {
            bool active = activeMode == m;
            btn.Background = active ? accentBg : normalBg;
            btn.Foreground = active ? accentFg : normalFg;
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(btn, active ? "Selected" : "");
        }
    }

    private static Button CreateActionBtn(string label, Action onClick, bool primary)
    {
        var btn = new Button
        {
            Content = label,
            Padding = new Thickness(12, 4, 12, 4),
            CornerRadius = new CornerRadius(4),
            FontSize = 12,
        };
        if (primary && Application.Current.Resources.TryGetValue("AccentButtonStyle", out var s) && s is Style st)
            btn.Style = st;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private sealed class ActionDisposable(Action onDispose) : IDisposable
    {
        private Action? _onDispose = onDispose;
        public void Dispose() => Interlocked.Exchange(ref _onDispose, null)?.Invoke();
    }
}

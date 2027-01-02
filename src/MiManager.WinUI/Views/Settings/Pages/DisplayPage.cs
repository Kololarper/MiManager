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

internal static class DisplayPage
{
    public static SettingsPageView Build(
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
        var discoveredProfiles = MiManager.SystemIntegration.PanelProfileEngine.DiscoverProfiles(caps.PanelId).ToList();
        var profileCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
        bool suppressProfileEvt = false;

        void PopulateProfiles(string selectedId)
        {
            suppressProfileEvt = true;
            profileCombo.Items.Clear();
            discoveredProfiles = MiManager.SystemIntegration.PanelProfileEngine.DiscoverProfiles(caps.PanelId).ToList();
            int selIdx = 0;
            for (int i = 0; i < discoveredProfiles.Count; i++)
            {
                var p = discoveredProfiles[i];
                string label = p.Id switch
                {
                    "native" => ForkLoc.T("ext.display.panel.native"),
                    "srgb" => "sRGB",
                    "p3" => "P3",
                    "eyecare" => ForkLoc.T("ext.display.panel.eyecare"),
                    "reading" => ForkLoc.T("ext.display.panel.reading"),
                    "coding" => ForkLoc.T("ext.display.panel.coding"),
                    "vivid" => ForkLoc.T("ext.display.panel.vivid"),
                    "hdr" => "HDR",
                    _ => p.DisplayName,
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
                string? imported = MiManager.SystemIntegration.PanelProfileEngine.ImportProfileFile(picked.Path);
                if (imported is null) return;
                if (imported.EndsWith(".m3d", StringComparison.OrdinalIgnoreCase))
                {
                    string newId = $"file:{imported}";
                    PopulateProfiles(newId);
                    _ = ctx.Backend.ExecuteAsync(new SetPanelProfileCommand(newId));
                }
                else
                {
                    MiManager.SystemIntegration.PanelProfileEngine.InstallAndApplyColorProfile(imported);
                }
            }
            catch { /* picker cancelled or unavailable */ }
        };
        var openProfilesDirBtn = new Button { Content = ForkLoc.T("ext.display.panel.openfolder") };
        openProfilesDirBtn.Click += (_, _) =>
        {
            string dir = MiManager.SystemIntegration.PanelProfileEngine.UserProfilesDirectory;
            Directory.CreateDirectory(dir);
            DesktopLaunchService.OpenFolder(dir);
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
                ? MiManager.SystemIntegration.FeatureSupportState.Supported
                : MiManager.SystemIntegration.FeatureSupportState.Unsupported)
            : MiManager.SystemIntegration.FeatureSupportState.Unknown;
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
                        ? MiManager.SystemIntegration.FeatureSupportState.Supported
                        : MiManager.SystemIntegration.FeatureSupportState.Unsupported)
                    : MiManager.SystemIntegration.FeatureSupportState.Unknown;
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

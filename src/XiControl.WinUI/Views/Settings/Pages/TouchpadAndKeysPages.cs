using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using XiControl.Contracts;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.Services;
using XiControl.SystemIntegration;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Settings.Pages;

internal static class TouchpadAndKeysPages
{
    public static SettingsPageView BuildTouchpad(SettingsContext ctx, Action rebuild, Window? ownerWindow = null)
    {
        var snap = ctx.Store.Current;
        var cfg = snap.Config;
        var st = snap.State;
        var caps = snap.Capabilities;
        var stack = Win11Ui.CreatePageStack(Loc.T("settings.tab.touchpad"), Loc.T("settings.touchpad.sub"));
        var dq = stack.DispatcherQueue;
        int disposed = 0;
        bool suppressSync = false;

        static string FormatTouchpadDesc(bool? isEnabled)
        {
            string baseDesc = Loc.T("settings.touchpad.feature.desc");
            return isEnabled is bool on ? $"{baseDesc} · {Loc.T(on ? "osd.on" : "osd.off")}" : baseDesc;
        }

        // Touchpad Toggle Module + Keep Off
        var tpKeepSwitch = Win11Ui.Switch(cfg.TouchpadKeepOff,
            on => _ = ctx.Backend.ExecuteAsync(new SetTouchpadFeatureCommand(KeepOff: on)),
            cfg.TouchpadFeatureEnabled);
        SettingsExpanderControl? tpFeatureExpander = null;
        var tpOverrides = ctx.UiPrefs.Current.CapabilityOverrides;
        var (tpState, tpOverridden) = caps.ResolveFeature("TouchpadToggle", r => r.TouchpadToggle, tpOverrides);
        var tpFeatureSwitch = Win11Ui.Switch(cfg.TouchpadFeatureEnabled, on =>
        {
            tpKeepSwitch.IsEnabled = on;
            tpFeatureExpander?.SetExpanded(on);
            _ = ctx.Backend.ExecuteAsync(new SetTouchpadFeatureCommand(Enabled: on));
        });
        tpFeatureExpander = Win11Ui.ExpanderCard(
            Loc.T("settings.touchpad.feature"),
            FormatTouchpadDesc(st.IsTouchpadEnabled),
            Win11Ui.WithCapabilityIndicator(
                tpFeatureSwitch,
                tpState,
                "No controllable Precision Touchpad HID node was detected on this laptop.",
                tpOverridden),
            [Win11Ui.ChildCard(Loc.T("settings.keepoff"), Loc.T("settings.keepoff.note"), tpKeepSwitch)],
            FluentRegularIcon.TapSingle,
            isExpanded: cfg.TouchpadFeatureEnabled);
        stack.Children.Add(tpFeatureExpander);

        // Gestures & bottom dead zone
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.sec.tp.gestures")));
        var (gesturesState, gesturesOverridden) = caps.ResolveFeature("TouchpadGestures", r => r.TouchpadGestures, tpOverrides);
        var pinchSwitch = Win11Ui.Switch(cfg.FiveFingerPinchScreenshot, on => _ = ctx.Backend.ExecuteAsync(new SetFiveFingerPinchCommand(on)));
        stack.Children.Add(Win11Ui.Card(
            ForkLoc.T("ext.tp.pinch"),
            ForkLoc.T("ext.tp.pinch.desc"),
            Win11Ui.WithCapabilityIndicator(
                pinchSwitch,
                gesturesState,
                "Enhanced touchpad gestures are not supported on this touchpad.",
                gesturesOverridden),
            FluentRegularIcon.Screenshot));

        // Bottom dead zone (SettingsExpander)
        int mm = TouchpadContractPresets.NormalizeDeadZoneMm(cfg.TouchpadDeadZoneMm);
        var mmPresets = TouchpadContractPresets.DeadZonePresetsMm;
        int[] mmSizes = mmPresets.Contains(mm) ? [.. mmPresets] : [.. mmPresets.Append(mm).Order()];
        var mmCombo = BuildValueCombo(mmSizes, mm, x => $"{x} {Loc.T("settings.touchpad.deadzone.unit")}",
            v => _ = ctx.Backend.ExecuteAsync(new SetTouchpadDeadZoneCommand(SizeMm: v)), cfg.TouchpadDeadZoneEnabled, () => suppressSync);

        SettingsExpanderControl? deadExpander = null;
        var deadSwitch = Win11Ui.Switch(cfg.TouchpadDeadZoneEnabled, on =>
        {
            mmCombo.IsEnabled = on;
            deadExpander?.SetExpanded(on);
            _ = ctx.Backend.ExecuteAsync(new SetTouchpadDeadZoneCommand(Enabled: on));
        });
        deadExpander = Win11Ui.ExpanderCard(
            Loc.T("settings.touchpad.deadzone"),
            Loc.T("settings.touchpad.deadzone.desc"),
            deadSwitch,
            [Win11Ui.ChildCard(Loc.T("settings.touchpad.deadzone.size"), Loc.T("settings.touchpad.deadzone.size.desc"), mmCombo)],
            FluentRegularIcon.CursorClick,
            isExpanded: cfg.TouchpadDeadZoneEnabled);
        stack.Children.Add(deadExpander);
        stack.Children.Add(Win11Ui.Caption(Loc.T("settings.touchpad.deadzone.note")));

        bool initAapDisabled = caps.PrecisionTouchpadAapDisabled == true;
        if (initAapDisabled)
        {
            var openTouchpadBtn = new Button { Content = ForkLoc.T("ext.winsettings.touchpad.open") };
            openTouchpadBtn.Click += (_, _) => DesktopLaunchService.OpenWindowsSettings("ms-settings:devices-touchpad");
            stack.Children.Add(Win11Ui.Note(Loc.T("settings.touchpad.deadzone.aap"), InfoBarSeverity.Warning, openTouchpadBtn));
        }

        stack.Children.Add(Win11Ui.ExternalLinkCard(
            ForkLoc.T("ext.winsettings.touchpad.title"),
            ForkLoc.T("ext.winsettings.touchpad.desc"),
            FluentRegularIcon.TapSingle,
            () => DesktopLaunchService.OpenWindowsSettings("ms-settings:devices-touchpad")));

        // Edge sliders
        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.touchpad.edges")));
        var haptics = st.TouchpadHaptics;
        bool initHasHaptics = haptics is not null;

        int edgeMm = TouchpadContractPresets.NormalizeEdgeWidthMm(cfg.TouchpadEdgeWidthMm);
        var edgePresets = TouchpadContractPresets.EdgeWidthPresetsMm;
        int[] edgeSizes = edgePresets.Contains(edgeMm) ? [.. edgePresets] : [.. edgePresets.Append(edgeMm).Order()];
        var widthCombo = BuildValueCombo(edgeSizes, edgeMm, x => $"{x} {Loc.T("settings.touchpad.deadzone.unit")}",
            v => _ = ctx.Backend.ExecuteAsync(new SetTouchpadEdgeSlidersCommand(WidthMm: v)), cfg.TouchpadEdgeSlidersEnabled, () => suppressSync);

        var swipePresets = TouchpadContractPresets.EdgeSwipesPresets;
        int curSwipe = swipePresets.Contains(cfg.TouchpadEdgeSwipesPerRange) ? cfg.TouchpadEdgeSwipesPerRange : 2;
        int[] swipeVals = [.. swipePresets];
        var speedCombo = BuildValueCombo(swipeVals, curSwipe, p => Loc.T($"settings.touchpad.edges.speed.{p}"),
            v => _ = ctx.Backend.ExecuteAsync(new SetTouchpadEdgeSlidersCommand(SwipesPerRange: v)), cfg.TouchpadEdgeSlidersEnabled, () => suppressSync);
        var swapSwitch = Win11Ui.Switch(cfg.TouchpadEdgeSwap,
            on => _ = ctx.Backend.ExecuteAsync(new SetTouchpadEdgeSlidersCommand(Swap: on)), cfg.TouchpadEdgeSlidersEnabled);
        var levelSwitch = Win11Ui.Switch(cfg.TouchpadEdgeLevelOsd,
            on => _ = ctx.Backend.ExecuteAsync(new SetTouchpadEdgeSlidersCommand(ShowLevelOsd: on)), cfg.TouchpadEdgeSlidersEnabled);

        var modCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth, IsEnabled = cfg.TouchpadEdgeSlidersEnabled };
        string[] modKeys = ["none", "ctrl", "shift", "alt"];
        string[] modLabels = [ForkLoc.T("ext.tp.edges.mod.none"), "Ctrl", "Shift", "Alt"];
        for (int i = 0; i < modLabels.Length; i++) modCombo.Items.Add(modLabels[i]);
        int curModIdx = Array.FindIndex(modKeys, k => string.Equals(k, cfg.TouchpadEdgeSliderModifier, StringComparison.OrdinalIgnoreCase));
        modCombo.SelectedIndex = curModIdx >= 0 ? curModIdx : 0;
        modCombo.SelectionChanged += (_, _) =>
        {
            if (suppressSync || modCombo.SelectedIndex < 0 || modCombo.SelectedIndex >= modKeys.Length) return;
            string chosen = modKeys[modCombo.SelectedIndex];
            string liveCurrent = ctx.Store.Current.Config.TouchpadEdgeSliderModifier ?? "none";
            if (string.Equals(chosen, liveCurrent, StringComparison.OrdinalIgnoreCase)) return;
            _ = ctx.Backend.ExecuteAsync(new SetTouchpadEdgeSlidersCommand(Modifier: chosen));
        };

        var edgeSubBrush = Win11Ui.TryGetThemeBrush("TextFillColorSecondaryBrush");
        TextBlock MakeSubHeader(string text, double topMargin)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Margin = new Thickness(40, topMargin, 16, 2),
            };
            if (edgeSubBrush is not null) tb.Foreground = edgeSubBrush;
            return tb;
        }

        var edgeChildren = new List<UIElement>
        {
            MakeSubHeader(ForkLoc.T("ext.tp.edges.sub.behavior"), 10),
            Win11Ui.ChildCard(
                ForkLoc.T("ext.tp.edges.mod.title"),
                ForkLoc.T("ext.tp.edges.mod.desc"),
                modCombo),
            Win11Ui.ChildCard(Loc.T("settings.touchpad.edges.size"), Loc.T("settings.touchpad.edges.size.desc"), widthCombo),
            Win11Ui.ChildCard(Loc.T("settings.touchpad.edges.speed"), Loc.T("settings.touchpad.edges.speed.desc"), speedCombo),
            Win11Ui.ChildCard(Loc.T("settings.touchpad.edges.swap"), Loc.T("settings.touchpad.edges.swap.desc"), swapSwitch),
            Win11Ui.ChildCard(ForkLoc.T("ext.tp.edges.osd"), ForkLoc.T("ext.tp.edges.osd.desc"), levelSwitch),
        };

        ComboBox? slideStrengthCombo = null;
        int[]? slideVals = null;
        ComboBox? stepCombo = null;
        int[]? stepVals = null;
        ToggleSwitch? edgeHapticsSwitch = null;

        if (haptics is not null)
        {
            bool clicking = cfg.TouchpadEdgeSlidersEnabled && cfg.TouchpadEdgeHapticsEnabled;
            var slidePresets = TouchpadContractPresets.SlideStrengthPresets;
            slideVals = slidePresets.Contains(haptics.SlideStrength) ? [.. slidePresets] : [.. slidePresets.Append(haptics.SlideStrength).Order()];
            slideStrengthCombo = BuildValueCombo(slideVals, haptics.SlideStrength,
                v => slidePresets.Contains(v) ? Loc.T($"settings.touchpad.edges.haptics.strength.{v}") : Loc.T("settings.touchpad.pressure.custom", v),
                v => _ = ctx.Backend.ExecuteAsync(new SetTouchpadHapticsCommand(SlideStrength: v)), clicking, () => suppressSync);

            var stepPresets = TouchpadContractPresets.EdgeHapticsStepMsPresets;
            stepVals = stepPresets.Contains(cfg.TouchpadEdgeHapticsMs) ? [.. stepPresets] : [.. stepPresets.Append(cfg.TouchpadEdgeHapticsMs).Order()];
            stepCombo = BuildValueCombo(stepVals, cfg.TouchpadEdgeHapticsMs,
                v => stepPresets.Contains(v) ? Loc.T($"settings.touchpad.edges.haptics.step.{v}") : Loc.T("settings.touchpad.edges.haptics.step.custom", v),
                v => _ = ctx.Backend.ExecuteAsync(new SetTouchpadEdgeSlidersCommand(EdgeHapticsMs: v)), clicking, () => suppressSync);

            edgeChildren.Add(MakeSubHeader(ForkLoc.T("ext.tp.edges.sub.haptics"), 12));
            edgeHapticsSwitch = Win11Ui.Switch(cfg.TouchpadEdgeHapticsEnabled, on =>
            {
                bool active = on && ctx.Store.Current.Config.TouchpadEdgeSlidersEnabled;
                slideStrengthCombo.IsEnabled = active;
                stepCombo.IsEnabled = active;
                _ = ctx.Backend.ExecuteAsync(new SetTouchpadEdgeSlidersCommand(EdgeHaptics: on));
            }, cfg.TouchpadEdgeSlidersEnabled);
            edgeChildren.Add(Win11Ui.ChildCard(ForkLoc.T("ext.tp.edges.haptics"), Loc.T("settings.touchpad.edges.haptics.desc"), edgeHapticsSwitch));
            edgeChildren.Add(Win11Ui.ChildCard(ForkLoc.T("ext.tp.edges.haptics.strength"), Loc.T("settings.touchpad.edges.haptics.strength.desc"), slideStrengthCombo));
            edgeChildren.Add(Win11Ui.ChildCard(ForkLoc.T("ext.tp.edges.haptics.step"), Loc.T("settings.touchpad.edges.haptics.step.desc"), stepCombo));
        }

        SettingsExpanderControl? edgesExpander = null;
        var edgesSwitch = Win11Ui.Switch(cfg.TouchpadEdgeSlidersEnabled, on =>
        {
            modCombo.IsEnabled = on;
            widthCombo.IsEnabled = on;
            speedCombo.IsEnabled = on;
            swapSwitch.IsEnabled = on;
            levelSwitch.IsEnabled = on;
            if (edgeHapticsSwitch is not null)
            {
                edgeHapticsSwitch.IsEnabled = on;
                bool clicking = on && edgeHapticsSwitch.IsOn;
                if (slideStrengthCombo is not null) slideStrengthCombo.IsEnabled = clicking;
                if (stepCombo is not null) stepCombo.IsEnabled = clicking;
            }
            edgesExpander?.SetExpanded(on);
            _ = ctx.Backend.ExecuteAsync(new SetTouchpadEdgeSlidersCommand(Enabled: on));
        });
        edgesExpander = Win11Ui.ExpanderCard(
            Loc.T("settings.touchpad.edges"),
            Loc.T("settings.touchpad.edges.desc"),
            Win11Ui.WithCapabilityIndicator(
                edgesSwitch,
                gesturesState,
                "Touchpad edge sliders are not supported on this touchpad.",
                gesturesOverridden),
            edgeChildren,
            FluentRegularIcon.SlideSize,
            isExpanded: cfg.TouchpadEdgeSlidersEnabled);
        stack.Children.Add(edgesExpander);

        stack.Children.Add(Win11Ui.Caption(ForkLoc.T("ext.tp.edges.note")));

        ComboBox? vibCombo = null;
        HapticsVibration[]? vibLevels = null;
        ComboBox? pressCombo = null;
        int[]? pressVals = null;
        Action<string?, string?>? syncHeavyPress = null;

        if (haptics is not null)
        {
            stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.touchpad.haptics")));
            vibLevels = Enum.GetValues<HapticsVibration>();
            vibCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
            foreach (var l in vibLevels) vibCombo.Items.Add(Loc.T($"settings.touchpad.vibration.{l.ToString().ToLowerInvariant()}"));
            vibCombo.SelectedIndex = haptics.Vibration is { } cv ? Array.IndexOf(vibLevels, cv) : -1;
            vibCombo.SelectionChanged += (_, _) =>
            {
                if (!suppressSync && vibCombo.SelectedIndex >= 0)
                    _ = ctx.Backend.ExecuteAsync(new SetTouchpadHapticsCommand(Vibration: vibLevels[vibCombo.SelectedIndex]));
            };
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.touchpad.vibration"), Loc.T("settings.touchpad.vibration.desc"), vibCombo, FluentRegularIcon.PhoneVibrate));

            var pressPresets = TouchpadContractPresets.PressurePresets;
            pressVals = pressPresets.Contains(haptics.Pressure) ? [.. pressPresets] : [.. pressPresets.Append(haptics.Pressure).Order()];
            pressCombo = BuildValueCombo(pressVals, haptics.Pressure,
                v => pressPresets.Contains(v) ? Loc.T($"settings.touchpad.pressure.{v}") : Loc.T("settings.touchpad.pressure.custom", v),
                v => _ = ctx.Backend.ExecuteAsync(new SetTouchpadHapticsCommand(Pressure: v)), true, () => suppressSync);
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.touchpad.pressure"), Loc.T("settings.touchpad.pressure.desc"),
                pressCombo,
                FluentRegularIcon.TapDouble));
            stack.Children.Add(Win11Ui.Caption(Loc.T("settings.touchpad.haptics.note")));

            // Hard press
            stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.tp.heavy")));
            syncHeavyPress = AddActionSlot(
                stack,
                title: Loc.T("settings.touchpad.heavy.action"),
                desc: Loc.T("settings.touchpad.heavy.action.desc"),
                includeMouseClicks: true,
                getAction: () => ctx.Store.Current.Config.TouchpadHeavyPressAction,
                setAction: v => _ = ctx.Backend.ExecuteAsync(new SetTouchpadHeavyPressCommand(ActionId: v)),
                getCommand: () => ctx.Store.Current.Config.TouchpadHeavyPressCommand,
                setCommand: v => _ = ctx.Backend.ExecuteAsync(new SetTouchpadHeavyPressCommand(Command: v, UpdateCommand: true)),
                rebuild: rebuild,
                isSuppressed: () => suppressSync,
                icon: FluentRegularIcon.Gesture,
                ownerWindow: ownerWindow);
            stack.Children.Add(Win11Ui.Caption(ForkLoc.T("ext.tp.heavy.note")));
        }

        void OnStoreChanged(BackendSnapshot next, SnapshotChangeFlags flags)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            if ((flags & (SnapshotChangeFlags.State | SnapshotChangeFlags.Config | SnapshotChangeFlags.Capabilities)) == 0) return;
            dq.TryEnqueue(() =>
            {
                if (Volatile.Read(ref disposed) != 0) return;
                var nc = next.Config;
                var ns = next.State;
                var ov = ctx.UiPrefs.Current.CapabilityOverrides;
                var (nTpState, nTpOv) = next.Capabilities.ResolveFeature("TouchpadToggle", r => r.TouchpadToggle, ov);
                var (nGestState, nGestOv) = next.Capabilities.ResolveFeature("TouchpadGestures", r => r.TouchpadGestures, ov);
                bool nHasHaptics = ns.TouchpadHaptics is not null;
                bool nAap = next.Capabilities.PrecisionTouchpadAapDisabled == true;

                if (nHasHaptics != initHasHaptics || nAap != initAapDisabled
                    || nTpState != tpState || nTpOv != tpOverridden
                    || nGestState != gesturesState || nGestOv != gesturesOverridden)
                {
                    rebuild();
                    return;
                }

                suppressSync = true;
                try
                {
                    if ((flags & SnapshotChangeFlags.State) != 0)
                        tpFeatureExpander.SetDescription(FormatTouchpadDesc(ns.IsTouchpadEnabled));

                    if (tpFeatureSwitch.Tag is Action<bool> setTpFeat) setTpFeat(nc.TouchpadFeatureEnabled);
                    tpKeepSwitch.IsEnabled = nc.TouchpadFeatureEnabled;
                    if (tpKeepSwitch.Tag is Action<bool> setTpKeep) setTpKeep(nc.TouchpadKeepOff);
                    tpFeatureExpander.SetExpanded(nc.TouchpadFeatureEnabled);

                    if (pinchSwitch.Tag is Action<bool> setPinch) setPinch(nc.FiveFingerPinchScreenshot);

                    if (deadSwitch.Tag is Action<bool> setDead) setDead(nc.TouchpadDeadZoneEnabled);
                    mmCombo.IsEnabled = nc.TouchpadDeadZoneEnabled;
                    deadExpander.SetExpanded(nc.TouchpadDeadZoneEnabled);
                    int nextMm = TouchpadContractPresets.NormalizeDeadZoneMm(nc.TouchpadDeadZoneMm);
                    int mmIdx = Array.IndexOf(mmSizes, nextMm);
                    if (mmIdx < 0) { rebuild(); return; }
                    if (mmCombo.SelectedIndex != mmIdx) mmCombo.SelectedIndex = mmIdx;

                    if (edgesSwitch.Tag is Action<bool> setEdges) setEdges(nc.TouchpadEdgeSlidersEnabled);
                    edgesExpander.SetExpanded(nc.TouchpadEdgeSlidersEnabled);
                    modCombo.IsEnabled = nc.TouchpadEdgeSlidersEnabled;
                    widthCombo.IsEnabled = nc.TouchpadEdgeSlidersEnabled;
                    speedCombo.IsEnabled = nc.TouchpadEdgeSlidersEnabled;
                    swapSwitch.IsEnabled = nc.TouchpadEdgeSlidersEnabled;
                    levelSwitch.IsEnabled = nc.TouchpadEdgeSlidersEnabled;
                    if (swapSwitch.Tag is Action<bool> setSwap) setSwap(nc.TouchpadEdgeSwap);
                    if (levelSwitch.Tag is Action<bool> setLvl) setLvl(nc.TouchpadEdgeLevelOsd);

                    int nModIdx = Array.FindIndex(modKeys, k => string.Equals(k, nc.TouchpadEdgeSliderModifier, StringComparison.OrdinalIgnoreCase));
                    if (nModIdx < 0) nModIdx = 0;
                    if (modCombo.SelectedIndex != nModIdx) modCombo.SelectedIndex = nModIdx;

                    int nextEdgeMm = TouchpadContractPresets.NormalizeEdgeWidthMm(nc.TouchpadEdgeWidthMm);
                    int edgeIdx = Array.IndexOf(edgeSizes, nextEdgeMm);
                    if (edgeIdx < 0) { rebuild(); return; }
                    if (widthCombo.SelectedIndex != edgeIdx) widthCombo.SelectedIndex = edgeIdx;

                    int nextSwipe = swipePresets.Contains(nc.TouchpadEdgeSwipesPerRange) ? nc.TouchpadEdgeSwipesPerRange : 2;
                    int swipeIdx = Math.Max(0, Array.IndexOf(swipeVals, nextSwipe));
                    if (speedCombo.SelectedIndex != swipeIdx) speedCombo.SelectedIndex = swipeIdx;

                    if (ns.TouchpadHaptics is { } nh)
                    {
                        bool clicking = nc.TouchpadEdgeSlidersEnabled && nc.TouchpadEdgeHapticsEnabled;
                        if (edgeHapticsSwitch is not null)
                        {
                            edgeHapticsSwitch.IsEnabled = nc.TouchpadEdgeSlidersEnabled;
                            if (edgeHapticsSwitch.Tag is Action<bool> setEh) setEh(nc.TouchpadEdgeHapticsEnabled);
                        }
                        if (slideStrengthCombo is not null && slideVals is not null)
                        {
                            slideStrengthCombo.IsEnabled = clicking;
                            int sIdx = Array.IndexOf(slideVals, nh.SlideStrength);
                            if (sIdx < 0) { rebuild(); return; }
                            if (slideStrengthCombo.SelectedIndex != sIdx) slideStrengthCombo.SelectedIndex = sIdx;
                        }
                        if (stepCombo is not null && stepVals is not null)
                        {
                            stepCombo.IsEnabled = clicking;
                            int stIdx = Array.IndexOf(stepVals, nc.TouchpadEdgeHapticsMs);
                            if (stIdx < 0) { rebuild(); return; }
                            if (stepCombo.SelectedIndex != stIdx) stepCombo.SelectedIndex = stIdx;
                        }
                        if (vibCombo is not null && vibLevels is not null)
                        {
                            int vIdx = nh.Vibration is { } nv ? Array.IndexOf(vibLevels, nv) : -1;
                            if (vibCombo.SelectedIndex != vIdx) vibCombo.SelectedIndex = vIdx;
                        }
                        if (pressCombo is not null && pressVals is not null)
                        {
                            int pIdx = Array.IndexOf(pressVals, nh.Pressure);
                            if (pIdx < 0) { rebuild(); return; }
                            if (pressCombo.SelectedIndex != pIdx) pressCombo.SelectedIndex = pIdx;
                        }
                        syncHeavyPress?.Invoke(nc.TouchpadHeavyPressAction, nc.TouchpadHeavyPressCommand);
                    }
                }
                finally { suppressSync = false; }
            });
        }

        void OnUiPrefsChanged(UiPreferencesSnapshot nextPrefs)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            dq.TryEnqueue(() =>
            {
                if (Volatile.Read(ref disposed) != 0) return;
                var c = ctx.Store.Current.Capabilities;
                var ov = nextPrefs.CapabilityOverrides;
                var (nTpState, nTpOv) = c.ResolveFeature("TouchpadToggle", r => r.TouchpadToggle, ov);
                var (nGestState, nGestOv) = c.ResolveFeature("TouchpadGestures", r => r.TouchpadGestures, ov);
                if (nTpState != tpState || nTpOv != tpOverridden || nGestState != gesturesState || nGestOv != gesturesOverridden)
                    rebuild();
            });
        }

        ctx.Store.Changed += OnStoreChanged;
        ctx.UiPrefs.Changed += OnUiPrefsChanged;

        return new SettingsPageView(stack, new DisposableAction(() =>
        {
            Interlocked.Exchange(ref disposed, 1);
            ctx.Store.Changed -= OnStoreChanged;
            ctx.UiPrefs.Changed -= OnUiPrefsChanged;
        }));
    }

    public static SettingsPageView BuildKeys(SettingsContext ctx, Action rebuild, Window? ownerWindow = null)
    {
        var stack = Win11Ui.CreatePageStack(Loc.T("settings.tab.keys"), ForkLoc.T("ext.keys.sub"));
        var dq = stack.DispatcherQueue;
        int disposed = 0;
        bool suppressSync = false;
        var slotSyncs = new List<Action<HardwareConfigSnapshot>>();

        void AddSlot(string titleKey, string descKey, KeySlot slot, Func<HardwareConfigSnapshot, string?> getAct, Func<HardwareConfigSnapshot, string?> getCmd, FluentRegularIcon icon)
        {
            var sync = AddActionSlot(stack, Loc.T(titleKey), Loc.T(descKey), false,
                () => getAct(ctx.Store.Current.Config),
                v => _ = ctx.Backend.ExecuteAsync(new SetKeyBindingCommand(slot, ActionId: v)),
                () => getCmd(ctx.Store.Current.Config),
                v => _ = ctx.Backend.ExecuteAsync(new SetKeyBindingCommand(slot, Command: v, UpdateCommand: true)),
                rebuild, () => suppressSync, icon, ownerWindow);
            slotSyncs.Add(c => sync(getAct(c), getCmd(c)));
        }

        var miHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(2, 20, 0, 6),
            Children =
            {
                FluentIcons.CreateRegularIcon(FluentRegularIcon.MiButton, 18),
                new TextBlock
                {
                    Text = Loc.T("settings.keys.mi"),
                    FontSize = 14,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };
        stack.Children.Add(miHeader);
        AddSlot("settings.key.mi.click", "settings.key.mi.click.desc", KeySlot.MiClick, c => c.MiClickAction, c => c.MiClickCommand, FluentRegularIcon.TapSingle);
        AddSlot("settings.key.mi.double", "settings.key.mi.double.desc", KeySlot.MiDouble, c => c.MiDoubleAction, c => c.MiDoubleCommand, FluentRegularIcon.TapDouble);
        AddSlot("settings.key.mi.hold", "settings.key.mi.hold.desc", KeySlot.MiHold, c => c.MiHoldAction, c => c.MiHoldCommand, FluentRegularIcon.Timer);

        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.keys.other")));
        AddSlot("settings.key.settings", "settings.key.settings.desc", KeySlot.SettingsKey, c => c.SettingsKeyAction, c => c.SettingsKeyCommand, FluentRegularIcon.Settings);
        AddSlot("settings.key.ai", "settings.key.ai.desc", KeySlot.AiKey, c => c.AiKeyAction, c => c.AiKeyCommand, FluentRegularIcon.Sparkle);
        AddSlot("settings.key.proj", "settings.key.proj.desc", KeySlot.ProjectionKey, c => c.ProjKeyAction, c => c.ProjKeyCommand, FluentRegularIcon.Desktop);
        AddSlot("settings.key.copilot", "settings.key.copilot.desc", KeySlot.CopilotKey, c => c.CopilotKeyAction, c => c.CopilotKeyCommand, FluentRegularIcon.BotSparkle);

        stack.Children.Add(Win11Ui.ExternalLinkCard(
            ForkLoc.T("ext.winsettings.keys.typing.title"),
            ForkLoc.T("ext.winsettings.keys.typing.desc"),
            FluentRegularIcon.Keyboard,
            () => DesktopLaunchService.OpenWindowsSettings("ms-settings:typing")));
        stack.Children.Add(Win11Ui.ExternalLinkCard(
            ForkLoc.T("ext.winsettings.keys.a11y.title"),
            ForkLoc.T("ext.winsettings.keys.a11y.desc"),
            FluentRegularIcon.KeyCommand,
            () => DesktopLaunchService.OpenWindowsSettings("ms-settings:easeofaccess-keyboard")));

        void OnStoreChanged(BackendSnapshot next, SnapshotChangeFlags flags)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            if ((flags & SnapshotChangeFlags.Config) == 0) return;
            dq.TryEnqueue(() =>
            {
                if (Volatile.Read(ref disposed) != 0) return;
                suppressSync = true;
                try
                {
                    foreach (var s in slotSyncs) s(next.Config);
                }
                finally { suppressSync = false; }
            });
        }

        ctx.Store.Changed += OnStoreChanged;

        return new SettingsPageView(stack, new DisposableAction(() =>
        {
            Interlocked.Exchange(ref disposed, 1);
            ctx.Store.Changed -= OnStoreChanged;
        }));
    }

    private static Action<string?, string?> AddActionSlot(
        StackPanel stack,
        string title,
        string desc,
        bool includeMouseClicks,
        Func<string?> getAction,
        Action<string> setAction,
        Func<string?> getCommand,
        Action<string?> setCommand,
        Action rebuild,
        Func<bool> isSuppressed,
        FluentRegularIcon? icon = null,
        Window? ownerWindow = null)
    {
        var options = new List<KeyActionOption>();
        if (includeMouseClicks)
        {
            foreach (var ma in TouchpadContractPresets.MouseClickActions)
                options.Add(new KeyActionOption(ma, "settings.act." + ma));
        }
        foreach (var ka in TouchpadContractPresets.BuiltInKeyActions)
            options.Add(new KeyActionOption(ka, "settings.act." + ka, NeedsCommand: ka == "launch"));

        options.AddRange(TouchpadContractPresets.CustomKeyOptions);
        options.Add(new KeyActionOption("none", "settings.act.none"));

        string cur = getAction() ?? "none";
        int idx = options.FindIndex(o => string.Equals(o.Id, cur, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) idx = options.Count - 1;

        var combo = new ComboBox { MinWidth = Win11Ui.ComboWideWidth };
        foreach (var opt in options)
            combo.Items.Add(ForkLoc.T(opt.LabelKey));
        combo.SelectedIndex = idx;

        string prevId = options[idx].Id;
        bool prevNeedsCmd = options[idx].NeedsCommand;
        combo.SelectionChanged += (_, _) =>
        {
            if (isSuppressed() || combo.SelectedIndex < 0 || combo.SelectedIndex >= options.Count) return;
            var picked = options[combo.SelectedIndex];
            setAction(picked.Id);
            if (picked.NeedsCommand != prevNeedsCmd || (picked.NeedsCommand && picked.Id != prevId))
            {
                prevId = picked.Id;
                prevNeedsCmd = picked.NeedsCommand;
                rebuild();
            }
        };

        TextBox? cmdTextBox = null;
        if (options[idx].NeedsCommand)
        {
            bool isHotkey = string.Equals(options[idx].Id, "ext:hotkey", StringComparison.OrdinalIgnoreCase);
            var tf = new TextBox
            {
                Text = getCommand() ?? "",
                PlaceholderText = isHotkey ? "Ctrl+Shift+T" : "\"C:\\Program Files\\App\\app.exe\" --flag",
                MinWidth = 280,
                MaxWidth = 380,
            };
            cmdTextBox = tf;
            tf.LostFocus += (_, _) => setCommand(string.IsNullOrWhiteSpace(tf.Text) ? null : tf.Text.Trim());

            string childTitle = isHotkey ? ForkLoc.T("ext.action.hotkey.hint") : Loc.T("settings.key.command");
            string childDesc = isHotkey ? ForkLoc.T("ext.action.hotkey.desc") : ForkLoc.T("ext.action.command.desc");

            UIElement inputControl = tf;
            if (!isHotkey && ownerWindow is not null)
            {
                var browseBtn = new Button { Content = ForkLoc.T("ext.keys.browse") };
                browseBtn.Click += async (_, _) =>
                {
                    try
                    {
                        var picker = new FileOpenPicker();
                        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowInterop.GetHwnd(ownerWindow));
                        picker.FileTypeFilter.Add("*");
                        var file = await picker.PickSingleFileAsync();
                        if (file is not null)
                        {
                            tf.Text = file.Path;
                            setCommand(file.Path);
                        }
                    }
                    catch { /* cancelled or picker unavailable */ }
                };
                inputControl = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children = { tf, browseBtn },
                };
            }

            if (icon is FluentRegularIcon regularIcon)
            {
                stack.Children.Add(Win11Ui.ExpanderCard(
                    title,
                    desc,
                    combo,
                    [Win11Ui.ChildCard(childTitle, childDesc, inputControl)],
                    regularIcon,
                    isExpanded: true));
            }
            else
            {
                stack.Children.Add(Win11Ui.ExpanderCard(
                    title,
                    desc,
                    combo,
                    [Win11Ui.ChildCard(childTitle, childDesc, inputControl)],
                    glyph: null,
                    isExpanded: true));
            }
        }
        else
        {
            if (icon is FluentRegularIcon regularIcon)
                stack.Children.Add(Win11Ui.Card(title, desc, combo, regularIcon));
            else
                stack.Children.Add(Win11Ui.Card(title, desc, combo));
        }

        return (nextAction, nextCommand) =>
        {
            string act = nextAction ?? "none";
            int nIdx = options.FindIndex(o => string.Equals(o.Id, act, StringComparison.OrdinalIgnoreCase));
            if (nIdx < 0) nIdx = options.Count - 1;
            var picked = options[nIdx];
            if (picked.NeedsCommand != prevNeedsCmd || (picked.NeedsCommand && picked.Id != prevId))
            {
                rebuild();
                return;
            }
            prevId = picked.Id;
            if (combo.SelectedIndex != nIdx) combo.SelectedIndex = nIdx;
            if (cmdTextBox is not null && cmdTextBox.FocusState == FocusState.Unfocused)
            {
                string val = nextCommand ?? "";
                if (!string.Equals(cmdTextBox.Text, val, StringComparison.Ordinal))
                    cmdTextBox.Text = val;
            }
        };
    }

    private static ComboBox BuildValueCombo(int[] values, int current, Func<int, string> format, Action<int> apply, bool enabled, Func<bool> isSuppressed)
    {
        var combo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth, IsEnabled = enabled };
        foreach (int v in values) combo.Items.Add(format(v));
        combo.SelectedIndex = Math.Max(0, Array.IndexOf(values, current));
        combo.SelectionChanged += (_, _) =>
        {
            if (!isSuppressed() && combo.SelectedIndex >= 0) apply(values[combo.SelectedIndex]);
        };
        return combo;
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using MiManager.Contracts;
using MiManager.Extensions;
using MiManager.Localization;
using MiManager.Services;
using MiManager.SystemIntegration;
using MiManager.WinUI.Controls;
using MiManager.WinUI.Helpers;
using MiManager.WinUI.Services;

namespace MiManager.WinUI.Views.Settings.Pages;

internal static class TouchpadPage
{
    public static SettingsPageView Build(SettingsContext ctx, Action rebuild, Window? ownerWindow = null)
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
        var mmCombo = ActionSlotHelper.BuildValueCombo(mmSizes, mm, x => $"{x} {Loc.T("settings.touchpad.deadzone.unit")}",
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
        var widthCombo = ActionSlotHelper.BuildValueCombo(edgeSizes, edgeMm, x => $"{x} {Loc.T("settings.touchpad.deadzone.unit")}",
            v => _ = ctx.Backend.ExecuteAsync(new SetTouchpadEdgeSlidersCommand(WidthMm: v)), cfg.TouchpadEdgeSlidersEnabled, () => suppressSync);

        var swipePresets = TouchpadContractPresets.EdgeSwipesPresets;
        int curSwipe = swipePresets.Contains(cfg.TouchpadEdgeSwipesPerRange) ? cfg.TouchpadEdgeSwipesPerRange : 2;
        int[] swipeVals = [.. swipePresets];
        var speedCombo = ActionSlotHelper.BuildValueCombo(swipeVals, curSwipe, p => Loc.T($"settings.touchpad.edges.speed.{p}"),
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

        var edgeChildren = new List<UIElement>
        {
            Win11Ui.ExpanderSubHeader(ForkLoc.T("ext.tp.edges.sub.behavior")),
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
            slideStrengthCombo = ActionSlotHelper.BuildValueCombo(slideVals, haptics.SlideStrength,
                v => slidePresets.Contains(v) ? Loc.T($"settings.touchpad.edges.haptics.strength.{v}") : Loc.T("settings.touchpad.pressure.custom", v),
                v => _ = ctx.Backend.ExecuteAsync(new SetTouchpadHapticsCommand(SlideStrength: v)), clicking, () => suppressSync);

            var stepPresets = TouchpadContractPresets.EdgeHapticsStepMsPresets;
            stepVals = stepPresets.Contains(cfg.TouchpadEdgeHapticsMs) ? [.. stepPresets] : [.. stepPresets.Append(cfg.TouchpadEdgeHapticsMs).Order()];
            stepCombo = ActionSlotHelper.BuildValueCombo(stepVals, cfg.TouchpadEdgeHapticsMs,
                v => stepPresets.Contains(v) ? Loc.T($"settings.touchpad.edges.haptics.step.{v}") : Loc.T("settings.touchpad.edges.haptics.step.custom", v),
                v => _ = ctx.Backend.ExecuteAsync(new SetTouchpadEdgeSlidersCommand(EdgeHapticsMs: v)), clicking, () => suppressSync);

            edgeChildren.Add(Win11Ui.ExpanderSubHeader(ForkLoc.T("ext.tp.edges.sub.haptics")));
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
            pressCombo = ActionSlotHelper.BuildValueCombo(pressVals, haptics.Pressure,
                v => pressPresets.Contains(v) ? Loc.T($"settings.touchpad.pressure.{v}") : Loc.T("settings.touchpad.pressure.custom", v),
                v => _ = ctx.Backend.ExecuteAsync(new SetTouchpadHapticsCommand(Pressure: v)), true, () => suppressSync);
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.touchpad.pressure"), Loc.T("settings.touchpad.pressure.desc"),
                pressCombo,
                FluentRegularIcon.TapDouble));
            stack.Children.Add(Win11Ui.Caption(Loc.T("settings.touchpad.haptics.note")));

            // Hard press
            stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.tp.heavy")));
            syncHeavyPress = ActionSlotHelper.AddActionSlot(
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

}

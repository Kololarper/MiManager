using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using XiControl.Contracts;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.SystemIntegration;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Settings.Pages;

internal static class TouchpadAndKeysPages
{
    public static UIElement BuildTouchpad(SettingsContext ctx, Action rebuild)
    {
        var snap = ctx.Store.Current;
        var cfg = snap.Config;
        var st = snap.State;
        var caps = snap.Capabilities;
        var stack = Win11Ui.CreatePageStack(Loc.T("settings.tab.touchpad"), Loc.T("settings.touchpad.sub"));

        // Touchpad Toggle Module + Keep Off
        var tpKeepSwitch = Win11Ui.Switch(cfg.TouchpadKeepOff,
            on => _ = ctx.Backend.ExecuteAsync(new SetTouchpadFeatureCommand(KeepOff: on)),
            cfg.TouchpadFeatureEnabled);
        SettingsExpanderControl? tpFeatureExpander = null;
        var tpOverrides = ctx.UiPrefs.Current.CapabilityOverrides;
        var (tpState, tpOverridden) = caps.ResolveFeature("TouchpadToggle", r => r.TouchpadToggle, tpOverrides);
        tpFeatureExpander = Win11Ui.ExpanderCard(
            Loc.T("settings.touchpad.feature"),
            Loc.T("settings.touchpad.feature.desc"),
            Win11Ui.WithCapabilityIndicator(
                Win11Ui.Switch(cfg.TouchpadFeatureEnabled, on =>
                {
                    tpKeepSwitch.IsEnabled = on;
                    tpFeatureExpander?.SetExpanded(on);
                    _ = ctx.Backend.ExecuteAsync(new SetTouchpadFeatureCommand(Enabled: on));
                }),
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
        stack.Children.Add(Win11Ui.Card(
            ForkLoc.T("ext.tp.pinch"),
            ForkLoc.T("ext.tp.pinch.desc"),
            Win11Ui.WithCapabilityIndicator(
                Win11Ui.Switch(cfg.FiveFingerPinchScreenshot, on => _ = ctx.Backend.ExecuteAsync(new SetFiveFingerPinchCommand(on))),
                gesturesState,
                "Enhanced touchpad gestures are not supported on this touchpad.",
                gesturesOverridden),
            FluentRegularIcon.Screenshot));

        // Bottom dead zone (SettingsExpander)
        int mm = TouchpadContractPresets.NormalizeDeadZoneMm(cfg.TouchpadDeadZoneMm);
        var mmPresets = TouchpadContractPresets.DeadZonePresetsMm;
        int[] mmSizes = mmPresets.Contains(mm) ? [.. mmPresets] : [.. mmPresets.Append(mm).Order()];
        var mmCombo = BuildValueCombo(mmSizes, mm, x => $"{x} {Loc.T("settings.touchpad.deadzone.unit")}",
            v => _ = ctx.Backend.ExecuteAsync(new SetTouchpadDeadZoneCommand(SizeMm: v)), cfg.TouchpadDeadZoneEnabled);

        SettingsExpanderControl? deadExpander = null;
        deadExpander = Win11Ui.ExpanderCard(
            Loc.T("settings.touchpad.deadzone"),
            Loc.T("settings.touchpad.deadzone.desc"),
            Win11Ui.Switch(cfg.TouchpadDeadZoneEnabled, on =>
            {
                mmCombo.IsEnabled = on;
                deadExpander?.SetExpanded(on);
                _ = ctx.Backend.ExecuteAsync(new SetTouchpadDeadZoneCommand(Enabled: on));
            }),
            [Win11Ui.ChildCard(Loc.T("settings.touchpad.deadzone.size"), Loc.T("settings.touchpad.deadzone.size.desc"), mmCombo)],
            FluentRegularIcon.CursorClick,
            isExpanded: cfg.TouchpadDeadZoneEnabled);
        stack.Children.Add(deadExpander);
        stack.Children.Add(Win11Ui.Caption(Loc.T("settings.touchpad.deadzone.note")));

        if (caps.PrecisionTouchpadAapDisabled == true)
            stack.Children.Add(Win11Ui.Note(Loc.T("settings.touchpad.deadzone.aap"), InfoBarSeverity.Warning));

        // Edge sliders
        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.touchpad.edges")));
        var haptics = st.TouchpadHaptics;

        int edgeMm = TouchpadContractPresets.NormalizeEdgeWidthMm(cfg.TouchpadEdgeWidthMm);
        var edgePresets = TouchpadContractPresets.EdgeWidthPresetsMm;
        int[] edgeSizes = edgePresets.Contains(edgeMm) ? [.. edgePresets] : [.. edgePresets.Append(edgeMm).Order()];
        var widthCombo = BuildValueCombo(edgeSizes, edgeMm, x => $"{x} {Loc.T("settings.touchpad.deadzone.unit")}",
            v => _ = ctx.Backend.ExecuteAsync(new SetTouchpadEdgeSlidersCommand(WidthMm: v)), cfg.TouchpadEdgeSlidersEnabled);

        var swipePresets = TouchpadContractPresets.EdgeSwipesPresets;
        int curSwipe = swipePresets.Contains(cfg.TouchpadEdgeSwipesPerRange) ? cfg.TouchpadEdgeSwipesPerRange : 2;
        var speedCombo = BuildValueCombo([.. swipePresets], curSwipe, p => Loc.T($"settings.touchpad.edges.speed.{p}"),
            v => _ = ctx.Backend.ExecuteAsync(new SetTouchpadEdgeSlidersCommand(SwipesPerRange: v)), cfg.TouchpadEdgeSlidersEnabled);
        var swapSwitch = Win11Ui.Switch(cfg.TouchpadEdgeSwap,
            on => _ = ctx.Backend.ExecuteAsync(new SetTouchpadEdgeSlidersCommand(Swap: on)), cfg.TouchpadEdgeSlidersEnabled);
        var levelSwitch = Win11Ui.Switch(cfg.TouchpadEdgeLevelOsd,
            on => _ = ctx.Backend.ExecuteAsync(new SetTouchpadEdgeSlidersCommand(ShowLevelOsd: on)), cfg.TouchpadEdgeSlidersEnabled);

        var modCombo = new ComboBox { MinWidth = 170, IsEnabled = cfg.TouchpadEdgeSlidersEnabled };
        string[] modKeys = ["none", "ctrl", "shift", "alt"];
        string[] modLabels = ["None (Always on)", "Ctrl", "Shift", "Alt"];
        for (int i = 0; i < modLabels.Length; i++) modCombo.Items.Add(modLabels[i]);
        int curModIdx = Array.FindIndex(modKeys, k => string.Equals(k, cfg.TouchpadEdgeSliderModifier, StringComparison.OrdinalIgnoreCase));
        modCombo.SelectedIndex = curModIdx >= 0 ? curModIdx : 0;
        modCombo.SelectionChanged += (_, _) =>
        {
            if (modCombo.SelectedIndex < 0 || modCombo.SelectedIndex >= modKeys.Length) return;
            string chosen = modKeys[modCombo.SelectedIndex];
            string liveCurrent = ctx.Store.Current.Config.TouchpadEdgeSliderModifier ?? "none";
            if (string.Equals(chosen, liveCurrent, StringComparison.OrdinalIgnoreCase)) return;
            _ = ctx.Backend.ExecuteAsync(new SetTouchpadEdgeSlidersCommand(Modifier: chosen));
        };

        var edgeChildren = new List<UIElement>
        {
            Win11Ui.ChildCard(
                "Activation key",
                "Require holding a key to slide. Restores the full touchpad for normal mousing and freezes the cursor while sliding (Ctrl/Shift avoid menu-bar focus).",
                modCombo),
            Win11Ui.ChildCard(Loc.T("settings.touchpad.edges.size"), Loc.T("settings.touchpad.edges.size.desc"), widthCombo),
            Win11Ui.ChildCard(Loc.T("settings.touchpad.edges.speed"), Loc.T("settings.touchpad.edges.speed.desc"), speedCombo),
            Win11Ui.ChildCard(Loc.T("settings.touchpad.edges.swap"), Loc.T("settings.touchpad.edges.swap.desc"), swapSwitch),
            Win11Ui.ChildCard(Loc.T("settings.touchpad.edges.osd"), Loc.T("settings.touchpad.edges.osd.desc"), levelSwitch),
        };

        if (haptics is not null)
        {
            bool clicking = cfg.TouchpadEdgeSlidersEnabled && cfg.TouchpadEdgeHapticsEnabled;
            var slidePresets = TouchpadContractPresets.SlideStrengthPresets;
            int[] slideVals = slidePresets.Contains(haptics.SlideStrength) ? [.. slidePresets] : [.. slidePresets.Append(haptics.SlideStrength).Order()];
            var slideStrengthCombo = BuildValueCombo(slideVals, haptics.SlideStrength,
                v => slidePresets.Contains(v) ? Loc.T($"settings.touchpad.edges.haptics.strength.{v}") : Loc.T("settings.touchpad.pressure.custom", v),
                v => _ = ctx.Backend.ExecuteAsync(new SetTouchpadHapticsCommand(SlideStrength: v)), clicking);

            var stepPresets = TouchpadContractPresets.EdgeHapticsStepMsPresets;
            int[] stepVals = stepPresets.Contains(cfg.TouchpadEdgeHapticsMs) ? [.. stepPresets] : [.. stepPresets.Append(cfg.TouchpadEdgeHapticsMs).Order()];
            var stepCombo = BuildValueCombo(stepVals, cfg.TouchpadEdgeHapticsMs,
                v => stepPresets.Contains(v) ? Loc.T($"settings.touchpad.edges.haptics.step.{v}") : Loc.T("settings.touchpad.edges.haptics.step.custom", v),
                v => _ = ctx.Backend.ExecuteAsync(new SetTouchpadEdgeSlidersCommand(EdgeHapticsMs: v)), clicking);

            edgeChildren.Add(Win11Ui.ChildCard(Loc.T("settings.touchpad.edges.haptics"), Loc.T("settings.touchpad.edges.haptics.desc"),
                Win11Ui.Switch(cfg.TouchpadEdgeHapticsEnabled, on =>
                {
                    _ = Task.Run(async () =>
                    {
                        await ctx.Backend.ExecuteAsync(new SetTouchpadEdgeSlidersCommand(EdgeHaptics: on)).ConfigureAwait(false);
                        stack.DispatcherQueue.TryEnqueue(() => rebuild());
                    });
                }, cfg.TouchpadEdgeSlidersEnabled)));
            edgeChildren.Add(Win11Ui.ChildCard(Loc.T("settings.touchpad.edges.haptics.strength"), Loc.T("settings.touchpad.edges.haptics.strength.desc"), slideStrengthCombo));
            edgeChildren.Add(Win11Ui.ChildCard(Loc.T("settings.touchpad.edges.haptics.step"), Loc.T("settings.touchpad.edges.haptics.step.desc"), stepCombo));
        }

        stack.Children.Add(Win11Ui.ExpanderCard(
            Loc.T("settings.touchpad.edges"),
            Loc.T("settings.touchpad.edges.desc"),
            Win11Ui.WithCapabilityIndicator(
                Win11Ui.Switch(cfg.TouchpadEdgeSlidersEnabled, on =>
                {
                    _ = Task.Run(async () =>
                    {
                        await ctx.Backend.ExecuteAsync(new SetTouchpadEdgeSlidersCommand(Enabled: on)).ConfigureAwait(false);
                        stack.DispatcherQueue.TryEnqueue(() => rebuild());
                    });
                }),
                gesturesState,
                "Touchpad edge sliders are not supported on this touchpad.",
                gesturesOverridden),
            edgeChildren,
            FluentRegularIcon.SlideSize,
            isExpanded: cfg.TouchpadEdgeSlidersEnabled));

        stack.Children.Add(Win11Ui.Caption(Loc.T("settings.touchpad.edges.note")));

        if (haptics is not null)
        {
            stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.touchpad.haptics")));
            var vibLevels = Enum.GetValues<HapticsVibration>();
            var vibCombo = new ComboBox { MinWidth = 180 };
            foreach (var l in vibLevels) vibCombo.Items.Add(Loc.T($"settings.touchpad.vibration.{l.ToString().ToLowerInvariant()}"));
            vibCombo.SelectedIndex = haptics.Vibration is { } cv ? Array.IndexOf(vibLevels, cv) : -1;
            vibCombo.SelectionChanged += (_, _) =>
            {
                if (vibCombo.SelectedIndex >= 0)
                    _ = ctx.Backend.ExecuteAsync(new SetTouchpadHapticsCommand(Vibration: vibLevels[vibCombo.SelectedIndex]));
            };
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.touchpad.vibration"), Loc.T("settings.touchpad.vibration.desc"), vibCombo, FluentRegularIcon.PhoneVibrate));

            var pressPresets = TouchpadContractPresets.PressurePresets;
            int[] pressVals = pressPresets.Contains(haptics.Pressure) ? [.. pressPresets] : [.. pressPresets.Append(haptics.Pressure).Order()];
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.touchpad.pressure"), Loc.T("settings.touchpad.pressure.desc"),
                BuildValueCombo(pressVals, haptics.Pressure,
                    v => pressPresets.Contains(v) ? Loc.T($"settings.touchpad.pressure.{v}") : Loc.T("settings.touchpad.pressure.custom", v),
                    v => _ = ctx.Backend.ExecuteAsync(new SetTouchpadHapticsCommand(Pressure: v)), true),
                FluentRegularIcon.TapDouble));
            stack.Children.Add(Win11Ui.Caption(Loc.T("settings.touchpad.haptics.note")));

            // Force press
            stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.touchpad.heavy")));
            AddActionSlot(
                stack,
                title: Loc.T("settings.touchpad.heavy.action"),
                desc: Loc.T("settings.touchpad.heavy.action.desc"),
                includeMouseClicks: true,
                getAction: () => ctx.Store.Current.Config.TouchpadHeavyPressAction,
                setAction: v => _ = ctx.Backend.ExecuteAsync(new SetTouchpadHeavyPressCommand(ActionId: v)),
                getCommand: () => ctx.Store.Current.Config.TouchpadHeavyPressCommand,
                setCommand: v => _ = ctx.Backend.ExecuteAsync(new SetTouchpadHeavyPressCommand(Command: v, UpdateCommand: true)),
                rebuild: rebuild,
                icon: FluentRegularIcon.Gesture);
            stack.Children.Add(Win11Ui.Caption(Loc.T("settings.touchpad.heavy.note")));
        }

        return stack;
    }

    public static UIElement BuildKeys(SettingsContext ctx, Action rebuild)
    {
        var stack = Win11Ui.CreatePageStack(Loc.T("settings.tab.keys"), Loc.T("settings.keys.sub"));

        void AddSlot(string titleKey, string descKey, KeySlot slot, Func<HardwareConfigSnapshot, string?> getAct, Func<HardwareConfigSnapshot, string?> getCmd, FluentRegularIcon icon) =>
            AddActionSlot(stack, Loc.T(titleKey), Loc.T(descKey), false,
                () => getAct(ctx.Store.Current.Config),
                v => _ = ctx.Backend.ExecuteAsync(new SetKeyBindingCommand(slot, ActionId: v)),
                () => getCmd(ctx.Store.Current.Config),
                v => _ = ctx.Backend.ExecuteAsync(new SetKeyBindingCommand(slot, Command: v, UpdateCommand: true)),
                rebuild, icon);

        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.keys.mi")));
        AddSlot("settings.key.mi.click", "settings.key.mi.click.desc", KeySlot.MiClick, c => c.MiClickAction, c => c.MiClickCommand, FluentRegularIcon.KeyCommand);
        AddSlot("settings.key.mi.double", "settings.key.mi.double.desc", KeySlot.MiDouble, c => c.MiDoubleAction, c => c.MiDoubleCommand, FluentRegularIcon.KeyCommand);
        AddSlot("settings.key.mi.hold", "settings.key.mi.hold.desc", KeySlot.MiHold, c => c.MiHoldAction, c => c.MiHoldCommand, FluentRegularIcon.KeyCommand);

        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.keys.other")));
        AddSlot("settings.key.settings", "settings.key.settings.desc", KeySlot.SettingsKey, c => c.SettingsKeyAction, c => c.SettingsKeyCommand, FluentRegularIcon.Settings);
        AddSlot("settings.key.ai", "settings.key.ai.desc", KeySlot.AiKey, c => c.AiKeyAction, c => c.AiKeyCommand, FluentRegularIcon.Sparkle);
        AddSlot("settings.key.proj", "settings.key.proj.desc", KeySlot.ProjectionKey, c => c.ProjKeyAction, c => c.ProjKeyCommand, FluentRegularIcon.Desktop);
        AddSlot("settings.key.copilot", "settings.key.copilot.desc", KeySlot.CopilotKey, c => c.CopilotKeyAction, c => c.CopilotKeyCommand, FluentRegularIcon.BotSparkle);

        return stack;
    }

    private static void AddActionSlot(
        StackPanel stack,
        string title,
        string desc,
        bool includeMouseClicks,
        Func<string?> getAction,
        Action<string> setAction,
        Func<string?> getCommand,
        Action<string?> setCommand,
        Action rebuild,
        FluentRegularIcon? icon = null)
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

        var combo = new ComboBox { MinWidth = 240 };
        foreach (var opt in options)
            combo.Items.Add(ForkLoc.T(opt.LabelKey));
        combo.SelectedIndex = idx;

        string prevId = options[idx].Id;
        bool prevNeedsCmd = options[idx].NeedsCommand;
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex < 0 || combo.SelectedIndex >= options.Count) return;
            var picked = options[combo.SelectedIndex];
            setAction(picked.Id);
            if (picked.NeedsCommand != prevNeedsCmd || (picked.NeedsCommand && picked.Id != prevId))
            {
                prevId = picked.Id;
                prevNeedsCmd = picked.NeedsCommand;
                rebuild();
            }
        };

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
            tf.LostFocus += (_, _) => setCommand(string.IsNullOrWhiteSpace(tf.Text) ? null : tf.Text.Trim());

            string childTitle = isHotkey ? ForkLoc.T("ext.action.hotkey.hint") : Loc.T("settings.key.command");
            string childDesc = isHotkey ? ForkLoc.T("ext.action.hotkey.desc") : ForkLoc.T("ext.action.command.desc");

            if (icon is FluentRegularIcon regularIcon)
            {
                stack.Children.Add(Win11Ui.ExpanderCard(
                    title,
                    desc,
                    combo,
                    [Win11Ui.ChildCard(childTitle, childDesc, tf)],
                    regularIcon,
                    isExpanded: true));
            }
            else
            {
                stack.Children.Add(Win11Ui.ExpanderCard(
                    title,
                    desc,
                    combo,
                    [Win11Ui.ChildCard(childTitle, childDesc, tf)],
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
    }

    private static ComboBox BuildValueCombo(int[] values, int current, Func<int, string> format, Action<int> apply, bool enabled)
    {
        var combo = new ComboBox { MinWidth = 160, IsEnabled = enabled };
        foreach (int v in values) combo.Items.Add(format(v));
        combo.SelectedIndex = Math.Max(0, Array.IndexOf(values, current));
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex >= 0) apply(values[combo.SelectedIndex]);
        };
        return combo;
    }
}

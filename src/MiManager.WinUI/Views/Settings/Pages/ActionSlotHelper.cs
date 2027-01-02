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
internal static class ActionSlotHelper
{
    public static Action<string?, string?> AddActionSlot(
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

    public static ComboBox BuildValueCombo(int[] values, int current, Func<int, string> format, Action<int> apply, bool enabled, Func<bool> isSuppressed)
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

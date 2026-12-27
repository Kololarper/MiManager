using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using XiControl.Contracts;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.Ui;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Settings.Pages;

internal static class OsdSettingsPage
{
    private static readonly int[] OsdDurations = [1000, 1500, 2000, 2800, 4000, 6000];

    public static UIElement Build(SettingsContext ctx)
    {
        var cfg = ctx.Store.Current.Config;
        var stack = Win11Ui.CreatePageStack(Loc.T("settings.tab.osd"), Loc.T("settings.osd.sub"));

        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.osd.look")));
        stack.Children.Add(Win11Ui.Card(
            Loc.T("settings.osd.position"),
            Loc.T("settings.osd.position.desc"),
            new OsdPositionPickerControl(cfg.OsdPosition, pos => _ = ctx.Backend.ExecuteAsync(new SetOsdPreferencesCommand(Position: pos))),
            FluentRegularIcon.Alert));

        int[] durItems = OsdDurations.Contains(cfg.OsdDurationMs) ? OsdDurations : [.. OsdDurations.Append(cfg.OsdDurationMs).Order()];
        var durCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
        foreach (int ms in durItems) durCombo.Items.Add(Loc.T("settings.osd.duration.sec", ms / 1000.0));
        int durIdx = Array.IndexOf(durItems, cfg.OsdDurationMs);
        durCombo.SelectedIndex = durIdx < 0 ? Array.IndexOf(durItems, 2800) : durIdx;
        durCombo.SelectionChanged += (_, _) =>
        {
            if (durCombo.SelectedIndex >= 0)
                _ = ctx.Backend.ExecuteAsync(new SetOsdPreferencesCommand(DurationMs: durItems[durCombo.SelectedIndex]));
        };
        stack.Children.Add(Win11Ui.Card(ForkLoc.T("ext.osd.duration"), Loc.T("settings.osd.duration.desc"), durCombo, FluentRegularIcon.Timer));

        int curTrans = OsdOpacity.Clamp(cfg.OsdTransparencyPercent);
        int[] steps = [.. Enumerable.Range(0, OsdOpacity.MaxPercent / 10 + 1).Select(i => i * 10)];
        int[] transItems = steps.Contains(curTrans) ? steps : [.. steps.Append(curTrans).Order()];
        var transCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
        foreach (int p in transItems)
            transCombo.Items.Add(p == 0 ? Loc.T("settings.osd.transparency.none") : $"{p}%");
        transCombo.SelectedIndex = Math.Max(0, Array.IndexOf(transItems, curTrans));
        transCombo.SelectionChanged += (_, _) =>
        {
            if (transCombo.SelectedIndex >= 0)
                _ = ctx.Backend.ExecuteAsync(new SetOsdPreferencesCommand(TransparencyPercent: transItems[transCombo.SelectedIndex]));
        };
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.osd.transparency"), Loc.T("settings.osd.transparency.desc"), transCombo, FluentRegularIcon.Eye));

        var previewBtn = new Button { Content = Loc.T("settings.osd.preview.btn") };
        previewBtn.Click += (_, _) => _ = ctx.Backend.ExecuteAsync(new PreviewOsdCommand());
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.osd.preview"), Loc.T("settings.osd.preview.desc"), previewBtn, FluentRegularIcon.Play));

        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.osd.locks")));
        stack.Children.Add(Win11Ui.Caption(Loc.T("settings.osd.locks.note")));

        void AddLockRow(LockOsd key, string titleKey) =>
            stack.Children.Add(Win11Ui.Card(Loc.T(titleKey), Loc.T(titleKey + ".desc"),
                Win11Ui.Switch(!cfg.HiddenLockOsds.Contains(key),
                    on => _ = ctx.Backend.ExecuteAsync(new SetOsdPreferencesCommand(ToggleLockKey: key, ShowLockOsd: on))),
                FluentRegularIcon.LockClosed));

        AddLockRow(LockOsd.CapsLock, "settings.osd.lock.caps");
        AddLockRow(LockOsd.NumLock, "settings.osd.lock.num");
        AddLockRow(LockOsd.FnLock, "settings.osd.lock.fn");
        AddLockRow(LockOsd.WinKeyLock, "settings.osd.lock.winkey");

        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.osd.more")));
        stack.Children.Add(Win11Ui.NavCard(
            ForkLoc.T("ext.osd.link.charger"),
            ForkLoc.T("ext.osd.link.charger.desc"),
            FluentRegularIcon.PlugConnected,
            () => ctx.Navigator.OpenSettings("battery")));
        stack.Children.Add(Win11Ui.NavCard(
            ForkLoc.T("ext.osd.link.edges"),
            ForkLoc.T("ext.osd.link.edges.desc"),
            FluentRegularIcon.SlideSize,
            () => ctx.Navigator.OpenSettings("touchpad")));

        return stack;
    }
}

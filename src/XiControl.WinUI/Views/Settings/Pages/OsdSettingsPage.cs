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
    private static readonly OsdPosition[] PrimaryPresets = [OsdPosition.Top, OsdPosition.Bottom, OsdPosition.Center];

    public static SettingsPageView Build(SettingsContext ctx)
    {
        var cfg = ctx.Store.Current.Config;
        var prefs = ctx.UiPrefs;
        var stack = Win11Ui.CreatePageStack(Loc.T("settings.tab.osd"), Loc.T("settings.osd.sub"));
        var dq = stack.DispatcherQueue;
        int disposed = 0;
        bool suppressSync = false;

        // 1. Placement, Appearance & Live Preview
        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.osd.look")));

        var posCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
        var comboPositions = new List<OsdPosition>(PrimaryPresets);
        bool suppressPosEvent = false;

        void PopulatePositionCombo(OsdPosition selected)
        {
            suppressPosEvent = true;
            comboPositions.Clear();
            comboPositions.AddRange(PrimaryPresets);
            if (!comboPositions.Contains(selected))
                comboPositions.Add(selected);

            posCombo.Items.Clear();
            foreach (var p in comboPositions)
                posCombo.Items.Add(Capitalize(Loc.T("settings.osd.position." + p.ToString().ToLowerInvariant())));
            posCombo.SelectedIndex = Math.Max(0, comboPositions.IndexOf(selected));
            suppressPosEvent = false;
        }

        PopulatePositionCombo(cfg.OsdPosition);
        posCombo.SelectionChanged += (_, _) =>
        {
            if (suppressPosEvent || posCombo.SelectedIndex < 0 || posCombo.SelectedIndex >= comboPositions.Count)
                return;
            var chosen = comboPositions[posCombo.SelectedIndex];
            _ = ctx.Backend.ExecuteAsync(new SetOsdPreferencesCommand(Position: chosen));
        };

        var legacyPicker = new OsdPositionPickerControl(cfg.OsdPosition, pos =>
        {
            PopulatePositionCombo(pos);
            _ = ctx.Backend.ExecuteAsync(new SetOsdPreferencesCommand(Position: pos));
        });

        stack.Children.Add(Win11Ui.ExpanderCard(
            Loc.T("settings.osd.position"),
            Loc.T("settings.osd.position.desc"),
            posCombo,
            [Win11Ui.ChildCard(ForkLoc.T("ext.osd.morepos"), null, legacyPicker)],
            FluentRegularIcon.Alert,
            isExpanded: false));

        // Target display (Active / Primary)
        string[] monValues = ["active", "primary"];
        var monCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
        monCombo.Items.Add(ForkLoc.T("ext.osd.monitor.active"));
        monCombo.Items.Add(ForkLoc.T("ext.osd.monitor.primary"));
        monCombo.SelectedIndex = string.Equals(prefs.OsdMonitorMode, "primary", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        monCombo.SelectionChanged += (_, _) =>
        {
            if (monCombo.SelectedIndex >= 0)
                prefs.SetOsdMonitorMode(monValues[monCombo.SelectedIndex]);
        };
        stack.Children.Add(Win11Ui.Card(ForkLoc.T("ext.osd.monitor"), null, monCombo, FluentRegularIcon.Desktop));

        // Display duration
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

        // Shared theme (Quick Settings, Monitor & OSD)
        string?[] flyoutThemeValues = ["system", null, "light"];
        var themeCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
        themeCombo.Items.Add(Loc.T("theme.system"));
        themeCombo.Items.Add(Loc.T("theme.dark"));
        themeCombo.Items.Add(Loc.T("theme.light"));
        int curTheme = cfg.FlyoutTheme is null ? 1 : Array.IndexOf(flyoutThemeValues, cfg.FlyoutTheme.ToLowerInvariant());
        themeCombo.SelectedIndex = curTheme < 0 ? 1 : curTheme;
        themeCombo.SelectionChanged += (_, _) =>
        {
            if (themeCombo.SelectedIndex >= 0)
                _ = ctx.Backend.ExecuteAsync(new SetFlyoutThemeCommand(flyoutThemeValues[themeCombo.SelectedIndex]));
        };
        stack.Children.Add(Win11Ui.Card(ForkLoc.T("ext.pers.flyouttheme"), ForkLoc.T("ext.pers.flyouttheme.desc"), themeCombo, FluentRegularIcon.DarkTheme));

        // Transparency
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

        // Clear, labeled live preview buttons (4-column grid never overflows across 18 languages)
        var previewGrid = new Grid { ColumnSpacing = 6, Margin = new Thickness(0, -2, 0, 2) };
        for (int i = 0; i < 4; i++)
            previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Button MakePreviewBtn(int col, string label, Action onClick)
        {
            var btn = new Button
            {
                Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 6, 8, 6),
            };
            ToolTipService.SetToolTip(btn, label);
            btn.Click += (_, _) => onClick();
            Grid.SetColumn(btn, col);
            previewGrid.Children.Add(btn);
            return btn;
        }

        MakePreviewBtn(0, Loc.T("osd.capslock"), () => _ = ctx.Backend.ExecuteAsync(new PreviewOsdCommand()));
        MakePreviewBtn(1, Loc.T("settings.bright.group"), () => ctx.Navigator.PreviewSliderOsd(EdgeLevel.Brightness, 70));
        MakePreviewBtn(2, ForkLoc.T("ext.settings.volume"), () => ctx.Navigator.PreviewSliderOsd(EdgeLevel.Volume, 45));
        MakePreviewBtn(3, Loc.T("osd.backlight"), () => ctx.Navigator.FlashSimulatedOsd(OsdKind.Backlight, Loc.T("osd.backlight"), "100%"));

        stack.Children.Add(Win11Ui.Card(
            Loc.T("settings.osd.preview"),
            Loc.T("settings.osd.preview.desc"),
            rightControl: null,
            FluentRegularIcon.Play));
        stack.Children.Add(previewGrid);

        // 2. What to show (collapsed groups keep the page calm and scannable)
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.osd.categories")));

        var catSwitches = new Dictionary<string, ToggleSwitch>(StringComparer.OrdinalIgnoreCase);
        UIElement MakeCategorySwitch(string id)
        {
            var sw = Win11Ui.Switch(prefs.IsOsdCategoryEnabled(id), on =>
            {
                if (!suppressSync) prefs.SetOsdCategoryEnabled(id, on);
            });
            catSwitches[id] = sw;
            return sw;
        }

        // Levels (Brightness, Volume, Keyboard Backlight)
        stack.Children.Add(Win11Ui.Card(ForkLoc.T("ext.osd.cat.levels"), null, MakeCategorySwitch("levels"), FluentRegularIcon.SlideSize));

        // Lock keys grouped neatly inside one expander (all 5 lock keys + external keyboard watcher)
        var lockChildren = new List<UIElement>();
        var localHiddenLocks = new HashSet<LockOsd>(cfg.HiddenLockOsds);
        bool localScrollEnabled = prefs.OsdScrollLockEnabled;

        int CountEnabledLocks()
        {
            int n = localScrollEnabled ? 1 : 0;
            foreach (var k in new[] { LockOsd.CapsLock, LockOsd.NumLock, LockOsd.FnLock, LockOsd.WinKeyLock })
                if (!localHiddenLocks.Contains(k)) n++;
            return n;
        }

        var lockCountText = new TextBlock
        {
            Text = $"{CountEnabledLocks()} / 5",
            FontSize = 12,
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var lockSwitches = new Dictionary<LockOsd, ToggleSwitch>();
        UIElement MakeLockChild(LockOsd key, string titleKey)
        {
            var sw = Win11Ui.Switch(!localHiddenLocks.Contains(key), on =>
            {
                if (suppressSync) return;
                if (on) localHiddenLocks.Remove(key); else localHiddenLocks.Add(key);
                lockCountText.Text = $"{CountEnabledLocks()} / 5";
                _ = ctx.Backend.ExecuteAsync(new SetOsdPreferencesCommand(ToggleLockKey: key, ShowLockOsd: on));
            });
            lockSwitches[key] = sw;
            return Win11Ui.ChildCard(Loc.T(titleKey), Loc.T(titleKey + ".desc"), sw);
        }

        lockChildren.Add(MakeLockChild(LockOsd.CapsLock, "settings.osd.lock.caps"));
        lockChildren.Add(MakeLockChild(LockOsd.NumLock, "settings.osd.lock.num"));
        var scrollSwitch = Win11Ui.Switch(localScrollEnabled, on =>
        {
            if (suppressSync) return;
            localScrollEnabled = on;
            lockCountText.Text = $"{CountEnabledLocks()} / 5";
            prefs.SetOsdScrollLockEnabled(on);
        });
        lockChildren.Add(Win11Ui.ChildCard(ForkLoc.T("ext.osd.scrolllock"), null, scrollSwitch));
        lockChildren.Add(MakeLockChild(LockOsd.FnLock, "settings.osd.lock.fn"));
        lockChildren.Add(MakeLockChild(LockOsd.WinKeyLock, "settings.osd.lock.winkey"));
        var extLockSwitch = Win11Ui.Switch(prefs.OsdExternalLockWatcher, on => { if (!suppressSync) prefs.SetOsdExternalLockWatcher(on); });
        lockChildren.Add(Win11Ui.ChildCard(ForkLoc.T("ext.osd.extlocks"), null, extLockSwitch));

        stack.Children.Add(Win11Ui.ExpanderCard(
            ForkLoc.T("ext.osd.locks"),
            Loc.T("settings.osd.locks.note"),
            lockCountText,
            lockChildren,
            FluentRegularIcon.LockClosed,
            isExpanded: false));

        // Hardware toggles (with OS-wide mic mute watcher neatly tucked inside)
        var extMicSwitch = Win11Ui.Switch(prefs.OsdExternalMicWatcher, on => { if (!suppressSync) prefs.SetOsdExternalMicWatcher(on); });
        stack.Children.Add(Win11Ui.ExpanderCard(
            ForkLoc.T("ext.osd.cat.toggles"),
            null,
            MakeCategorySwitch("toggles"),
            [Win11Ui.ChildCard(ForkLoc.T("ext.osd.extmic"), null, extMicSwitch)],
            FluentRegularIcon.Apps,
            isExpanded: false));

        stack.Children.Add(Win11Ui.Card(ForkLoc.T("ext.osd.cat.modes"), null, MakeCategorySwitch("modes"), FluentRegularIcon.Gauge));
        stack.Children.Add(Win11Ui.Card(ForkLoc.T("ext.osd.cat.power"), null, MakeCategorySwitch("power"), FluentRegularIcon.BatteryCharge));
        stack.Children.Add(Win11Ui.Card(ForkLoc.T("ext.osd.cat.alerts"), null, MakeCategorySwitch("alerts"), FluentRegularIcon.Info));

        // 3. Related settings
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

        void OnStoreChanged(BackendSnapshot next, SnapshotChangeFlags flags)
        {
            if (Volatile.Read(ref disposed) != 0 || (flags & SnapshotChangeFlags.Config) == 0) return;
            dq.TryEnqueue(() =>
            {
                if (Volatile.Read(ref disposed) != 0) return;
                suppressSync = true;
                try
                {
                    var c = next.Config;
                    PopulatePositionCombo(c.OsdPosition);
                    int dIdx = Array.IndexOf(durItems, c.OsdDurationMs);
                    if (dIdx >= 0 && durCombo.SelectedIndex != dIdx) durCombo.SelectedIndex = dIdx;
                    int tIdx = c.FlyoutTheme is null ? 1 : Array.IndexOf(flyoutThemeValues, c.FlyoutTheme.ToLowerInvariant());
                    if (tIdx >= 0 && themeCombo.SelectedIndex != tIdx) themeCombo.SelectedIndex = tIdx;
                    int trIdx = Array.IndexOf(transItems, OsdOpacity.Clamp(c.OsdTransparencyPercent));
                    if (trIdx >= 0 && transCombo.SelectedIndex != trIdx) transCombo.SelectedIndex = trIdx;

                    localHiddenLocks.Clear();
                    foreach (var lk in c.HiddenLockOsds) localHiddenLocks.Add(lk);
                    foreach (var (lk, sw) in lockSwitches)
                        if (sw.Tag is Action<bool> setLk) setLk(!localHiddenLocks.Contains(lk));
                    lockCountText.Text = $"{CountEnabledLocks()} / 5";
                }
                finally { suppressSync = false; }
            });
        }

        void OnUiPrefsChanged(UiPreferencesSnapshot _)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            dq.TryEnqueue(() =>
            {
                if (Volatile.Read(ref disposed) != 0) return;
                suppressSync = true;
                try
                {
                    int mIdx = string.Equals(prefs.OsdMonitorMode, "primary", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                    if (monCombo.SelectedIndex != mIdx) monCombo.SelectedIndex = mIdx;
                    foreach (var (id, sw) in catSwitches)
                        if (sw.Tag is Action<bool> setCat) setCat(prefs.IsOsdCategoryEnabled(id));
                    localScrollEnabled = prefs.OsdScrollLockEnabled;
                    if (scrollSwitch.Tag is Action<bool> setScr) setScr(localScrollEnabled);
                    if (extLockSwitch.Tag is Action<bool> setEl) setEl(prefs.OsdExternalLockWatcher);
                    if (extMicSwitch.Tag is Action<bool> setEm) setEm(prefs.OsdExternalMicWatcher);
                    lockCountText.Text = $"{CountEnabledLocks()} / 5";
                }
                finally { suppressSync = false; }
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

    private static string Capitalize(string s) =>
        string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s[1..];
}

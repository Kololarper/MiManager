using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using XiControl.Contracts;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.Services;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Settings.Pages;

internal static class SystemHubPage
{
    public static UIElement Build(SettingsContext ctx, Action<string> navigate, Action rebuild)
    {
        var snap = ctx.Store.Current;
        var cfg = snap.Config;
        var st = snap.State;
        var prefs = ctx.UiPrefs.Current;
        var stack = Win11Ui.CreatePageStack(ForkLoc.T("ext.nav.system"), ForkLoc.T("ext.nav.system.sub"));

        // Startup & diagnostics
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.sec.startup")));
        bool autoStartUpdating = false;
        ToggleSwitch? autoStartSwitch = null;
        autoStartSwitch = Win11Ui.Switch(st.IsAutoStartEnabled, on =>
        {
            if (autoStartUpdating) return;
            _ = Task.Run(async () =>
            {
                await ctx.Backend.ExecuteAsync(new SetAutoStartCommand(on)).ConfigureAwait(false);
                bool actual = ctx.Store.Current.State.IsAutoStartEnabled;
                autoStartSwitch?.DispatcherQueue.TryEnqueue(() =>
                {
                    try
                    {
                        autoStartUpdating = true;
                        if (autoStartSwitch.Tag is Action<bool> setSilently) setSilently(actual);
                        else autoStartSwitch.IsOn = actual;
                    }
                    catch { /* unloaded */ }
                    finally { autoStartUpdating = false; }
                });
            });
        });

        stack.Children.Add(Win11Ui.Card(Loc.T("settings.autostart"), Loc.T("settings.autostart.desc"),
            autoStartSwitch, FluentRegularIcon.Power));
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.startmenu"), Loc.T("settings.startmenu.desc"),
            Win11Ui.Switch(st.IsStartMenuShortcutPresent, on => _ = ctx.Backend.ExecuteAsync(new SetStartMenuShortcutCommand(on))),
            FluentRegularIcon.Apps));
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.updates.check"), Loc.T("settings.updates.check.desc"),
            Win11Ui.Switch(cfg.CheckUpdatesEnabled, on => ctx.Updates.SetCheckUpdatesEnabled(on)),
            FluentRegularIcon.ArrowSync));
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.log"), Loc.T("settings.log.desc"),
            Win11Ui.Switch(cfg.DiagnosticLoggingEnabled, on => _ = ctx.Backend.ExecuteAsync(new SetDiagnosticLoggingCommand(on))),
            FluentRegularIcon.DocumentText));

        // Optional hardware & Quick Share modules
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.sec.modules")));
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.owl.feature"), Loc.T("settings.owl.feature.desc"),
            Win11Ui.Switch(cfg.OwlFeatureEnabled, on => _ = ctx.Backend.ExecuteAsync(new SetOwlFeatureCommand(on))),
            FluentRegularIcon.WeatherMoon));

        var qsResult = QuickShareHelper.Detect();
        var qsActive = qsResult.ResolveActive(prefs.QuickShareProvider);
        string qsStatusDesc = qsActive is not null
            ? (qsActive.Version is not null
                ? $"{ForkLoc.T(qsActive.Provider == QuickShareProvider.SamsungQuickShare ? "ext.qs.samsung" : "ext.qs.google")} · v{qsActive.Version}"
                : ForkLoc.T(qsActive.Provider == QuickShareProvider.SamsungQuickShare ? "ext.qs.samsung" : "ext.qs.google"))
            : ForkLoc.T("ext.qs.notinstalled");

        var qsToggle = Win11Ui.Switch(prefs.QuickShareTileVisible, on =>
        {
            ctx.UiPrefs.SetQuickShareTileVisible(on);
            ctx.Navigator.ReloadQuickPanelLayout();
        });

        if (qsResult.HasBoth || !qsResult.HasAny)
        {
            var qsChildren = new List<UIElement>();
            if (qsResult.HasBoth)
            {
                var provCombo = new ComboBox { MinWidth = 190 };
                provCombo.Items.Add(ForkLoc.T("ext.qs.google"));
                provCombo.Items.Add(ForkLoc.T("ext.qs.samsung"));
                provCombo.SelectedIndex = string.Equals(prefs.QuickShareProvider, "samsung", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                provCombo.SelectionChanged += (_, _) =>
                {
                    ctx.UiPrefs.SetQuickShareProvider(provCombo.SelectedIndex == 1 ? "samsung" : "google");
                    ctx.Navigator.ReloadQuickPanelLayout();
                    rebuild();
                };
                qsChildren.Add(Win11Ui.ChildCard(ForkLoc.T("ext.qs.provider"), ForkLoc.T("ext.qs.provider.desc"), provCombo));
            }
            if (!qsResult.HasAny)
            {
                var dlBtn = new Button { Content = ForkLoc.T("ext.qs.download") };
                dlBtn.Click += (_, _) => DesktopLaunchService.OpenUrl(QuickShareHelper.OfficialDownloadUrl);
                qsChildren.Add(Win11Ui.ChildCard(ForkLoc.T("ext.qp.mod.quickshare.get"), ForkLoc.T("ext.qs.notinstalled"), dlBtn));
            }

            stack.Children.Add(Win11Ui.ExpanderCard(
                ForkLoc.T("ext.qp.mod.quickshare"),
                $"{qsStatusDesc} · {ForkLoc.T("ext.qs.toggle.desc")}",
                qsToggle,
                qsChildren,
                FluentRegularIcon.Share,
                isExpanded: true));
        }
        else
        {
            stack.Children.Add(Win11Ui.Card(
                ForkLoc.T("ext.qp.mod.quickshare"),
                $"{qsStatusDesc} · {ForkLoc.T("ext.qs.toggle.desc")}",
                qsToggle,
                FluentRegularIcon.Share));
        }

        var tsKeepSwitch = Win11Ui.Switch(cfg.TouchscreenKeepOff,
            on => _ = ctx.Backend.ExecuteAsync(new SetTouchscreenFeatureCommand(KeepOff: on)),
            cfg.TouchscreenFeatureEnabled);
        SettingsExpanderControl? tsExpander = null;
        tsExpander = Win11Ui.ExpanderCard(
            Loc.T("settings.touchscreen.feature"),
            Loc.T("settings.touchscreen.feature.desc"),
            Win11Ui.Switch(cfg.TouchscreenFeatureEnabled, on =>
            {
                tsKeepSwitch.IsEnabled = on;
                tsExpander?.SetExpanded(on);
                _ = ctx.Backend.ExecuteAsync(new SetTouchscreenFeatureCommand(Enabled: on));
            }),
            [Win11Ui.ChildCard(Loc.T("settings.keepoff"), Loc.T("settings.keepoff.note"), tsKeepSwitch)],
            FluentRegularIcon.Tablet,
            isExpanded: cfg.TouchscreenFeatureEnabled);
        stack.Children.Add(tsExpander);

        // Drivers & OEM Services
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.sec.advanced")));
        stack.Children.Add(Win11Ui.NavCard(
            Loc.T("settings.tab.drivers"),
            Loc.T("settings.drivers.sub"),
            FluentRegularIcon.WrenchScrewdriver,
            () => navigate("drivers"),
            Win11Ui.ValueText(DriversPage.FormatStatusText(ctx.Drivers.Current))));

        // Reset & recovery (Phase 5)
        stack.Children.Add(Win11Ui.SectionHeader("Reset"));
        bool resetArmed = false;
        var resetBtn = new Button { Content = "Reset all settings" };
        var resetTimer = resetBtn.DispatcherQueue.CreateTimer();
        resetTimer.Interval = TimeSpan.FromSeconds(5);
        resetTimer.IsRepeating = false;
        resetTimer.Tick += (_, _) => { resetArmed = false; resetBtn.Content = "Reset all settings"; };
        resetBtn.Click += (_, _) =>
        {
            if (!resetArmed)
            {
                resetArmed = true;
                resetBtn.Content = "Confirm reset";
                resetTimer.Start();
                return;
            }
            resetTimer.Stop();
            ConfigurationManager.ResetAllSettings(ctx.UiPrefs, includeDeveloperOverrides: true);
            ThemeService.NotifyAppThemeChanged();
            ctx.Navigator.ReloadQuickPanelLayout();
            rebuild();
        };
        stack.Children.Add(Win11Ui.Card(
            "Reset all settings",
            "Restores preferences, Quick Settings & Homepage layouts, and Developer overrides to defaults. System recovery data is preserved.",
            resetBtn,
            FluentRegularIcon.ArrowReset));

        bool factoryArmed = false;
        var factoryBtn = new Button { Content = "Factory Reset" };
        var factoryTimer = factoryBtn.DispatcherQueue.CreateTimer();
        factoryTimer.Interval = TimeSpan.FromSeconds(5);
        factoryTimer.IsRepeating = false;
        factoryTimer.Tick += (_, _) => { factoryArmed = false; factoryBtn.Content = "Factory Reset"; };
        factoryBtn.Click += (_, _) =>
        {
            if (!factoryArmed)
            {
                factoryArmed = true;
                factoryBtn.Content = "Confirm Factory Reset";
                factoryTimer.Start();
                return;
            }
            factoryTimer.Stop();
            ConfigurationManager.FactoryResetUserData(ctx.UiPrefs);
            ThemeService.NotifyAppThemeChanged();
            ctx.Navigator.ReloadQuickPanelLayout();
            string setupExe = Path.Combine(AppContext.BaseDirectory, "MiManager-Setup.exe");
            if (File.Exists(setupExe))
                DesktopLaunchService.LaunchExecutable(setupExe);
            rebuild();
        };
        stack.Children.Add(Win11Ui.Card(
            "Factory Reset",
            "Resets user customisation and clears cached capabilities without reinstalling. Keeps system recovery intact until safely restored.",
            factoryBtn,
            FluentRegularIcon.Power));

        return stack;
    }
}

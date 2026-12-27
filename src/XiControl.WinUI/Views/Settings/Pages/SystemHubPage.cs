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
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.startmenu"), ForkLoc.T("ext.sys.startmenu.desc"),
            Win11Ui.Switch(st.IsStartMenuShortcutPresent, on => _ = ctx.Backend.ExecuteAsync(new SetStartMenuShortcutCommand(on))),
            FluentRegularIcon.Apps));
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.log"), Loc.T("settings.log.desc"),
            Win11Ui.Switch(cfg.DiagnosticLoggingEnabled, on => _ = ctx.Backend.ExecuteAsync(new SetDiagnosticLoggingCommand(on))),
            FluentRegularIcon.DocumentText));

        // Drivers & OEM Services
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.sec.advanced")));
        stack.Children.Add(Win11Ui.NavCard(
            Loc.T("settings.tab.drivers"),
            Loc.T("settings.drivers.sub"),
            FluentRegularIcon.WrenchScrewdriver,
            () => navigate("drivers"),
            Win11Ui.ValueText(DriversPage.FormatStatusText(ctx.Drivers.Current))));

        // Reset & recovery (localized ContentDialog confirmations)
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.sys.reset.group")));
        var resetBtn = new Button { Content = ForkLoc.T("ext.sys.reset.btn") };
        resetBtn.Click += async (_, _) =>
        {
            if (stack.XamlRoot is null) return;
            var dlg = new ContentDialog
            {
                XamlRoot = stack.XamlRoot,
                Title = ForkLoc.T("ext.sys.reset.confirm.title"),
                Content = new TextBlock { Text = ForkLoc.T("ext.sys.reset.confirm.body"), TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = ForkLoc.T("ext.sys.reset.btn"),
                CloseButtonText = ForkLoc.T("ext.sys.cancel"),
                DefaultButton = ContentDialogButton.Close,
                RequestedTheme = stack.ActualTheme,
            };
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
            ConfigurationManager.ResetAllSettings(ctx.UiPrefs, includeDeveloperOverrides: true);
            ThemeService.NotifyAppThemeChanged();
            ctx.Navigator.ReloadQuickPanelLayout();
            rebuild();
        };
        stack.Children.Add(Win11Ui.Card(
            ForkLoc.T("ext.sys.reset.title"),
            ForkLoc.T("ext.sys.reset.desc"),
            resetBtn,
            FluentRegularIcon.ArrowReset));

        var factoryBtn = new Button { Content = ForkLoc.T("ext.sys.factory.btn") };
        factoryBtn.Click += async (_, _) =>
        {
            if (stack.XamlRoot is null) return;
            var dlg = new ContentDialog
            {
                XamlRoot = stack.XamlRoot,
                Title = ForkLoc.T("ext.sys.factory.confirm.title"),
                Content = new TextBlock { Text = ForkLoc.T("ext.sys.factory.confirm.body"), TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = ForkLoc.T("ext.sys.factory.btn"),
                CloseButtonText = ForkLoc.T("ext.sys.cancel"),
                DefaultButton = ContentDialogButton.Close,
                RequestedTheme = stack.ActualTheme,
            };
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
            ConfigurationManager.FactoryResetUserData(ctx.UiPrefs);
            ThemeService.NotifyAppThemeChanged();
            ctx.Navigator.ReloadQuickPanelLayout();
            string setupExe = Path.Combine(AppContext.BaseDirectory, "MiManager-Setup.exe");
            if (File.Exists(setupExe))
                DesktopLaunchService.LaunchExecutable(setupExe);
            rebuild();
        };
        stack.Children.Add(Win11Ui.Card(
            ForkLoc.T("ext.sys.factory.title"),
            ForkLoc.T("ext.sys.factory.desc"),
            factoryBtn,
            FluentRegularIcon.Power));

        return stack;
    }
}

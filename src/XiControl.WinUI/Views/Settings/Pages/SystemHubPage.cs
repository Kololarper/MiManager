using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using XiControl.Contracts;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.Services;
using XiControl.SystemIntegration;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Settings.Pages;

internal static class SystemHubPage
{
    public static SettingsPageView Build(SettingsContext ctx, Action<string> navigate, Action rebuild)
    {
        var snap = ctx.Store.Current;
        var cfg = snap.Config;
        var st = snap.State;
        var stack = Win11Ui.CreatePageStack(ForkLoc.T("ext.nav.system"), ForkLoc.T("ext.nav.system.sub"));
        var dq = stack.DispatcherQueue;
        int disposed = 0;

        // Startup & diagnostics
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.sec.startup")));
        bool autoStartUpdating = false;
        bool hwOnlyUpdating = false;
        ToggleSwitch? autoStartSwitch = null;
        ToggleSwitch? hwOnlySwitch = null;

        void SyncAutoStartSwitches(bool enabled, bool hardwareOnly)
        {
            try
            {
                autoStartUpdating = true;
                if (autoStartSwitch?.Tag is Action<bool> setAuto) setAuto(enabled);
                else if (autoStartSwitch is not null) autoStartSwitch.IsOn = enabled;

                hwOnlyUpdating = true;
                if (hwOnlySwitch?.Tag is Action<bool> setHw) setHw(hardwareOnly);
                else if (hwOnlySwitch is not null) hwOnlySwitch.IsOn = hardwareOnly;
                if (hwOnlySwitch is not null) hwOnlySwitch.IsEnabled = enabled;
            }
            catch { /* unloaded */ }
            finally
            {
                autoStartUpdating = false;
                hwOnlyUpdating = false;
            }
        }

        autoStartSwitch = Win11Ui.Switch(st.IsAutoStartEnabled, on =>
        {
            if (autoStartUpdating) return;
            bool hwOnly = hwOnlySwitch?.IsOn ?? st.IsAutoStartHardwareOnly;
            _ = Task.Run(async () =>
            {
                await ctx.Backend.ExecuteAsync(new SetAutoStartCommand(on, hwOnly)).ConfigureAwait(false);
                var cur = ctx.Store.Current.State;
                autoStartSwitch?.DispatcherQueue.TryEnqueue(() =>
                {
                    if (Volatile.Read(ref disposed) != 0) return;
                    SyncAutoStartSwitches(cur.IsAutoStartEnabled, cur.IsAutoStartHardwareOnly);
                });
            });
        });

        hwOnlySwitch = Win11Ui.Switch(st.IsAutoStartHardwareOnly, hwOnly =>
        {
            if (hwOnlyUpdating) return;
            bool enabled = autoStartSwitch?.IsOn ?? st.IsAutoStartEnabled;
            _ = Task.Run(async () =>
            {
                await ctx.Backend.ExecuteAsync(new SetAutoStartCommand(enabled, hwOnly)).ConfigureAwait(false);
                var cur = ctx.Store.Current.State;
                hwOnlySwitch?.DispatcherQueue.TryEnqueue(() =>
                {
                    if (Volatile.Read(ref disposed) != 0) return;
                    SyncAutoStartSwitches(cur.IsAutoStartEnabled, cur.IsAutoStartHardwareOnly);
                });
            });
        });
        hwOnlySwitch.IsEnabled = st.IsAutoStartEnabled;

        var startMenuSwitch = Win11Ui.Switch(st.IsStartMenuShortcutPresent, on => _ = ctx.Backend.ExecuteAsync(new SetStartMenuShortcutCommand(on)));
        var logSwitch = Win11Ui.Switch(cfg.DiagnosticLoggingEnabled, on => _ = ctx.Backend.ExecuteAsync(new SetDiagnosticLoggingCommand(on)));

        stack.Children.Add(Win11Ui.Card(ForkLoc.T("ext.sys.autostart.title"), ForkLoc.T("ext.sys.autostart.desc"),
            autoStartSwitch, FluentRegularIcon.Power));
        var hwOnlyCard = Win11Ui.Card(ForkLoc.T("ext.sys.autostart.hwonly"), ForkLoc.T("ext.sys.autostart.hwonly.desc"),
            hwOnlySwitch, FluentRegularIcon.WrenchScrewdriver);
        hwOnlyCard.Margin = new Thickness(24, -4, 0, 0);
        stack.Children.Add(hwOnlyCard);
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.startmenu"), ForkLoc.T("ext.sys.startmenu.desc"),
            startMenuSwitch,
            FluentRegularIcon.Apps));
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.log"), Loc.T("settings.log.desc"),
            logSwitch,
            FluentRegularIcon.DocumentText));

        // Drivers & OEM Services
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.sec.advanced")));
        var driversStatusText = Win11Ui.ValueText(DriversPage.FormatStatusText(ctx.Drivers.Current));
        stack.Children.Add(Win11Ui.NavCard(
            Loc.T("settings.tab.drivers"),
            Loc.T("settings.drivers.sub"),
            FluentRegularIcon.WrenchScrewdriver,
            () => navigate("drivers"),
            driversStatusText));

        void OnStoreChanged(BackendSnapshot next, SnapshotChangeFlags flags)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            if ((flags & (SnapshotChangeFlags.State | SnapshotChangeFlags.Config)) == 0) return;
            dq.TryEnqueue(() =>
            {
                if (Volatile.Read(ref disposed) != 0) return;
                if (!autoStartUpdating && !hwOnlyUpdating)
                    SyncAutoStartSwitches(next.State.IsAutoStartEnabled, next.State.IsAutoStartHardwareOnly);
                if (startMenuSwitch.Tag is Action<bool> setSm)
                    setSm(next.State.IsStartMenuShortcutPresent);
                if (logSwitch.Tag is Action<bool> setLog)
                    setLog(next.Config.DiagnosticLoggingEnabled);
            });
        }

        void OnDriversChanged(DriverCheckResult r)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            dq.TryEnqueue(() =>
            {
                if (Volatile.Read(ref disposed) != 0) return;
                driversStatusText.Text = DriversPage.FormatStatusText(r);
            });
        }

        ctx.Store.Changed += OnStoreChanged;
        ctx.Drivers.Changed += OnDriversChanged;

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

        return new SettingsPageView(stack, new DisposableAction(() =>
        {
            Interlocked.Exchange(ref disposed, 1);
            ctx.Store.Changed -= OnStoreChanged;
            ctx.Drivers.Changed -= OnDriversChanged;
        }));
    }
}

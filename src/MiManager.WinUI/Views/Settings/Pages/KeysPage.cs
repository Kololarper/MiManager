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
internal static class KeysPage
{
    public static SettingsPageView Build(SettingsContext ctx, Action rebuild, Window? ownerWindow = null)
    {
        var stack = Win11Ui.CreatePageStack(Loc.T("settings.tab.keys"), ForkLoc.T("ext.keys.sub"));
        var dq = stack.DispatcherQueue;
        int disposed = 0;
        bool suppressSync = false;
        var slotSyncs = new List<Action<HardwareConfigSnapshot>>();

        void AddSlot(string titleKey, string descKey, KeySlot slot, Func<HardwareConfigSnapshot, string?> getAct, Func<HardwareConfigSnapshot, string?> getCmd, FluentRegularIcon icon)
        {
            var sync = ActionSlotHelper.AddActionSlot(stack, Loc.T(titleKey), Loc.T(descKey), false,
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

}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MiManager.Extensions;
using MiManager.Localization;
using MiManager.WinUI.Controls;
using MiManager.WinUI.Helpers;
using MiManager.WinUI.Services;

namespace MiManager.WinUI.Views.Settings.Pages;

internal static class OsdSettingsPage
{
    public static SettingsPageView Build(SettingsContext ctx)
    {
        var prefs = ctx.UiPrefs;
        var stack = Win11Ui.CreatePageStack(Loc.T("settings.tab.osd"), ForkLoc.T("ext.osd.simple.sub"));
        var dq = stack.DispatcherQueue;
        int disposed = 0;
        bool suppressSync = false;

        var typeSwitches = new Dictionary<string, ToggleSwitch>(StringComparer.OrdinalIgnoreCase);

        void SyncEnabledState(bool masterOn)
        {
            foreach (var sw in typeSwitches.Values)
                sw.IsEnabled = masterOn;
        }

        // Single master ON/OFF switch
        var masterSwitch = Win11Ui.Switch(prefs.OsdEnabled, on =>
        {
            if (suppressSync) return;
            prefs.SetOsdEnabled(on);
            SyncEnabledState(on);
        });
        stack.Children.Add(Win11Ui.Card(
            ForkLoc.T("ext.osd.master.title"),
            ForkLoc.T("ext.osd.master.desc"),
            masterSwitch,
            FluentRegularIcon.Alert));

        // Selective switches for each OSD type
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.osd.categories")));

        UIElement MakeTypeCard(string id, string label, FluentRegularIcon icon)
        {
            var sw = Win11Ui.Switch(prefs.IsOsdCategoryEnabled(id), on =>
            {
                if (!suppressSync) prefs.SetOsdCategoryEnabled(id, on);
            });
            sw.IsEnabled = prefs.OsdEnabled;
            typeSwitches[id] = sw;
            return Win11Ui.Card(label, null, sw, icon);
        }

        stack.Children.Add(MakeTypeCard("backlight", Loc.T("osd.backlight"), FluentRegularIcon.KeyboardBacklightHigh));
        stack.Children.Add(MakeTypeCard("capslock", Loc.T("osd.capslock"), FluentRegularIcon.LockClosed));
        stack.Children.Add(MakeTypeCard("numlock", Loc.T("osd.numlock"), FluentRegularIcon.NumberSymbol));
        stack.Children.Add(MakeTypeCard("scrolllock", ForkLoc.T("ext.osd.scrolllock"), FluentRegularIcon.LockClosed));
        stack.Children.Add(MakeTypeCard("fnlock", Loc.T("osd.fnlock"), FluentRegularIcon.KeyCommand));
        stack.Children.Add(MakeTypeCard("winkeylock", Loc.T("settings.osd.lock.winkey"), FluentRegularIcon.Desktop));
        stack.Children.Add(MakeTypeCard("mic", ForkLoc.T("ext.osd.type.mic"), FluentRegularIcon.Alert));
        stack.Children.Add(MakeTypeCard("touch", ForkLoc.T("ext.osd.type.touch"), FluentRegularIcon.Apps));
        stack.Children.Add(MakeTypeCard("modes", ForkLoc.T("ext.osd.cat.modes"), FluentRegularIcon.Gauge));
        stack.Children.Add(MakeTypeCard("power", ForkLoc.T("ext.osd.cat.power"), FluentRegularIcon.BatteryCharge));
        stack.Children.Add(MakeTypeCard("alerts", ForkLoc.T("ext.osd.cat.alerts"), FluentRegularIcon.Info));

        void OnUiPrefsChanged(UiPreferencesSnapshot _)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            dq.TryEnqueue(() =>
            {
                if (Volatile.Read(ref disposed) != 0) return;
                suppressSync = true;
                try
                {
                    if (masterSwitch.Tag is Action<bool> setMaster) setMaster(prefs.OsdEnabled);
                    foreach (var (id, sw) in typeSwitches)
                        if (sw.Tag is Action<bool> setType) setType(prefs.IsOsdCategoryEnabled(id));
                    SyncEnabledState(prefs.OsdEnabled);
                }
                finally { suppressSync = false; }
            });
        }

        ctx.UiPrefs.Changed += OnUiPrefsChanged;

        return new SettingsPageView(stack, new DisposableAction(() =>
        {
            Interlocked.Exchange(ref disposed, 1);
            ctx.UiPrefs.Changed -= OnUiPrefsChanged;
        }));
    }
}

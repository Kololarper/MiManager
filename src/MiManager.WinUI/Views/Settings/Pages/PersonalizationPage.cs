using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using MiManager.Contracts;
using MiManager.Diagnostics;
using MiManager.Extensions;
using MiManager.Localization;
using MiManager.Services;
using MiManager.WinUI.Controls;
using MiManager.WinUI.Helpers;
using MiManager.WinUI.Services;

namespace MiManager.WinUI.Views.Settings.Pages;

internal static class PersonalizationPage
{
    public static SettingsPageView Build(SettingsContext ctx, Action rebuild)
    {
        var snap = ctx.Store.Current;
        var cfg = snap.Config;
        var caps = snap.Capabilities;
        var prefs = ctx.UiPrefs.Current;
        var stack = Win11Ui.CreatePageStack(ForkLoc.T("ext.nav.personalization"), ForkLoc.T("ext.nav.personalization.sub"));
        var dq = stack.DispatcherQueue;
        int disposed = 0;
        bool suppressSync = false;

        // Appearance & Language
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.sec.appearance")));

        var langCombo = new ComboBox { MinWidth = Win11Ui.ComboWideWidth };
        LanguageOption[] langs = [];
        string lastLangKey = "";
        void PopulateLangs(CapabilitiesSnapshot c, string curCulture)
        {
            langs = c.AvailableLanguages
                .OrderBy(l => LanguageDisplayOrder(l.Culture))
                .ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            string key = string.Join("|", langs.Select(l => l.Culture));
            suppressSync = true;
            try
            {
                if (!string.Equals(key, lastLangKey, StringComparison.Ordinal))
                {
                    lastLangKey = key;
                    langCombo.Items.Clear();
                    foreach (var l in langs) langCombo.Items.Add(FormatLanguageLabel(l.Culture, l.Name));
                }
                int curIdx = 0;
                for (int i = 0; i < langs.Length; i++)
                    if (string.Equals(langs[i].Culture, curCulture, StringComparison.OrdinalIgnoreCase)) { curIdx = i; break; }
                if (langs.Length > 0 && langCombo.SelectedIndex != curIdx)
                    langCombo.SelectedIndex = curIdx;
            }
            finally { suppressSync = false; }
        }
        PopulateLangs(caps, cfg.Language);
        langCombo.SelectionChanged += (_, _) =>
        {
            if (suppressSync || langCombo.SelectedIndex < 0 || langCombo.SelectedIndex >= langs.Length) return;
            string code = langs[langCombo.SelectedIndex].Culture;
            Loc.Current = code;
            ctx.UiPrefs.SetCachedLanguage(code);
            _ = ctx.Backend.ExecuteAsync(new SetLanguageCommand(code));
            rebuild();
        };
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.language"), Loc.T("settings.language.desc"), langCombo, FluentRegularIcon.Globe));

        string[] appThemeValues = ["system", "dark", "light"];
        var appThemeCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
        appThemeCombo.Items.Add(Loc.T("theme.system"));
        appThemeCombo.Items.Add(Loc.T("theme.dark"));
        appThemeCombo.Items.Add(Loc.T("theme.light"));
        int curAppTheme = Array.IndexOf(appThemeValues, (prefs.AppTheme ?? "system").ToLowerInvariant());
        appThemeCombo.SelectedIndex = curAppTheme < 0 ? 0 : curAppTheme;
        appThemeCombo.SelectionChanged += (_, _) =>
        {
            if (suppressSync || appThemeCombo.SelectedIndex < 0) return;
            ctx.UiPrefs.SetAppTheme(appThemeValues[appThemeCombo.SelectedIndex]);
            ThemeService.NotifyAppThemeChanged();
        };
        stack.Children.Add(Win11Ui.Card(ForkLoc.T("ext.settings.apptheme"), ForkLoc.T("ext.settings.apptheme.desc"), appThemeCombo, FluentRegularIcon.DarkTheme));

        string?[] flyoutThemeValues = ["system", null, "light"];
        var flyoutThemeCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
        flyoutThemeCombo.Items.Add(Loc.T("theme.system"));
        flyoutThemeCombo.Items.Add(Loc.T("theme.dark"));
        flyoutThemeCombo.Items.Add(Loc.T("theme.light"));
        int curFlyoutTheme = cfg.FlyoutTheme is null ? 1 : Array.IndexOf(flyoutThemeValues, cfg.FlyoutTheme.ToLowerInvariant());
        flyoutThemeCombo.SelectedIndex = curFlyoutTheme < 0 ? 1 : curFlyoutTheme;
        flyoutThemeCombo.SelectionChanged += (_, _) =>
        {
            if (suppressSync || flyoutThemeCombo.SelectedIndex < 0) return;
            _ = ctx.Backend.ExecuteAsync(new SetFlyoutThemeCommand(flyoutThemeValues[flyoutThemeCombo.SelectedIndex]));
        };
        stack.Children.Add(Win11Ui.Card(ForkLoc.T("ext.pers.flyouttheme"), ForkLoc.T("ext.pers.flyouttheme.desc"), flyoutThemeCombo, FluentRegularIcon.Color));

        // Quick Settings layout & tiles (Quick Share moved here from System & drivers)
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.pers.qs.group")));

        var openQpBtn = new Button { Content = ForkLoc.T("ext.pers.qs.open") };
        openQpBtn.Click += (_, _) => ctx.Navigator.ToggleQuickPanel();
        stack.Children.Add(Win11Ui.Card(
            ForkLoc.T("ext.qp.edit"),
            ForkLoc.T("ext.pers.qs.edit.desc"),
            openQpBtn,
            FluentRegularIcon.PanelBottom));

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

        SettingsExpanderControl? qsExpander = null;
        if (qsResult.HasBoth || !qsResult.HasAny)
        {
            var qsChildren = new List<UIElement>();
            if (qsResult.HasBoth)
            {
                var provCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
                provCombo.Items.Add(ForkLoc.T("ext.qs.google"));
                provCombo.Items.Add(ForkLoc.T("ext.qs.samsung"));
                provCombo.SelectedIndex = string.Equals(prefs.QuickShareProvider, "samsung", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                provCombo.SelectionChanged += (_, _) =>
                {
                    string picked = provCombo.SelectedIndex == 1 ? "samsung" : "google";
                    ctx.UiPrefs.SetQuickShareProvider(picked);
                    ctx.Navigator.ReloadQuickPanelLayout();
                    var updated = qsResult.ResolveActive(picked);
                    string updatedDesc = updated is not null
                        ? (updated.Version is not null
                            ? $"{ForkLoc.T(updated.Provider == QuickShareProvider.SamsungQuickShare ? "ext.qs.samsung" : "ext.qs.google")} · v{updated.Version}"
                            : ForkLoc.T(updated.Provider == QuickShareProvider.SamsungQuickShare ? "ext.qs.samsung" : "ext.qs.google"))
                        : ForkLoc.T("ext.qs.notinstalled");
                    qsExpander?.SetDescription($"{updatedDesc} · {ForkLoc.T("ext.qs.toggle.desc")}");
                };
                qsChildren.Add(Win11Ui.ChildCard(ForkLoc.T("ext.qs.provider"), ForkLoc.T("ext.qs.provider.desc"), provCombo));
            }
            if (!qsResult.HasAny)
            {
                var dlBtn = new Button { Content = ForkLoc.T("ext.qs.download") };
                dlBtn.Click += (_, _) => DesktopLaunchService.OpenUrl(QuickShareHelper.OfficialDownloadUrl);
                qsChildren.Add(Win11Ui.ChildCard(ForkLoc.T("ext.qp.mod.quickshare.get"), ForkLoc.T("ext.qs.notinstalled"), dlBtn));
            }

            qsExpander = Win11Ui.ExpanderCard(
                ForkLoc.T("ext.qp.mod.quickshare"),
                $"{qsStatusDesc} · {ForkLoc.T("ext.qs.toggle.desc")}",
                qsToggle,
                qsChildren,
                FluentRegularIcon.Share,
                isExpanded: true);
            stack.Children.Add(qsExpander);
        }
        else
        {
            stack.Children.Add(Win11Ui.Card(
                ForkLoc.T("ext.qp.mod.quickshare"),
                $"{qsStatusDesc} · {ForkLoc.T("ext.qs.toggle.desc")}",
                qsToggle,
                FluentRegularIcon.Share));
        }

        // Taskbar & Tray Metric Indicator
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.sec.taskbar")));

        string[] metricValues = [];
        var metricCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth, IsEnabled = cfg.TrayMetricEnabled };
        bool lastNpuAvail = !caps.HasNpuTelemetry;
        void PopulateMetrics(bool hasNpu, string? kind)
        {
            suppressSync = true;
            try
            {
                if (hasNpu != lastNpuAvail || metricValues.Length == 0)
                {
                    lastNpuAvail = hasNpu;
                    metricValues = hasNpu
                        ? ["power", "cpu", "gpu", "npu", "ram", "temp"]
                        : ["power", "cpu", "gpu", "ram", "temp"];
                    metricCombo.Items.Clear();
                    foreach (var v in metricValues) metricCombo.Items.Add(Loc.T("traymetric." + v));
                }
                int idx = Math.Max(0, Array.IndexOf(metricValues, kind ?? "power"));
                if (metricCombo.SelectedIndex != idx) metricCombo.SelectedIndex = idx;
            }
            finally { suppressSync = false; }
        }
        PopulateMetrics(caps.HasNpuTelemetry, cfg.TrayMetricKind);
        metricCombo.SelectionChanged += (_, _) =>
        {
            if (!suppressSync && metricCombo.SelectedIndex >= 0 && metricCombo.SelectedIndex < metricValues.Length)
                _ = ctx.Backend.ExecuteAsync(new SetTrayMetricPreferencesCommand(Kind: metricValues[metricCombo.SelectedIndex]));
        };

        int[] periods = [1, 2, 5, 10];
        var periodCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth, IsEnabled = cfg.TrayMetricEnabled };
        foreach (int p in periods) periodCombo.Items.Add(Loc.T("settings.traymetric.sec", p));
        periodCombo.SelectedIndex = Math.Max(0, Array.IndexOf(periods, cfg.TrayMetricPeriodSec));
        periodCombo.SelectionChanged += (_, _) =>
        {
            if (!suppressSync && periodCombo.SelectedIndex >= 0)
                _ = ctx.Backend.ExecuteAsync(new SetTrayMetricPreferencesCommand(PeriodSec: periods[periodCombo.SelectedIndex]));
        };

        SettingsExpanderControl? trayExpander = null;
        var traySwitch = Win11Ui.Switch(cfg.TrayMetricEnabled, on =>
        {
            if (suppressSync) return;
            metricCombo.IsEnabled = on;
            periodCombo.IsEnabled = on;
            trayExpander?.SetExpanded(on);
            _ = ctx.Backend.ExecuteAsync(new SetTrayMetricPreferencesCommand(Enabled: on));
        });

        trayExpander = Win11Ui.ExpanderCard(
            Loc.T("settings.traymetric"),
            ForkLoc.T("ext.pers.tray.desc"),
            traySwitch,
            [
                Win11Ui.ChildCard(Loc.T("settings.traymetric.metric"), Loc.T("settings.traymetric.metric.desc"), metricCombo),
                Win11Ui.ChildCard(Loc.T("settings.traymetric.period"), Loc.T("settings.traymetric.period.desc"), periodCombo),
            ],
            FluentRegularIcon.Pulse,
            isExpanded: cfg.TrayMetricEnabled);
        stack.Children.Add(trayExpander);

        void OnPersStoreChanged(BackendSnapshot next, SnapshotChangeFlags flags)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            if ((flags & (SnapshotChangeFlags.Config | SnapshotChangeFlags.Capabilities)) == 0) return;
            dq.TryEnqueue(() =>
            {
                if (Volatile.Read(ref disposed) != 0) return;
                suppressSync = true;
                try
                {
                    PopulateLangs(next.Capabilities, next.Config.Language);
                    int ftIdx = next.Config.FlyoutTheme is null ? 1 : Array.IndexOf(flyoutThemeValues, next.Config.FlyoutTheme.ToLowerInvariant());
                    if (ftIdx >= 0 && flyoutThemeCombo.SelectedIndex != ftIdx) flyoutThemeCombo.SelectedIndex = ftIdx;
                    if (traySwitch.Tag is Action<bool> setTr) setTr(next.Config.TrayMetricEnabled);
                    metricCombo.IsEnabled = next.Config.TrayMetricEnabled;
                    periodCombo.IsEnabled = next.Config.TrayMetricEnabled;
                    PopulateMetrics(next.Capabilities.HasNpuTelemetry, next.Config.TrayMetricKind);
                    int pIdx = Math.Max(0, Array.IndexOf(periods, next.Config.TrayMetricPeriodSec));
                    if (periodCombo.SelectedIndex != pIdx) periodCombo.SelectedIndex = pIdx;
                }
                finally { suppressSync = false; }
            });
        }

        void OnPersPrefsChanged(UiPreferencesSnapshot next)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            dq.TryEnqueue(() =>
            {
                if (Volatile.Read(ref disposed) != 0) return;
                suppressSync = true;
                try
                {
                    int atIdx = Array.IndexOf(appThemeValues, (next.AppTheme ?? "system").ToLowerInvariant());
                    if (atIdx >= 0 && appThemeCombo.SelectedIndex != atIdx) appThemeCombo.SelectedIndex = atIdx;
                    if (qsToggle.Tag is Action<bool> setQs) setQs(next.QuickShareTileVisible);
                }
                finally { suppressSync = false; }
            });
        }

        ctx.Store.Changed += OnPersStoreChanged;
        ctx.UiPrefs.Changed += OnPersPrefsChanged;

        return new SettingsPageView(stack, new DisposableAction(() =>
        {
            Interlocked.Exchange(ref disposed, 1);
            ctx.Store.Changed -= OnPersStoreChanged;
            ctx.UiPrefs.Changed -= OnPersPrefsChanged;
        }));
    }

    private static int LanguageDisplayOrder(string culture) => culture.ToLowerInvariant() switch
    {
        "en" => 1,
        "en-gb" => 2,
        "fr" => 3,
        "es" => 4,
        "es-419" => 5,
        "de" => 6,
        "zh" => 7,
        "zh-hant" => 8,
        "ja" => 9,
        "ko" => 10,
        "pt-br" => 11,
        "pt-pt" => 12,
        "it" => 13,
        "ru" => 14,
        "pl" => 15,
        "tr" => 16,
        "hi" => 17,
        "id" => 18,
        _ => 100,
    };

    private static string FormatLanguageLabel(string culture, string rawName) => culture.ToLowerInvariant() switch
    {
        "en" => "English (US)",
        "zh" => "简体中文",
        "es" => "Español (España)",
        _ => rawName,
    };
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using XiControl.Contracts;
using XiControl.Diagnostics;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Developer.Pages;

internal static class DevLocalizationPage
{
    public static UIElement Build(SettingsContext ctx, Window ownerWindow)
    {
        var stack = Win11Ui.CreatePageStack(
            "Localization & Theme QA",
            "Switch across all 18 locales instantly, stress-test scripts and wrapping, and inspect active theme, accent color, and DPI.");

        // 1. Live 18-locale switcher
        stack.Children.Add(Win11Ui.SectionHeader("Language & script QA"));
        var langs = ctx.Store.Current.Capabilities.AvailableLanguages;
        var sampleText = DevUi.MonoBlock();

        void RefreshSample()
        {
            sampleText.Text =
                $"Current: {Loc.Current}  |  Registered locales: {langs.Length}\n" +
                $"Core sample  — Balanced='{Loc.T("mode.balance")}', Touchpad='{Loc.T("settings.tab.touchpad")}', Care='{Loc.T("settings.battery.care.limit")}'\n" +
                $"Ext sample   — Title='{ForkLoc.T("ext.settings.title")}', QS Care='{ForkLoc.T("ext.qp.mod.care")}', Night='{ForkLoc.T("ext.winsettings.display.nightlight.title")}', Update='{ForkLoc.T("ext.winsettings.update.title")}'";
        }
        RefreshSample();

        var langCombo = new ComboBox { MinWidth = Win11Ui.ComboWideWidth };
        int curIdx = 0;
        for (int i = 0; i < langs.Length; i++)
        {
            langCombo.Items.Add($"{langs[i].Culture} — {langs[i].Name}");
            if (string.Equals(langs[i].Culture, ctx.Store.Current.Config.Language, StringComparison.OrdinalIgnoreCase))
                curIdx = i;
        }
        langCombo.SelectedIndex = curIdx;
        void ApplyLocale(string code)
        {
            Loc.Current = code;
            ctx.UiPrefs.SetCachedLanguage(code);
            _ = ctx.Backend.ExecuteAsync(new SetLanguageCommand(code));
            RefreshSample();
            DiagnosticLogBuffer.Shared.Record("LocalizationQA", $"Switched -> {code}", "OK");
        }
        langCombo.SelectionChanged += (_, _) =>
        {
            if (langCombo.SelectedIndex >= 0 && langCombo.SelectedIndex < langs.Length)
                ApplyLocale(langs[langCombo.SelectedIndex].Culture);
        };
        stack.Children.Add(Win11Ui.Card("Active app language", "Applies across Settings, Quick Settings, Monitor, and OSD immediately.", langCombo, FluentRegularIcon.Globe));
        stack.Children.Add(DevUi.MonoPanel(sampleText));

        // Quick script-stress buttons
        var stressGrid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        for (int c = 0; c < 4; c++) stressGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        (string Label, string Code)[] stress =
        [
            ("EN (US)", "en"),
            ("EN (UK)", "en-GB"),
            ("DE (long)", "de"),
            ("PL (diacritics)", "pl"),
            ("RU (Cyrillic)", "ru"),
            ("TR (İ/ı)", "tr"),
            ("HI (Devanagari)", "hi"),
            ("JA (Kanji/Kana)", "ja"),
            ("KO (Hangul)", "ko"),
            ("ZH (Hans)", "zh"),
            ("ZH (Hant)", "zh-Hant"),
            ("ES-419", "es-419"),
        ];
        for (int i = 0; i < stress.Length; i++)
        {
            int r = i / 4;
            int c = i % 4;
            if (c == 0) stressGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var (label, code) = stress[i];
            var btn = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 6, 8, 6) };
            btn.Click += (_, _) =>
            {
                ApplyLocale(code);
                for (int idx = 0; idx < langs.Length; idx++)
                    if (string.Equals(langs[idx].Culture, code, StringComparison.OrdinalIgnoreCase)) { langCombo.SelectedIndex = idx; break; }
            };
            Grid.SetRow(btn, r);
            Grid.SetColumn(btn, c);
            stressGrid.Children.Add(btn);
        }
        stack.Children.Add(stressGrid);

        // 2. Theme, Accent & DPI
        stack.Children.Add(Win11Ui.SectionHeader("Theme, accent color & DPI"));
        string[] appThemes = ["system", "dark", "light"];
        var appThemeCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
        foreach (var t in appThemes) appThemeCombo.Items.Add(t);
        appThemeCombo.SelectedIndex = Math.Max(0, Array.IndexOf(appThemes, (ctx.UiPrefs.Current.AppTheme ?? "system").ToLowerInvariant()));
        appThemeCombo.SelectionChanged += (_, _) =>
        {
            if (appThemeCombo.SelectedIndex < 0) return;
            ctx.UiPrefs.SetAppTheme(appThemes[appThemeCombo.SelectedIndex]);
            ThemeService.NotifyAppThemeChanged();
            DiagnosticLogBuffer.Shared.Record("ThemeQA", $"AppTheme={appThemes[appThemeCombo.SelectedIndex]}", "OK");
        };
        stack.Children.Add(Win11Ui.Card("App theme (Settings + Dev Console)", "Live Mica theme override.", appThemeCombo, FluentRegularIcon.DarkTheme));

        string?[] flyoutThemes = ["system", null, "light"];
        var flyoutCombo = new ComboBox { MinWidth = Win11Ui.ComboStandardWidth };
        flyoutCombo.Items.Add("system");
        flyoutCombo.Items.Add("dark");
        flyoutCombo.Items.Add("light");
        int flyIdx = ctx.Store.Current.Config.FlyoutTheme is null ? 1 : Array.IndexOf(flyoutThemes, ctx.Store.Current.Config.FlyoutTheme.ToLowerInvariant());
        flyoutCombo.SelectedIndex = Math.Max(0, flyIdx);
        flyoutCombo.SelectionChanged += (_, _) =>
        {
            if (flyoutCombo.SelectedIndex >= 0)
                _ = ctx.Backend.ExecuteAsync(new SetFlyoutThemeCommand(flyoutThemes[flyoutCombo.SelectedIndex]));
        };
        stack.Children.Add(Win11Ui.Card("Flyout theme (Quick Settings, Monitor, OSD)", "Live flyout material override.", flyoutCombo, FluentRegularIcon.Color));

        bool isDark = ThemeService.ResolveAppIsDark(ctx.UiPrefs.Current.AppTheme);
        var accent = ThemeService.GetWindowsAccentColor(isDark);
        double dpiScale = WindowInterop.GetDpiScale(ownerWindow);
        var swatch = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(accent),
            BorderThickness = new Thickness(1),
            BorderBrush = Win11Ui.TryGetThemeBrush("CardStrokeColorDefaultBrush"),
        };
        var accentRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { swatch, Win11Ui.ValueText($"#{accent.R:X2}{accent.G:X2}{accent.B:X2}  |  {Math.Round(dpiScale * 100)}% DPI", selectable: true) },
        };
        stack.Children.Add(Win11Ui.Card("Resolved accent & DPI scale", "Values active for this Developer Console window.", accentRow, FluentRegularIcon.PaintBrush));

        return stack;
    }
}

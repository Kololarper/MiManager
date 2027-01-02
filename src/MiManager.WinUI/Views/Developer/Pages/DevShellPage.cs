using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using MiManager.Diagnostics;
using MiManager.Extensions;
using MiManager.Services;
using MiManager.SystemIntegration;
using MiManager.WinUI.Controls;
using MiManager.WinUI.Helpers;
using MiManager.WinUI.Services;

namespace MiManager.WinUI.Views.Developer.Pages;

internal static class DevShellPage
{
    public static UIElement Build(SettingsContext ctx)
    {
        var stack = Win11Ui.CreatePageStack(
            "Home, Quick Settings & Shell",
            "Inspect device image resolution, recommendation rules, Quick Settings & Quick Share, Monitor state, and Windows 11 deep links.");

        // 1. DeviceModelCatalog Inspector & Preview
        stack.Children.Add(Win11Ui.SectionHeader("DeviceModelCatalog resolver"));
        var resolved = DeviceModelCatalog.ResolveCurrent();
        var previewImg = new Image { Width = 148, MaxHeight = 96, Stretch = Stretch.Uniform };
        var previewInfo = DevUi.MonoBlock();

        void ShowModel(string label, string? model, string? board)
        {
            var r = DeviceModelCatalog.Resolve(model, board);
            previewInfo.Text =
                $"Query: {label}\n" +
                $"DisplayName: {r.DisplayName}\n" +
                $"BoardCode: {r.BoardCode ?? "—"}  |  ExactBoardMatch: {r.IsExactModelMatch}\n" +
                $"Asset: {(string.IsNullOrEmpty(r.ImagePath) ? "(none)" : Path.GetFileName(r.ImagePath))}\n" +
                $"Exists: {(!string.IsNullOrEmpty(r.ImagePath) && File.Exists(r.ImagePath))}";
            previewImg.Source = (!string.IsNullOrEmpty(r.ImagePath) && File.Exists(r.ImagePath))
                ? new BitmapImage(new Uri(r.ImagePath))
                : null;
        }
        ShowModel("Current laptop", null, null);
        previewInfo.Text =
            $"Current laptop:\n" +
            $"DisplayName: {resolved.DisplayName}\n" +
            $"BoardCode: {resolved.BoardCode ?? "—"}  |  ExactBoardMatch: {resolved.IsExactModelMatch}\n" +
            $"Asset: {(string.IsNullOrEmpty(resolved.ImagePath) ? "(none)" : Path.GetFileName(resolved.ImagePath))}\n" +
            $"Path: {resolved.ImagePath ?? "—"}";
        if (!string.IsNullOrEmpty(resolved.ImagePath) && File.Exists(resolved.ImagePath))
            previewImg.Source = new BitmapImage(new Uri(resolved.ImagePath));

        var modelCombo = new ComboBox { MinWidth = 220 };
        (string Label, string? Model, string? Board)[] modelTests =
        [
            ("Current device", resolved.DisplayName, resolved.BoardCode),
            ("Xiaomi Book Pro 14 (TM2424)", "Xiaomi Book Pro 14", "TM2424"),
            ("Xiaomi Book 14 (fallback)", "Xiaomi Book 14", "TM9999"),
            ("Redmi Book Pro 16", "Redmi Book Pro 16", "RM1600"),
            ("Unknown model (fallback)", "Unknown Laptop", "XXXX"),
        ];
        foreach (var t in modelTests) modelCombo.Items.Add(t.Label);
        modelCombo.SelectedIndex = 0;
        modelCombo.SelectionChanged += (_, _) =>
        {
            if (modelCombo.SelectedIndex >= 0 && modelCombo.SelectedIndex < modelTests.Length)
            {
                var (lbl, mdl, brd) = modelTests[modelCombo.SelectedIndex];
                ShowModel(lbl, mdl, brd);
            }
        };

        var previewRow = new Grid { ColumnSpacing = 16 };
        previewRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        previewRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        previewRow.Children.Add(previewImg);
        Grid.SetColumn(previewInfo, 1);
        previewRow.Children.Add(previewInfo);

        stack.Children.Add(Win11Ui.Card("Preview catalog match", "Tests offline board/name resolution against Assets\\Devices\\laptop-models.json.", modelCombo, FluentRegularIcon.Laptop));
        stack.Children.Add(DevUi.MonoPanel(previewRow));

        // 2. HomeRecommendations Inspector
        stack.Children.Add(Win11Ui.SectionHeader("Home recommendations"));
        var recText = DevUi.MonoBlock();
        void RefreshRecs()
        {
            var cur = ctx.Store.Current;
            var prefs = ctx.UiPrefs.Current;
            bool miUnused = string.Equals(cur.Config.MiDoubleAction ?? "none", "none", StringComparison.OrdinalIgnoreCase)
                && string.Equals(cur.Config.MiHoldAction ?? "none", "none", StringComparison.OrdinalIgnoreCase);
            var upd = ctx.Updates.GetMiManagerState();
            bool hasUpd = upd.Status == UpdateStatus.Available && upd.Release is not null;

            var rctx = new RecommendationContext(
                ChargeCare: cur.Config.ChargeCareEnabled,
                CarePercent: cur.Config.CareLimitPercent,
                Online: cur.State.IsAcOnline,
                BrightnessPercent: cur.State.ScreenBrightnessPercent,
                BrightnessCapEnabled: cur.Config.BrightnessCapEnabled,
                EnergySaverEcoSync: cur.Config.EnergySaverEcoSync,
                CurrentMode: cur.State.ActivePerfMode,
                AutoStart: cur.State.IsAutoStartEnabled,
                TouchpadFeature: cur.Config.TouchpadFeatureEnabled,
                TouchpadEdgeSliders: cur.Config.TouchpadEdgeSlidersEnabled,
                MiButtonUnused: miUnused,
                QuickPanelDefault: prefs.QuickPanelModules is not { Length: > 0 },
                UpdateTag: hasUpd ? upd.Release!.Tag : null,
                UpdateUrl: hasUpd ? upd.Release!.Url : null);

            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var active = ctx.UiPrefs.EvaluateRecommendations(rctx, now);
            var sb = new StringBuilder();
            sb.AppendLine($"Active ({active.Count}): {(active.Count == 0 ? "none" : string.Join(", ", active.Select(r => r.Id)))}");
            sb.AppendLine($"Dismissed ({prefs.DismissedRecommendations.Count}):");
            if (prefs.DismissedRecommendations.Count == 0)
            {
                sb.AppendLine("  (none)");
            }
            else
            {
                foreach (var kv in prefs.DismissedRecommendations)
                {
                    string expiry = kv.Value == long.MaxValue
                        ? "permanent"
                        : DateTimeOffset.FromUnixTimeMilliseconds(kv.Value).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                    sb.AppendLine($"  - {kv.Key}: {expiry}");
                }
            }
            recText.Text = sb.ToString().TrimEnd();
        }
        RefreshRecs();
        var resetRecsBtn = new Button { Content = "Reset dismissals" };
        resetRecsBtn.Click += (_, _) =>
        {
            ctx.UiPrefs.ResetRecommendationDismissals();
            RefreshRecs();
            DiagnosticLogBuffer.Shared.Record("HomeRecs", "ResetDismissals", "OK");
        };
        stack.Children.Add(Win11Ui.Card("Recommendation engine state", "Shows active recommendations and snoozed/permanent dismissals.", resetRecsBtn, FluentRegularIcon.Lightbulb));
        stack.Children.Add(DevUi.MonoPanel(recText));

        // 3. Quick Settings, Quick Share, Monitor & Tray
        stack.Children.Add(Win11Ui.SectionHeader("Quick Settings, Monitor & shell"));
        var qsInfo = QuickShareHelper.Detect();
        var p = ctx.UiPrefs.Current;
        var st = ctx.Store.Current.State;
        var shellInfo =
            $"QuickPanelModules: {(p.QuickPanelModules is { Length: > 0 } qm ? string.Join(", ", qm) : "(built-in defaults)")}\n" +
            $"QuickShare tile: {p.QuickShareTileVisible}  |  Preferred: {p.QuickShareProvider}\n" +
            $"  Google: {(qsInfo.Google is { } g ? $"v{g.Version ?? "?"} ({g.LaunchTarget})" : "not installed")}\n" +
            $"  Samsung: {(qsInfo.Samsung is { } s ? $"v{s.Version ?? "?"} ({s.LaunchTarget})" : "not installed")}\n" +
            $"Monitor: View={p.MonitorView ?? "full"}, Metric={p.MonitorCompactMetric ?? "power"}, Pos={(p.MonitorPosition is { } mp ? $"{mp.X},{mp.Y}" : "default")}, Visible={ctx.Navigator.IsMonitorVisible}\n" +
            $"Shell: AutoStart={st.IsAutoStartEnabled}  |  StartMenuShortcut={st.IsStartMenuShortcutPresent}  |  TrayMetric={ctx.Store.Current.Config.TrayMetricEnabled} ({ctx.Store.Current.Config.TrayMetricKind}, {ctx.Store.Current.Config.TrayMetricPeriodSec}s)";

        var openQpBtn = new Button { Content = "Toggle QS" };
        openQpBtn.Click += (_, _) => ctx.Navigator.ToggleQuickPanel();
        var openMonBtn = new Button { Content = "Toggle Monitor" };
        openMonBtn.Click += (_, _) => ctx.Navigator.ToggleMonitor();
        var resetQpBtn = new Button { Content = "Reset QS layout" };
        resetQpBtn.Click += (_, _) =>
        {
            ctx.UiPrefs.SetQuickPanelModules(null);
            ctx.Navigator.ReloadQuickPanelLayout();
            DiagnosticLogBuffer.Shared.Record("QuickPanel", "ResetLayoutToDefaults", "OK");
        };
        var shellBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { openQpBtn, openMonBtn, resetQpBtn } };
        stack.Children.Add(Win11Ui.Card("Quick Panel & Monitor actions", "Toggle overlays or restore default Quick Settings module order.", shellBtns, FluentRegularIcon.PanelBottom));
        stack.Children.Add(DevUi.MonoPanel(DevUi.MonoBlock(shellInfo)));

        // 4. Windows 11 ms-settings: URI Tester (all 11 used in Settings)
        stack.Children.Add(Win11Ui.SectionHeader("Windows 11 Settings URI tester"));
        var uriGrid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        for (int c = 0; c < 3; c++) uriGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        (string Label, string Uri)[] uris =
        [
            ("HDR", "ms-settings:display-hdr"),
            ("Night light", "ms-settings:nightlight"),
            ("Display & color", "ms-settings:display"),
            ("Advanced display", "ms-settings:display-advanced"),
            ("Graphics", "ms-settings:display-advancedgraphics"),
            ("Battery usage", "ms-settings:batterysaver-usagedetails"),
            ("Energy saver", "ms-settings:batterysaver"),
            ("Power & battery", "ms-settings:powersleep"),
            ("Touchpad", "ms-settings:devices-touchpad"),
            ("Typing", "ms-settings:typing"),
            ("A11y keyboard", "ms-settings:easeofaccess-keyboard"),
            ("Windows Update", "ms-settings:windowsupdate"),
        ];
        for (int i = 0; i < uris.Length; i++)
        {
            int r = i / 3;
            int c = i % 3;
            if (c == 0) uriGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var (label, uri) = uris[i];
            var btn = new Button { Content = $"{label} ↗", HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 6, 10, 6) };
            ToolTipService.SetToolTip(btn, uri);
            btn.Click += (_, _) =>
            {
                DesktopLaunchService.OpenWindowsSettings(uri);
                DiagnosticLogBuffer.Shared.Record("SettingsUri", uri, "Launched");
            };
            Grid.SetRow(btn, r);
            Grid.SetColumn(btn, c);
            uriGrid.Children.Add(btn);
        }
        stack.Children.Add(uriGrid);

        return stack;
    }
}

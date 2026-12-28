using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using XiControl.Diagnostics;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;
using XiControl.WinUI.Views.Developer;

namespace XiControl.WinUI.Views.Settings.Pages;

/// <summary>
/// Clean Windows 11 Settings entry point for the standalone <see cref="DeveloperConsoleWindow"/>.
/// Shows live diagnostic status chips and direct jump buttons into the Developer Console tabs.
/// </summary>
internal static class DeveloperPage
{
    public static SettingsPageView Build(SettingsContext ctx, Action rebuild, Action refreshNav)
    {
        var prefs = ctx.UiPrefs.Current;
        var overrides = prefs.CapabilityOverrides;
        int overrideCount = overrides?.Count ?? 0;
        var snap = ctx.Store.Current;

        var stack = Win11Ui.CreatePageStack(
            "Developer Options",
            "Launch the standalone Developer Console for full audits, sensors, overrides, simulators, 18-locale QA, config/updates, and live logs.");

        if (!prefs.DeveloperOptionsWarningAccepted)
        {
            var acceptBtn = new Button { Content = "I understand" };
            acceptBtn.Click += (_, _) =>
            {
                ctx.UiPrefs.SetDeveloperOptionsWarningAccepted(true);
                rebuild();
            };
            stack.Children.Add(Win11Ui.Note(
                "These tools are for testing and debugging. Manually forcing a hardware capability enabled does not add physical hardware support — unsupported commands may fail safely. Manual overrides never bypass the required Bitland MiCommonInterface motherboard check.",
                InfoBarSeverity.Warning,
                acceptBtn));
        }

        // Primary launcher
        var openBtn = new Button
        {
            Content = "Open Developer Console",
            Style = Application.Current.Resources.TryGetValue("AccentButtonStyle", out var s) && s is Style st ? st : null,
        };
        openBtn.Click += (_, _) =>
        {
            DiagnosticLogBuffer.Shared.Record("DeveloperConsole", "Opened", "OK");
            DeveloperConsoleWindow.OpenOrActivate(ctx);
        };
        string consoleSummary =
            $"{ctx.Backend.GetType().Name} · Rev {snap.Revision} · {DevUi.LogEntrySummary()}" +
            (overrideCount > 0 ? $" · {overrideCount} override(s)" : "");
        stack.Children.Add(Win11Ui.Card(
            "Developer Console",
            consoleSummary,
            openBtn,
            FluentRegularIcon.DeveloperBoard));

        // Direct jump buttons into key Developer Console tabs
        var jumpGrid = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 2, 0, 6) };
        for (int i = 0; i < 4; i++) jumpGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        (string Label, string Tab)[] quickTabs =
        [
            ("Full Audit", "overview"),
            ("Capabilities", "capabilities"),
            ("Simulators", "simulators"),
            ("Live Logs", "logs"),
        ];
        for (int i = 0; i < quickTabs.Length; i++)
        {
            var (label, tab) = quickTabs[i];
            var btn = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 6, 10, 6) };
            btn.Click += (_, _) => DeveloperConsoleWindow.OpenOrActivate(ctx, tab);
            Grid.SetColumn(btn, i);
            jumpGrid.Children.Add(btn);
        }
        stack.Children.Add(jumpGrid);

        // Quick preferences
        stack.Children.Add(Win11Ui.SectionHeader("Preferences"));
        stack.Children.Add(Win11Ui.Card(
            "Show Developer Options in sidebar",
            "Pin this page directly to the main Settings sidebar for quicker access.",
            Win11Ui.Switch(prefs.ShowDeveloperOptionsInSidebar, on =>
            {
                ctx.UiPrefs.SetShowDeveloperOptionsInSidebar(on);
                refreshNav();
            }),
            FluentRegularIcon.DeveloperBoard));

        stack.Children.Add(Win11Ui.Card(
            "Verbose diagnostic tracing",
            "Records IPC/hardware command latencies and AppLog messages in Live Logs.",
            Win11Ui.Switch(prefs.DebugModeEnabled, on =>
            {
                ctx.UiPrefs.SetDebugModeEnabled(on);
                DiagnosticLogBuffer.Shared.VerboseEnabled = on;
                DiagnosticLogBuffer.Shared.Record("DebugMode", $"VerboseTracing={on}", "OK");
            }),
            FluentRegularIcon.Pulse));

        stack.Children.Add(Win11Ui.Card(
            "Include pre-releases when checking for updates",
            "Opt in to test GitHub pre-release builds from Settings → About.",
            Win11Ui.Switch(prefs.IncludePreReleasesInUpdates, on =>
            {
                ctx.UiPrefs.SetIncludePreReleasesInUpdates(on);
            }),
            FluentRegularIcon.ArrowSync));

        if (overrideCount > 0)
        {
            var resetBtn = new Button { Content = "Reset all to Automatic" };
            resetBtn.Click += (_, _) =>
            {
                ctx.UiPrefs.ResetCapabilityOverrides();
                DiagnosticLogBuffer.Shared.Record("Overrides", "Reset all to Automatic", "OK");
                rebuild();
            };
            stack.Children.Add(Win11Ui.Card(
                "Reset capability overrides",
                $"{overrideCount} manual override(s) currently active.",
                resetBtn,
                FluentRegularIcon.ArrowReset));
        }

        return new SettingsPageView(stack, null);
    }
}

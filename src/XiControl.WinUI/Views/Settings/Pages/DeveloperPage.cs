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
/// Keeps Settings calm and lightweight while giving one-click access to capability overrides,
/// hardware probes, UI/OSD simulation, IPC/recovery diagnostics, and live logs.
/// </summary>
internal static class DeveloperPage
{
    public static SettingsPageView Build(SettingsContext ctx, Action rebuild, Action refreshNav)
    {
        var prefs = ctx.UiPrefs.Current;
        var overrides = prefs.CapabilityOverrides;
        int overrideCount = overrides?.Count ?? 0;

        var stack = Win11Ui.CreatePageStack(
            "Developer Options",
            "Launch the standalone Developer Console for capability overrides, diagnostics, simulation, and live logs.");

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

        // Primary launcher for the standalone Developer Console window
        var openBtn = new Button { Content = "Open Developer Console" };
        openBtn.Click += (_, _) =>
        {
            DiagnosticLogBuffer.Shared.Record("DeveloperConsole", "Opened", "OK");
            DeveloperConsoleWindow.OpenOrActivate(ctx);
        };
        string consoleSummary = overrideCount > 0
            ? $"{overrideCount} manual override(s) active · Opens in a separate window for side-by-side testing."
            : "Opens in a separate window so you can test Settings, Quick Settings, Monitor, and OSDs side-by-side.";
        stack.Children.Add(Win11Ui.Card(
            "Developer Console",
            consoleSummary,
            openBtn,
            FluentRegularIcon.DeveloperBoard));

        // Quick navigation & update channel preferences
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

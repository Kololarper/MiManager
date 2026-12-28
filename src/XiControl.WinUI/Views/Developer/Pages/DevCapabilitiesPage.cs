using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using XiControl.Contracts;
using XiControl.Diagnostics;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Developer.Pages;

internal static class DevCapabilitiesPage
{
    public static UIElement Build(SettingsContext ctx, DevConsoleState state)
    {
        var stack = Win11Ui.CreatePageStack(
            "Capabilities & Overrides",
            "Unified hardware detection table, manual overrides (never bypass MiCommonInterface), and live per-feature probes.");
        var dq = stack.DispatcherQueue;
        var refreshers = new List<Action>();

        var statusText = new TextBlock { FontSize = 12, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
        var redetectBtn = new Button { Content = "Force re-detect" };
        var resetAllBtn = new Button { Content = "Reset all to Automatic" };

        redetectBtn.Click += async (_, _) =>
        {
            redetectBtn.IsEnabled = false;
            statusText.Text = "Re-detecting…";
            var res = await ctx.Backend.ExecuteAsync(new RedetectHardwareCapabilitiesCommand());
            statusText.Text = res.Succeeded ? "Updated" : $"Failed: {res.ErrorDetail}";
            foreach (var r in refreshers) r();
            DiagnosticLogBuffer.Shared.Record("Hardware", "RedetectHardwareCapabilitiesCommand", res.Succeeded ? "OK" : "Failed", res.ErrorDetail);
            redetectBtn.IsEnabled = true;
        };

        resetAllBtn.Click += (_, _) =>
        {
            ctx.UiPrefs.ResetCapabilityOverrides();
            foreach (var r in refreshers) r();
            state.OnOverridesChanged();
            DiagnosticLogBuffer.Shared.Record("Overrides", "Reset all to Automatic", "OK");
        };

        state.RefreshCapabilitiesTab = () => { foreach (var r in refreshers) r(); };

        var topRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { statusText, redetectBtn, resetAllBtn },
        };
        stack.Children.Add(Win11Ui.Card(
            "Detection cache & overrides",
            "Re-runs HardwareCapabilityEngine inside the active backend (works in both installed and portable modes).",
            topRow,
            FluentRegularIcon.ArrowReset));

        foreach (var feat in DevUi.Features)
        {
            var detectedLabel = new TextBlock { FontSize = 12, Opacity = 0.72, TextWrapping = TextWrapping.Wrap };
            var warnIcon = Win11Ui.CreateOverrideWarningIcon();
            warnIcon.Visibility = Visibility.Collapsed;

            var combo = new ComboBox { MinWidth = 144 };
            combo.Items.Add("Automatic");
            combo.Items.Add("Force enabled");
            combo.Items.Add("Force disabled");

            bool suppress = false;
            void SyncUi()
            {
                var caps = ctx.Store.Current.Capabilities;
                var detected = caps.GetFeatureState(feat.Selector);
                detectedLabel.Text = $"{feat.Description}  Detected: {detected}";

                var ovr = ctx.UiPrefs.Current.CapabilityOverrides;
                int idx = 0;
                if (ovr is not null && ovr.TryGetValue(feat.Key, out string? raw))
                {
                    if (string.Equals(raw, "ForceEnabled", StringComparison.OrdinalIgnoreCase)) idx = 1;
                    else if (string.Equals(raw, "ForceDisabled", StringComparison.OrdinalIgnoreCase)) idx = 2;
                }
                suppress = true;
                combo.SelectedIndex = idx;
                suppress = false;
                warnIcon.Visibility = idx != 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            refreshers.Add(SyncUi);
            SyncUi();

            combo.SelectionChanged += (_, _) =>
            {
                if (suppress) return;
                string? val = combo.SelectedIndex switch
                {
                    1 => "ForceEnabled",
                    2 => "ForceDisabled",
                    _ => null,
                };
                ctx.UiPrefs.SetCapabilityOverride(feat.Key, val);
                warnIcon.Visibility = val is not null ? Visibility.Visible : Visibility.Collapsed;
                state.OnOverridesChanged();
                DiagnosticLogBuffer.Shared.Record("Overrides", $"{feat.Key} -> {val ?? "Automatic"}", "OK");
            };

            var detailBox = DevUi.MonoBlock();
            detailBox.Margin = new Thickness(16, 2, 16, 6);
            detailBox.Visibility = Visibility.Collapsed;

            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(warnIcon);
            if (feat.HasProbe)
            {
                var probeBtn = new Button { Content = "Probe", Padding = new Thickness(10, 4, 10, 4) };
                probeBtn.Click += (_, _) =>
                {
                    probeBtn.IsEnabled = false;
                    detailBox.Text = "Probing…";
                    detailBox.Visibility = Visibility.Visible;
                    _ = Task.Run(async () =>
                    {
                        var (ok, detail, err) = await DevUi.RunSingleProbeAsync(ctx, feat.Key).ConfigureAwait(false);
                        var entry = DiagnosticLogBuffer.Shared.Record(feat.Key, $"Probe: {detail}", ok ? "OK" : "Failed", err);
                        dq.TryEnqueue(() =>
                        {
                            detailBox.Text = entry.FormatLine();
                            probeBtn.IsEnabled = true;
                        });
                    });
                };
                right.Children.Add(probeBtn);
            }
            right.Children.Add(combo);

            var card = Win11Ui.Card(feat.Title, detectedLabel.Text, right);
            refreshers.Add(() => card.SetDescription(detectedLabel.Text));
            stack.Children.Add(card);
            if (feat.HasProbe)
                stack.Children.Add(detailBox);
        }

        // Additional read-only hardware flags not in the override enum
        stack.Children.Add(Win11Ui.SectionHeader("Additional read-only flags"));
        var cSnap = ctx.Store.Current.Capabilities;
        var extraText =
            $"SupportedRefreshRatesHz: [{string.Join(", ", cSnap.SupportedRefreshRatesHz)}]\n" +
            $"ChargeCarePresets: [{string.Join(", ", cSnap.ChargeCarePresets)}]%\n" +
            $"HasTouchpadEdges: {cSnap.HasTouchpadEdges}  |  HasTouchpadHaptics: {cSnap.HasTouchpadHaptics}\n" +
            $"PrecisionTouchpadAapDisabled: {(cSnap.PrecisionTouchpadAapDisabled?.ToString() ?? "null")}\n" +
            $"PowerModeSyncBlockedByOemService: {cSnap.PowerModeSyncBlockedByOemService}\n" +
            $"ChargeLimitUnsupported: {ctx.Store.Current.Config.ChargeLimitUnsupported}";
        stack.Children.Add(DevUi.MonoPanel(DevUi.MonoBlock(extraText)));

        return stack;
    }
}

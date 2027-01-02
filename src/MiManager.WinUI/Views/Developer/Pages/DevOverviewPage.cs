using System.Diagnostics;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MiManager.Contracts;
using MiManager.Diagnostics;
using MiManager.Extensions;
using MiManager.Host;
using MiManager.Services;
using MiManager.SystemIntegration;
using MiManager.WinUI.Controls;
using MiManager.WinUI.Helpers;
using MiManager.WinUI.Services;

namespace MiManager.WinUI.Views.Developer.Pages;

internal static class DevOverviewPage
{
    public static UIElement Build(SettingsContext ctx, DevConsoleState state, Action<string> switchTab)
    {
        var stack = Win11Ui.CreatePageStack(
            "Overview & Full Test",
            "Platform identity, IPC health, and one-click hardware + OS diagnostic report.");

        var snap = ctx.Store.Current;
        var caps = snap.Capabilities;
        var report = caps.FeatureCapabilities;

        var statusText = new TextBlock { FontSize = 12, Opacity = 0.82, VerticalAlignment = VerticalAlignment.Center };
        var testAllBtn = new Button
        {
            Content = "Run full audit",
            Style = DevUi.TryGetAccentButtonStyle(),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var copyBtn = new Button { Content = "Copy", IsEnabled = false, VerticalAlignment = VerticalAlignment.Center };
        var copyMdBtn = new Button { Content = "Copy GitHub Issue", IsEnabled = false, VerticalAlignment = VerticalAlignment.Center };
        var exportBtn = new Button { Content = "Export TXT", VerticalAlignment = VerticalAlignment.Center };

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { statusText, copyBtn, copyMdBtn, exportBtn, testAllBtn },
        };

        stack.Children.Add(Win11Ui.Card(
            "Full read-only diagnostic suite",
            "Probes IPC, display, battery, thermal sensors, input nodes, OEM services, and OS integrations without mutating settings.",
            btnRow,
            FluentRegularIcon.Checkmark));

        var reportBox = DevUi.MonoBox(
            "Click \"Run full audit\" above to execute all read-only hardware and software checks.",
            minHeight: 220,
            maxHeight: 380);
        stack.Children.Add(reportBox);

        testAllBtn.Click += async (_, _) =>
        {
            testAllBtn.IsEnabled = false;
            copyBtn.IsEnabled = false;
            copyMdBtn.IsEnabled = false;
            try
            {
                string full = await RunFullAuditAsync(ctx, statusText);
                state.LastFullReport = full;
                reportBox.Text = full;
                bool has = !string.IsNullOrEmpty(full);
                copyBtn.IsEnabled = has;
                copyMdBtn.IsEnabled = has;
            }
            finally { testAllBtn.IsEnabled = true; }
        };

        copyBtn.Click += (_, _) =>
        {
            DevUi.CopyText(state.LastFullReport);
            statusText.Text = "Copied!";
        };
        copyMdBtn.Click += (_, _) =>
        {
            string redacted = DevUi.RedactForGitHub(state.LastFullReport, ctx.Store.Current.Capabilities);
            DevUi.CopyText($"```text\n{redacted.TrimEnd()}\n```");
            statusText.Text = "Copied redacted Markdown!";
            DiagnosticLogBuffer.Shared.Record("Export", "CopyRedactedGitHubIssue", "OK");
        };
        exportBtn.Click += (_, _) => ExportFullReport(ctx, state, statusText);

        // Quick IPC & process summary
        stack.Children.Add(Win11Ui.SectionHeader("Runtime & IPC health"));
        var pingResult = Win11Ui.ValueText($"Rev {snap.Revision}");
        var pingBtn = new Button { Content = "Ping IPC" };
        pingBtn.Click += async (_, _) =>
        {
            pingBtn.IsEnabled = false;
            var sw = Stopwatch.StartNew();
            var res = await ctx.Backend.ExecuteAsync(new RefreshHardwareStateCommand(false));
            sw.Stop();
            pingResult.Text = res.Succeeded ? $"{sw.ElapsedMilliseconds} ms · Rev {res.ResultingRevision}" : $"FAIL ({res.ErrorCode})";
            DiagnosticLogBuffer.Shared.Record("IPC", $"ManualPing ({sw.ElapsedMilliseconds} ms)", res.Succeeded ? "OK" : "Failed", res.ErrorDetail);
            pingBtn.IsEnabled = true;
        };
        var pingRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { pingResult, pingBtn } };
        stack.Children.Add(Win11Ui.Card(
            "Backend transport",
            $"{ctx.Backend.GetType().Name} · Mi Manager v{DevUi.AppVersion()} · {(caps.IsPortableMode ? "Portable mode" : "Installed mode")}",
            pingRow,
            FluentRegularIcon.Pulse));

        var redetectStatus = new TextBlock { FontSize = 12, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
        var redetectBtn = new Button { Content = "Re-detect now" };
        redetectBtn.Click += async (_, _) =>
        {
            redetectBtn.IsEnabled = false;
            redetectStatus.Text = "Probing…";
            var res = await ctx.Backend.ExecuteAsync(new RedetectHardwareCapabilitiesCommand());
            redetectStatus.Text = res.Succeeded ? $"Done (Rev {res.ResultingRevision})" : $"Failed: {res.ErrorDetail}";
            state.RefreshCapabilitiesTab();
            DiagnosticLogBuffer.Shared.Record("Hardware", "RedetectHardwareCapabilitiesCommand", res.Succeeded ? "OK" : "Failed", res.ErrorDetail);
            redetectBtn.IsEnabled = true;
        };
        var redetectRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { redetectStatus, redetectBtn } };
        stack.Children.Add(Win11Ui.Card(
            "Capability detection engine",
            report is not null ? $"Last probed {report.DetectedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} · Fingerprint {report.HardwareFingerprint}" : "Pending initial probe",
            redetectRow,
            FluentRegularIcon.ArrowReset));

        // Platform identity cards
        stack.Children.Add(Win11Ui.SectionHeader("Hardware identity"));
        stack.Children.Add(Win11Ui.Card("Laptop model", "Detected SMBIOS product name.", Win11Ui.ValueText(caps.DeviceModelLine ?? "—", selectable: true), FluentRegularIcon.Laptop));
        stack.Children.Add(Win11Ui.Card("Motherboard interface", @"Required WMI class: root\wmi:MiCommonInterface",
            Win11Ui.ValueText(caps.HasMifsInterface ? $"Present ({caps.ProductCode ?? "unknown"})" : "Unavailable", selectable: true), FluentRegularIcon.DeveloperBoard));
        stack.Children.Add(Win11Ui.Card("Firmware / BIOS", "Active BIOS version and release date.", Win11Ui.ValueText(caps.BiosVersionLine ?? caps.RawBiosVersion ?? "—", selectable: true), FluentRegularIcon.Info));

        // Quick jump cards
        stack.Children.Add(Win11Ui.SectionHeader("Quick jump"));
        var jumpGrid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        for (int i = 0; i < 3; i++)
            jumpGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        (string Label, string Tag)[] jumps =
        [
            ("Sensors & thermal", "hardware"),
            ("Capabilities & overrides", "capabilities"),
            ("Home & Quick Settings", "shell"),
            ("OSD & dialog simulators", "simulators"),
            ("18-locale & theme QA", "localization"),
            ("Logs & event watcher", "logs"),
        ];
        for (int i = 0; i < jumps.Length; i++)
        {
            int r = i / 3;
            int c = i % 3;
            if (c == 0) jumpGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var (label, tag) = jumps[i];
            var btn = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 8, 12, 8) };
            btn.Click += (_, _) => switchTab(tag);
            Grid.SetRow(btn, r);
            Grid.SetColumn(btn, c);
            jumpGrid.Children.Add(btn);
        }
        stack.Children.Add(jumpGrid);

        return stack;
    }

    private static async Task<string> RunFullAuditAsync(SettingsContext ctx, TextBlock statusText)
    {
        var sb = new StringBuilder(6144);
        var snap = ctx.Store.Current;
        var caps = snap.Capabilities;
        var report = caps.FeatureCapabilities;
        var overrides = ctx.UiPrefs.Current.CapabilityOverrides;

        sb.AppendLine("=== Mi Manager Full Diagnostic Audit ===");
        sb.AppendLine($"Generated: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"Version: {DevUi.AppVersion()} | Backend: {ctx.Backend.GetType().Name} | Portable: {caps.IsPortableMode}");
        sb.AppendLine($"Model: {caps.DeviceModelLine ?? "—"} | Board: {caps.ProductCode ?? "—"}");
        sb.AppendLine($"BIOS: {caps.BiosVersionLine ?? caps.RawBiosVersion ?? "—"}");
        sb.AppendLine($"MiCommonInterface: {(caps.HasMifsInterface ? "DETECTED" : "UNDETECTED")}");
        sb.AppendLine($"Fingerprint: {report?.HardwareFingerprint ?? "—"}");
        sb.AppendLine($"Snapshot Revision: {snap.Revision} | Active Overrides: {overrides?.Count ?? 0}");
        sb.AppendLine($"Release Key Fingerprint (SHA-256/64): {DevUi.GetReleaseKeyFingerprint()}");
        sb.AppendLine();

        (string Name, Func<Task<(string Status, string Detail, string? Error)>> Probe)[] probes =
        [
            ("IPC Ping", async () =>
            {
                var sw = Stopwatch.StartNew();
                var res = await ctx.Backend.ExecuteAsync(new RefreshHardwareStateCommand(false)).ConfigureAwait(false);
                sw.Stop();
                return (res.Succeeded ? "PASS" : "FAIL", $"{sw.ElapsedMilliseconds} ms (Rev {res.ResultingRevision})", res.ErrorDetail);
            }),
            ("Telemetry Hub (on-demand)", async () =>
            {
                var s = await ctx.Backend.ReadTelemetryOnDemandAsync(TelemetryFields.MonitorAll).ConfigureAwait(false);
                return ("PASS", $"CPU={s.CpuPercent:F0}%, GPU={(s.GpuAvailable ? $"{s.GpuPercent:F0}%" : "N/A")}, NPU={(s.NpuPresent ? $"{s.NpuPercent:F0}%" : "N/A")}, RAM={s.RamPercent:F0}%, Power={s.EffectivePowerWatts:F1} W", null);
            }),
            ("ScreenBrightness", () =>
            {
                int? pct = ctx.Store.Current.State.ScreenBrightnessPercent;
                return Task.FromResult((pct.HasValue ? "PASS" : "N/A", pct.HasValue ? $"{pct}%" : "No value cached", (string?)null));
            }),
            ("BatteryCare", () =>
            {
                var sup = ctx.Store.Current.Capabilities.GetFeatureState(r => r.BatteryCare);
                if (sup == FeatureSupportState.Unsupported) return Task.FromResult(("N/A", "Unsupported on this model", (string?)null));
                var c = ctx.Store.Current.Config;
                return Task.FromResult(("PASS", $"Enabled={c.ChargeCareEnabled}, Limit={c.CareLimitPercent}%, Rejected={c.ChargeLimitUnsupported}", (string?)null));
            }),
            ("BatteryHealth", async () =>
            {
                var bat = await ctx.Backend.GetBatteryHealthAsync(forceRefresh: true).ConfigureAwait(false);
                string s = $"SOH={(bat.HealthPercent?.ToString() ?? "—")}%, Cycles={(bat.Cycles?.ToString() ?? "—")}, Full={bat.FullWh:F1}/{bat.DesignWh:F1} Wh";
                return (bat.HealthPercent.HasValue || bat.DesignWh > 0 ? "PASS" : "N/A", s, null);
            }),
            ("PerformanceModes", () =>
            {
                var st = ctx.Store.Current.State;
                return Task.FromResult((st.ActivePerfMode.HasValue ? "PASS" : "N/A", $"Active={st.ActivePerfMode?.ToString() ?? "Unknown"}, Visible={st.VisiblePerfModes.Length}", (string?)null));
            }),
            ("AdapterWatts", () =>
            {
                var st = ctx.Store.Current.State;
                return Task.FromResult(("INFO", $"AC={st.IsAcOnline}, AdapterWatts={st.AdapterWatts} W", (string?)null));
            }),
            ("RefreshRates", () =>
            {
                var rates = ctx.Store.Current.Capabilities.SupportedRefreshRatesHz;
                var c = ctx.Store.Current.Config;
                return Task.FromResult((rates.Length > 0 ? "PASS" : "N/A", $"Supported=[{string.Join(",", rates)}] Hz, AC={c.AcRefreshRateHz}, DC={c.BatteryRefreshRateHz}, Auto={c.AutoRefreshRateEnabled}", (string?)null));
            }),
            ("ThermalDomains (DPTF)", async () =>
            {
                var domains = await ctx.Backend.GetThermalDomainsAsync().ConfigureAwait(false);
                int plausible = domains.Count(d => d.IsPlausible);
                return (plausible > 0 ? "PASS" : "N/A", $"{plausible}/{domains.Count} plausible domains", null);
            }),
            ("AmbientLightSensor", () =>
            {
                var st = ctx.Store.Current.State;
                var c = ctx.Store.Current.Capabilities;
                return Task.FromResult((c.HasAmbientLightSensor ? "PASS" : "N/A",
                    $"Present={c.HasAmbientLightSensor}, Lux={(float.IsNaN(st.CurrentAmbientLux) ? "NaN" : $"{st.CurrentAmbientLux:F1}")}, WinAdaptive={st.IsAdaptiveBrightnessEnabledInWindows}",
                    (string?)null));
            }),
            ("TouchpadToggle & Haptics", () =>
            {
                var c = ctx.Store.Current.Capabilities;
                var st = ctx.Store.Current.State;
                return Task.FromResult((c.HasTouchpadToggle ? "PASS" : "N/A",
                    $"Node={c.HasTouchpadToggle}, Enabled={(st.IsTouchpadEnabled?.ToString() ?? "—")}, AapDisabled={(c.PrecisionTouchpadAapDisabled?.ToString() ?? "—")}, Haptics={c.HasTouchpadHaptics}",
                    (string?)null));
            }),
            ("TouchscreenToggle", () =>
            {
                var c = ctx.Store.Current.Capabilities;
                var st = ctx.Store.Current.State;
                return Task.FromResult((c.HasTouchscreenToggle ? "PASS" : "N/A",
                    $"Node={c.HasTouchscreenToggle}, Enabled={(st.IsTouchscreenEnabled?.ToString() ?? "—")}",
                    (string?)null));
            }),
            ("KeyboardBacklight", () =>
            {
                var st = ctx.Store.Current.Capabilities.ResolveFeature("KeyboardBacklight", r => r.KeyboardBacklight, overrides).State;
                return Task.FromResult(("INFO", $"State={st} (event-driven HID_EVENT20 0x05; no safe WMI read)", (string?)null));
            }),
        ];

        sb.AppendLine("=== Hardware & Backend Probes ===");
        int passed = 0, failed = 0;
        for (int i = 0; i < probes.Length; i++)
        {
            var (name, probe) = probes[i];
            statusText.Text = $"Testing {i + 1}/{probes.Length}: {name}…";
            try
            {
                var (st, detail, err) = await probe();
                if (st == "PASS") passed++;
                else if (st == "FAIL") failed++;
                sb.AppendLine($"[{st}] {name} — {detail}{(string.IsNullOrWhiteSpace(err) ? "" : $" | Error: {err}")}");
                DiagnosticLogBuffer.Shared.Record("FullTest", $"{name}: {detail}", st == "FAIL" ? "Failed" : "OK", err);
            }
            catch (Exception ex)
            {
                failed++;
                sb.AppendLine($"[FAIL] {name} — Exception: {ex.Message}");
                DiagnosticLogBuffer.Shared.Record("FullTest", name, "Failed", ex.Message);
            }
        }

        sb.AppendLine();
        sb.AppendLine("=== Software, Shell & OS Integrations ===");
        var liveSt = ctx.Store.Current.State;
        var liveCfg = ctx.Store.Current.Config;
        var qs = QuickShareHelper.Detect();
        sb.AppendLine($"[INFO] Language — {liveCfg.Language} | AppTheme={ctx.UiPrefs.Current.AppTheme} | FlyoutTheme={liveCfg.FlyoutTheme ?? "dark"}");
        sb.AppendLine($"[INFO] EnergySaver — Active={liveSt.IsEnergySaverActive}, EcoSync={liveCfg.EnergySaverEcoSync}");
        sb.AppendLine($"[INFO] AutoStart={liveSt.IsAutoStartEnabled} | StartMenuShortcut={liveSt.IsStartMenuShortcutPresent}");
        sb.AppendLine($"[INFO] QuickShare — Google={qs.Google?.Version ?? "not found"}, Samsung={qs.Samsung?.Version ?? "not found"}");
        sb.AppendLine($"[INFO] TouchpadEdgeSliders — Supported={caps.HasTouchpadEdges}, Enabled={liveCfg.TouchpadEdgeSlidersEnabled}, Modifier={liveCfg.TouchpadEdgeSliderModifier}");
        sb.AppendLine($"[INFO] QuickPanelModules — {(ctx.UiPrefs.Current.QuickPanelModules is { Length: > 0 } qm ? string.Join(",", qm) : "Default")}");

        sb.AppendLine();
        sb.AppendLine("=== Hardware Capability Checklist ===");
        sb.AppendLine($"MiCommonInterface - {(caps.HasMifsInterface ? "DETECTED" : "UNDETECTED")}");
        int detected = caps.HasMifsInterface ? 1 : 0;
        foreach (var f in DevUi.Features)
        {
            var rawState = caps.GetFeatureState(f.Selector);
            var (eff, ovr) = caps.ResolveFeature(f.Key, f.Selector, overrides);
            if (rawState == FeatureSupportState.Supported) detected++;
            sb.AppendLine($"{f.Key} - {rawState}{(ovr ? $" [OVERRIDDEN -> {eff}]" : "")}");
        }

        sb.AppendLine();
        sb.AppendLine($"=== Summary: {passed} passed, {failed} failed, {detected} feature(s) detected ===");
        statusText.Text = $"{passed} passed · {failed} failed";
        return sb.ToString();
    }

    private static void ExportFullReport(SettingsContext ctx, DevConsoleState state, TextBlock statusText)
    {
        try
        {
            string header = DevUi.BuildDefaultExportHeader(ctx, state, redact: false);
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string fileName = $"MiManager-Diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.txt";
            string path = Path.Combine(desktop, fileName);
            File.WriteAllText(path, DiagnosticLogBuffer.Shared.ExportReport(header));
            DiagnosticLogBuffer.Shared.Record("Export", fileName, "OK");
            statusText.Text = $"Exported: {fileName}";
            DesktopLaunchService.OpenTextFile(path);
        }
        catch (Exception ex)
        {
            DiagnosticLogBuffer.Shared.Record("Export", "SaveReport", "Failed", ex.Message);
            statusText.Text = $"Export failed: {ex.Message}";
        }
    }
}

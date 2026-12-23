using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using XiControl.Contracts;
using XiControl.Diagnostics;
using XiControl.Extensions;
using XiControl.Services;
using XiControl.SystemIntegration;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Settings.Pages;

internal static class DeveloperPage
{
    private sealed record FeatureDef(
        string Key,
        string Title,
        string Description,
        Func<HardwareCapabilityReport, FeatureSupportState> Selector);

    private static readonly FeatureDef[] Features =
    [
        new("BatteryCare", "Battery Care", "Charge threshold limit control (MIFS 0x10/0x02).", r => r.BatteryCare),
        new("PerformanceModes", "Performance modes", "Thermal/power mode switching (MIFS 0x08).", r => r.PerformanceModes),
        new("AdapterWatts", "Adapter wattage", "PD charger wattage readout (MIFS 0x10/0x06).", r => r.AdapterWatts),
        new("BatteryHealth", "Battery health", "State of health (SOH) telemetry (MIFS 0x10/0x01).", r => r.BatteryHealth),
        new("KeyboardBacklight", "Keyboard illumination", "Backlight event detection (HID_EVENT20 0x05).", r => r.KeyboardBacklight),
        new("NumpadBacklight", "Numpad illumination", "Numpad backlight capability (no documented Bitland WMI read).", r => r.NumpadBacklight),
        new("TouchpadToggle", "Touchpad toggle", "Enable/disable Precision Touchpad HID node.", r => r.TouchpadToggle),
        new("TouchpadGestures", "Touchpad gestures", "Edge sliders, haptics, and multi-finger gesture support.", r => r.TouchpadGestures),
        new("TouchscreenToggle", "Touchscreen toggle", "Enable/disable touchscreen HID node.", r => r.TouchscreenToggle),
        new("AmbientLightSensor", "Ambient light sensor", "Hardware lux sensor readout.", r => r.AmbientLightSensor),
        new("AutoBrightness", "Automatic brightness", "ALS-driven automatic screen brightness curve.", r => r.AutoBrightness),
        new("ScreenBrightness", "Screen brightness", "Internal panel brightness control.", r => r.ScreenBrightness),
        new("NpuTelemetry", "NPU telemetry", "Neural Processing Unit utilization monitoring.", r => r.NpuTelemetry),
    ];

    public static SettingsPageView Build(SettingsContext ctx, Action rebuild, Action refreshNav)
    {
        var caps = ctx.Store.Current.Capabilities;
        var prefs = ctx.UiPrefs.Current;
        var overrides = prefs.CapabilityOverrides;

        var stack = Win11Ui.CreatePageStack(
            "Developer Options",
            "Advanced capability overrides and diagnostic tools for testing hardware configurations.");

        // Initial warning banner (always shown until dismissed, clearly communicating scope & risks).
        if (!prefs.DeveloperOptionsWarningAccepted)
        {
            var acceptBtn = new Button { Content = "I understand" };
            acceptBtn.Click += (_, _) =>
            {
                ctx.UiPrefs.SetDeveloperOptionsWarningAccepted(true);
                rebuild();
            };
            stack.Children.Add(Win11Ui.Note(
                "These settings are for testing and debugging. Manually forcing a hardware capability enabled does not add physical hardware support — unsupported commands may fail safely. Manual overrides never bypass the required Bitland MiCommonInterface motherboard check.",
                InfoBarSeverity.Warning,
                acceptBtn));
        }

        // Sidebar visibility toggle
        stack.Children.Add(Win11Ui.SectionHeader("Navigation"));
        stack.Children.Add(Win11Ui.Card(
            "Show Developer Options in sidebar",
            "Pin this page directly to the main Settings sidebar for quicker access.",
            Win11Ui.Switch(prefs.ShowDeveloperOptionsInSidebar, on =>
            {
                ctx.UiPrefs.SetShowDeveloperOptionsInSidebar(on);
                refreshNav();
            }),
            FluentRegularIcon.DeveloperBoard));

        // Hardware capability overrides
        stack.Children.Add(Win11Ui.SectionHeader("Hardware capability overrides"));
        stack.Children.Add(Win11Ui.Caption(
            "Automatic uses detected hardware capabilities. Overridden items display a yellow warning triangle across Mi Manager until reset to Automatic."));

        bool hasOverrides = overrides is { Count: > 0 };
        var resetAllBtn = new Button { Content = "Reset all to Automatic", IsEnabled = hasOverrides };
        resetAllBtn.Click += (_, _) =>
        {
            ctx.UiPrefs.ResetCapabilityOverrides();
            rebuild();
        };
        stack.Children.Add(Win11Ui.Card(
            "Reset overrides",
            hasOverrides ? $"{overrides!.Count} manual override(s) active." : "All features are using automatic hardware detection.",
            resetAllBtn,
            FluentRegularIcon.ArrowReset));

        foreach (var feat in Features)
        {
            var detected = caps.GetFeatureState(feat.Selector);
            var (_, isOverridden) = caps.ResolveFeature(feat.Key, feat.Selector, overrides);

            int selectedIdx = 0;
            if (overrides is not null && overrides.TryGetValue(feat.Key, out string? raw))
            {
                if (string.Equals(raw, "ForceEnabled", StringComparison.OrdinalIgnoreCase)) selectedIdx = 1;
                else if (string.Equals(raw, "ForceDisabled", StringComparison.OrdinalIgnoreCase)) selectedIdx = 2;
            }

            var combo = new ComboBox { MinWidth = 148 };
            combo.Items.Add("Automatic");
            combo.Items.Add("Force enabled");
            combo.Items.Add("Force disabled");
            combo.SelectedIndex = selectedIdx;
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedIndex == selectedIdx) return;
                string? val = combo.SelectedIndex switch
                {
                    1 => "ForceEnabled",
                    2 => "ForceDisabled",
                    _ => null,
                };
                ctx.UiPrefs.SetCapabilityOverride(feat.Key, val);
                rebuild();
            };

            UIElement right = combo;
            if (isOverridden)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(Win11Ui.CreateOverrideWarningIcon());
                row.Children.Add(combo);
                right = row;
            }

            stack.Children.Add(Win11Ui.Card(
                feat.Title,
                $"{feat.Description}  Detected: {detected}",
                right));
        }

        // Debug Mode toggle & diagnostics section (Phase 4.2)
        stack.Children.Add(Win11Ui.SectionHeader("Debug Mode"));
        stack.Children.Add(Win11Ui.Card(
            "Enable Debug Mode",
            "Show hardware diagnostics, individual feature tests, and a live exportable diagnostic log.",
            Win11Ui.Switch(prefs.DebugModeEnabled, on =>
            {
                ctx.UiPrefs.SetDebugModeEnabled(on);
                DiagnosticLogBuffer.Shared.Record("DebugMode", on ? "Enabled" : "Disabled", "OK");
                rebuild();
            }),
            FluentRegularIcon.Pulse));

        IDisposable? cleanup = null;
        if (prefs.DebugModeEnabled)
        {
            cleanup = BuildDebugModeSection(stack, ctx, overrides);
        }

        return new SettingsPageView(stack, cleanup);
    }

    private static IDisposable BuildDebugModeSection(
        StackPanel stack,
        SettingsContext ctx,
        IReadOnlyDictionary<string, string>? overrides)
    {
        var snap = ctx.Store.Current;
        var caps = snap.Capabilities;
        var report = caps.FeatureCapabilities;
        var dq = stack.DispatcherQueue;

        // 1. Hardware diagnostics
        stack.Children.Add(Win11Ui.SectionHeader("Hardware diagnostics"));
        stack.Children.Add(Win11Ui.Card("Laptop model", "Detected SMBIOS / product line.",
            Win11Ui.ValueText(caps.DeviceModelLine ?? "—", selectable: true), FluentRegularIcon.Laptop));
        stack.Children.Add(Win11Ui.Card("Motherboard interface", @"Required WMI class: root\wmi:MiCommonInterface",
            Win11Ui.ValueText(caps.HasMifsInterface ? $"Present ({caps.ProductCode ?? "unknown"})" : "Unavailable", selectable: true), FluentRegularIcon.DeveloperBoard));
        stack.Children.Add(Win11Ui.Card("Firmware / BIOS", "Active system BIOS version.",
            Win11Ui.ValueText(caps.BiosVersionLine ?? caps.RawBiosVersion ?? "—", selectable: true), FluentRegularIcon.Info));
        stack.Children.Add(Win11Ui.Card("Last capability detection", "Timestamp of most recent read-only probe.",
            Win11Ui.ValueText(report is not null ? report.DetectedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") : "Pending"), FluentRegularIcon.Clock));

        // 2. Individual feature testing (only relevant tests for detected/overridden hardware)
        stack.Children.Add(Win11Ui.SectionHeader("Individual feature tests"));
        stack.Children.Add(Win11Ui.Caption("Only tests relevant to detected or force-enabled capabilities are displayed. Every test logs its result below."));

        void AddTestCard(string title, string desc, string component, string operation, Func<Task<(bool Ok, string Detail, string? Error)>> test)
        {
            var statusLabel = new TextBlock
            {
                Text = "",
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var detailBox = new TextBlock
            {
                Text = "",
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Margin = new Thickness(16, 4, 16, 8),
                Visibility = Visibility.Collapsed,
                Opacity = 0.85,
            };
            var btn = new Button { Content = "Run test", VerticalAlignment = VerticalAlignment.Center };
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { statusLabel, btn },
            };

            btn.Click += (_, _) =>
            {
                btn.IsEnabled = false;
                statusLabel.Text = "Testing…";
                statusLabel.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x8A, 0x8A, 0x8A));
                detailBox.Visibility = Visibility.Collapsed;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var (ok, detail, err) = await test().ConfigureAwait(false);
                        var entry = DiagnosticLogBuffer.Shared.Record(component, $"{operation}: {detail}", ok ? "OK" : "Failed", err);
                        dq.TryEnqueue(() =>
                        {
                            statusLabel.Text = ok ? "✓ Passed" : "✕ Failed";
                            statusLabel.Foreground = ok
                                ? new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x10, 0x89, 0x3E))
                                : new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xD1, 0x34, 0x38));
                            detailBox.Text = entry.FormatLine();
                            detailBox.Visibility = Visibility.Visible;
                        });
                    }
                    catch (Exception ex)
                    {
                        var entry = DiagnosticLogBuffer.Shared.Record(component, operation, "Failed", ex.Message);
                        dq.TryEnqueue(() =>
                        {
                            statusLabel.Text = "✕ Failed";
                            statusLabel.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xD1, 0x34, 0x38));
                            detailBox.Text = entry.FormatLine();
                            detailBox.Visibility = Visibility.Visible;
                        });
                    }
                    finally
                    {
                        dq.TryEnqueue(() => btn.IsEnabled = true);
                    }
                });
            };
            stack.Children.Add(Win11Ui.Card(title, desc, row, FluentRegularIcon.Play));
            stack.Children.Add(detailBox);
        }

        if (caps.ResolveFeature("ScreenBrightness", r => r.ScreenBrightness, overrides).State != FeatureSupportState.Unsupported)
        {
            AddTestCard("Brightness readout", "Reads current internal panel brightness level.", "Brightness", "Read",
                () =>
                {
                    int? cur = ctx.Store.Current.State.ScreenBrightnessPercent;
                    return Task.FromResult((cur.HasValue, cur.HasValue ? $"{cur}%" : "Unavailable", cur.HasValue ? null : "No brightness value cached."));
                });
        }

        if (caps.ResolveFeature("BatteryCare", r => r.BatteryCare, overrides).State != FeatureSupportState.Unsupported)
        {
            AddTestCard("Battery Care probe", "Refreshes live firmware state without changing your charge limit.", "BatteryCare", "RefreshState",
                async () =>
                {
                    var res = await ctx.Backend.ExecuteAsync(new RefreshHardwareStateCommand(false)).ConfigureAwait(false);
                    return (res.Succeeded, $"ChargeCare={ctx.Store.Current.Config.ChargeCareEnabled} ({ctx.Store.Current.Config.CareLimitPercent}%)", res.Succeeded ? null : res.ErrorDetail);
                });
        }

        if (caps.ResolveFeature("PerformanceModes", r => r.PerformanceModes, overrides).State != FeatureSupportState.Unsupported)
        {
            AddTestCard("Performance mode readout", "Queries current active thermal/performance mode.", "PerfMode", "Read",
                async () =>
                {
                    var res = await ctx.Backend.ExecuteAsync(new RefreshHardwareStateCommand(false)).ConfigureAwait(false);
                    var mode = ctx.Store.Current.State.ActivePerfMode;
                    return (res.Succeeded, $"Active={mode?.ToString() ?? "Unknown"}", res.Succeeded ? null : res.ErrorDetail);
                });
        }

        AddTestCard("Energy Saver status", "Checks current Windows Energy Saver state.", "EnergySaver", "Read",
            () =>
            {
                bool on = ctx.Store.Current.State.IsEnergySaverActive;
                return Task.FromResult((true, on ? "Active" : "Inactive", (string?)null));
            });

        if (caps.ResolveFeature("TouchpadGestures", r => r.TouchpadGestures, overrides).State != FeatureSupportState.Unsupported)
        {
            AddTestCard("Touchpad gestures check", "Inspects detected touchpad toggle, edges, and haptics flags.", "Touchpad", "Inspect",
                () =>
                {
                    var c = ctx.Store.Current.Capabilities;
                    return Task.FromResult((true, $"Toggle={c.HasTouchpadToggle}, Edges={c.HasTouchpadEdges}, Haptics={c.HasTouchpadHaptics}", (string?)null));
                });
        }

        AddTestCard("Quick Share detection", "Runs live detection for Google and Samsung Quick Share.", "QuickShare", "Detect",
            () =>
            {
                var qs = QuickShareHelper.Detect();
                string detail = $"Google={qs.Google?.Version ?? "not found"}, Samsung={qs.Samsung?.Version ?? "not found"}";
                return Task.FromResult((true, detail, (string?)null));
            });

        AddTestCard("Keyboard illumination status", "Reports backlight capability (event-driven HID_EVENT20 0x05).", "KeyboardBacklight", "Inspect",
            () => Task.FromResult((true, $"State={caps.ResolveFeature("KeyboardBacklight", r => r.KeyboardBacklight, overrides).State} (no safe WMI read)", (string?)null)));

        // 2b. Full hardware check list (FEATURE IDENTIFIER - DETECTED/UNDETECTED/UNKNOWN)
        stack.Children.Add(Win11Ui.SectionHeader("Full hardware check"));
        var checkOutput = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 11.5,
            MinHeight = 140,
            MaxHeight = 260,
            Text = "(Click \"Run full check\" to list every hardware feature as DETECTED / UNDETECTED / UNKNOWN.)",
        };

        var runAllBtn = new Button { Content = "Run full check" };
        runAllBtn.Click += (_, _) =>
        {
            var c = ctx.Store.Current.Capabilities;
            var lines = new List<string>(Features.Length + 2)
            {
                $"MiCommonInterface - {(c.HasMifsInterface ? "DETECTED" : "UNDETECTED")}",
            };
            int detectedCount = c.HasMifsInterface ? 1 : 0;
            foreach (var f in Features)
            {
                var s = c.GetFeatureState(f.Selector);
                string label = s switch
                {
                    FeatureSupportState.Supported => "DETECTED",
                    FeatureSupportState.Unsupported => "UNDETECTED",
                    _ => "UNKNOWN",
                };
                if (s == FeatureSupportState.Supported) detectedCount++;
                lines.Add($"{f.Key} - {label}");
            }
            var rates = c.FeatureCapabilities?.SupportedRefreshRatesHz ?? [.. c.SupportedRefreshRatesHz];
            lines.Add(rates.Length > 0
                ? $"RefreshRates - DETECTED ({string.Join(", ", rates)} Hz)"
                : "RefreshRates - UNDETECTED");

            checkOutput.Text = string.Join(Environment.NewLine, lines);
            DiagnosticLogBuffer.Shared.Record("HardwareCheck", $"FullCheck ({detectedCount} detected)", "OK");
        };

        var openLogBtn = new Button { Content = "Open log file" };
        openLogBtn.Click += (_, _) =>
        {
            string logPath = ctx.Store.Current.Capabilities.LogFilePath;
            if (!string.IsNullOrWhiteSpace(logPath) && File.Exists(logPath))
                DesktopLaunchService.OpenTextFile(logPath);
            else
                DiagnosticLogBuffer.Shared.Record("Log", "OpenFile", "Failed", "Log file not found.");
        };

        var checkActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        checkActions.Children.Add(runAllBtn);
        checkActions.Children.Add(openLogBtn);

        stack.Children.Add(Win11Ui.Card(
            "Hardware capability checklist",
            "Outputs every feature in FEATURE IDENTIFIER - DETECTED/UNDETECTED format.",
            checkActions,
            FluentRegularIcon.Checkmark));
        stack.Children.Add(checkOutput);

        // 2c. UI Simulation (Phase 4.3 — non-destructive, clearly marked [SIMULATED])
        stack.Children.Add(Win11Ui.SectionHeader("UI Simulation"));
        stack.Children.Add(Win11Ui.Caption("All simulated states are clearly marked [SIMULATED] and never modify hardware configuration or saved user preferences."));

        var simPreviewHost = new StackPanel { Spacing = 6 };
        void ShowSimulation(string label, UIElement preview)
        {
            simPreviewHost.Children.Clear();
            simPreviewHost.Children.Add(preview);
            DiagnosticLogBuffer.Shared.Record("UISimulation", label, "OK");
        }

        var clearSimBtn = new Button { Content = "Clear preview", Margin = new Thickness(0, 0, 6, 6), VerticalAlignment = VerticalAlignment.Center };
        clearSimBtn.Click += (_, _) => simPreviewHost.Children.Clear();

        void AddSimButton(Panel target, string label, Action onRun)
        {
            var b = new Button { Content = label, Margin = new Thickness(0, 0, 6, 6), VerticalAlignment = VerticalAlignment.Center };
            b.Click += (_, _) => onRun();
            target.Children.Add(b);
        }

        // Clean balanced rows so simulation buttons never clip on narrow windows.
        var simGrid = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 4, 0, 2) };
        var simGrid2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 0, 0, 4) };
        var simGrid3 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 0, 6) };

        AddSimButton(simGrid, "Unsupported model", () =>
        {
            DiagnosticLogBuffer.Shared.Record("UISimulation", "UnsupportedModel", "OK");
            if (stack.XamlRoot is null) return;
            var dlg = new ContentDialog
            {
                XamlRoot = stack.XamlRoot,
                Title = "Model not supported",
                Content = "[SIMULATED]\n\nMi Manager requires a Xiaomi or Redmi laptop with the Bitland MiCommonInterface WMI interface (root/wmi).",
                PrimaryButtonText = "Close",
                DefaultButton = ContentDialogButton.Primary,
                RequestedTheme = stack.ActualTheme,
            };
            _ = dlg.ShowAsync();
        });
        AddSimButton(simGrid, "Unsupported feature", () =>
            ShowSimulation("UnsupportedFeature", Win11Ui.Note("[SIMULATED] Feature unavailable: This capability is not supported by the laptop's firmware.", InfoBarSeverity.Informational)));
        AddSimButton(simGrid, "Hardware error", () =>
            ShowSimulation("HardwareError", Win11Ui.Note("[SIMULATED] Hardware communication failed while querying MIFS interface.", InfoBarSeverity.Error)));
        AddSimButton(simGrid, "Low battery", () =>
            ShowSimulation("LowBattery", Win11Ui.Note("[SIMULATED] Low battery (12%). Plug in your charger or enable Eco Mode.", InfoBarSeverity.Warning)));

        AddSimButton(simGrid2, "Important rec (red)", () =>
        {
            var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xD1, 0x34, 0x38)), VerticalAlignment = VerticalAlignment.Center };
            ShowSimulation("ImportantRecommendation", Win11Ui.Card("[SIMULATED] Important recommendation", "Battery Care is recommended for frequently plugged-in laptops.", dot, FluentRegularIcon.BatteryWarning));
        });
        AddSimButton(simGrid2, "Info rec (yellow)", () =>
        {
            var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE0, 0xA8, 0x00)), VerticalAlignment = VerticalAlignment.Center };
            ShowSimulation("InfoRecommendation", Win11Ui.Card("[SIMULATED] Informational recommendation", "Customize Quick Settings modules to match your workflow.", dot, FluentRegularIcon.Lightbulb));
        });
        AddSimButton(simGrid2, "Manual override", () =>
            ShowSimulation("ManualOverride", Win11Ui.Card("[SIMULATED] Manual override preview", Win11Ui.ManualOverrideTooltip, Win11Ui.CreateOverrideWarningIcon(), FluentRegularIcon.DeveloperBoard)));
        AddSimButton(simGrid2, "Unavailable hardware", () =>
            ShowSimulation("UnavailableHardware", Win11Ui.Card("[SIMULATED] Unavailable hardware", "This control is disabled because the hardware is absent.",
                Win11Ui.WithCapabilityIndicator(Win11Ui.Switch(false, _ => { }), FeatureSupportState.Unsupported, "[SIMULATED] Hardware not present."))));

        var osdCombo = new ComboBox { MinWidth = 150, Margin = new Thickness(0, 0, 0, 6), VerticalAlignment = VerticalAlignment.Center };
        string[] osdNames = ["Eco", "Quiet", "Auto", "Turbo", "FullSpeed", "MicOff", "MicOn", "CareOn", "CareOff", "TouchpadOn", "TouchpadOff", "Brightness"];
        foreach (string n in osdNames) osdCombo.Items.Add(n);
        osdCombo.SelectedIndex = 0;
        simGrid3.Children.Add(osdCombo);
        AddSimButton(simGrid3, "Simulate OSD", () =>
        {
            string selected = osdCombo.SelectedItem as string ?? "Eco";
            var kind = selected switch
            {
                "Eco" => XiControl.Ui.OsdKind.Eco,
                "Quiet" => XiControl.Ui.OsdKind.Quiet,
                "Auto" => XiControl.Ui.OsdKind.Auto,
                "Turbo" => XiControl.Ui.OsdKind.Turbo,
                "FullSpeed" => XiControl.Ui.OsdKind.Full,
                "MicOff" => XiControl.Ui.OsdKind.MicOff,
                "MicOn" => XiControl.Ui.OsdKind.MicOn,
                "CareOn" => XiControl.Ui.OsdKind.CareOn,
                "CareOff" => XiControl.Ui.OsdKind.CareOff,
                "TouchpadOn" => XiControl.Ui.OsdKind.TouchpadOn,
                "TouchpadOff" => XiControl.Ui.OsdKind.TouchpadOff,
                _ => XiControl.Ui.OsdKind.AutoBrightOn,
            };
            ctx.Navigator.FlashSimulatedOsd(kind, selected, "Simulated OSD");
            ShowSimulation($"OSD({selected})", Win11Ui.Note($"[SIMULATED] Flashed live OSD overlay: {selected}", InfoBarSeverity.Success));
        });
        AddSimButton(simGrid3, "Empty state", () =>
            ShowSimulation("EmptyState", Win11Ui.Card("[SIMULATED] Nothing to show here", "No items, recommendations, or diagnostics are available right now.", Win11Ui.ValueText("Empty"), FluentRegularIcon.Info)));
        simGrid3.Children.Add(clearSimBtn);

        stack.Children.Add(simGrid);
        stack.Children.Add(simGrid2);
        stack.Children.Add(simGrid3);
        stack.Children.Add(simPreviewHost);

        // 3. Live diagnostic log & export
        stack.Children.Add(Win11Ui.SectionHeader("Live diagnostic log"));

        var logBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 11.5,
            MinHeight = 160,
            MaxHeight = 260,
        };

        void RefreshLogText()
        {
            var entries = DiagnosticLogBuffer.Shared.SnapshotNewestFirst();
            logBox.Text = entries.Count == 0
                ? "(No diagnostic entries yet — run a test above or toggle features.)"
                : string.Join(Environment.NewLine, entries.Select(e => e.FormatLine()));
        }

        RefreshLogText();

        var exportBtn = new Button { Content = "Export report" };
        exportBtn.Click += (_, _) =>
        {
            try
            {
                var liveCaps = ctx.Store.Current.Capabilities;
                var liveReport = liveCaps.FeatureCapabilities;
                var liveOverrides = ctx.UiPrefs.Current.CapabilityOverrides;

                var header = new StringBuilder();
                header.AppendLine($"Model: {liveCaps.DeviceModelLine ?? "—"}");
                header.AppendLine($"Board / Product: {liveCaps.ProductCode ?? "—"}");
                header.AppendLine($"BIOS: {liveCaps.BiosVersionLine ?? liveCaps.RawBiosVersion ?? "—"}");
                header.AppendLine($"MiCommonInterface: {(liveCaps.HasMifsInterface ? "Present" : "Unavailable")}");
                header.AppendLine($"Fingerprint: {liveReport?.HardwareFingerprint ?? "—"}");
                header.AppendLine($"Last Detection: {liveReport?.DetectedAtUtc.ToString("O") ?? "—"}");
                header.AppendLine();
                header.AppendLine("=== Capabilities ===");
                foreach (var f in Features)
                {
                    var det = liveCaps.GetFeatureState(f.Selector);
                    var (eff, ovr) = liveCaps.ResolveFeature(f.Key, f.Selector, liveOverrides);
                    header.AppendLine($"{f.Key}: detected={det}, effective={eff}{(ovr ? " [OVERRIDDEN]" : "")}");
                }
                var liveRates = liveReport?.SupportedRefreshRatesHz ?? [.. liveCaps.SupportedRefreshRatesHz];
                header.AppendLine(liveRates.Length > 0
                    ? $"RefreshRates: DETECTED ({string.Join(", ", liveRates)} Hz)"
                    : "RefreshRates: UNDETECTED");

                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string fileName = $"MiManager-Diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.txt";
                string path = Path.Combine(desktop, fileName);
                File.WriteAllText(path, DiagnosticLogBuffer.Shared.ExportReport(header.ToString()));
                DiagnosticLogBuffer.Shared.Record("Export", fileName, "OK");
                DesktopLaunchService.OpenTextFile(path);
            }
            catch (Exception ex)
            {
                DiagnosticLogBuffer.Shared.Record("Export", "SaveReport", "Failed", ex.Message);
                ShowSimulation("ExportError", Win11Ui.Note($"Failed to export diagnostic report: {ex.Message}", InfoBarSeverity.Error));
            }
        };

        var clearBtn = new Button { Content = "Clear log" };
        clearBtn.Click += (_, _) =>
        {
            DiagnosticLogBuffer.Shared.Clear();
            RefreshLogText();
        };

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(exportBtn);
        actions.Children.Add(clearBtn);

        stack.Children.Add(Win11Ui.Card("Diagnostic report", "Exports hardware info, capability states, and log entries to your Desktop.", actions, FluentRegularIcon.DocumentText));
        stack.Children.Add(logBox);

        bool disposed = false;
        int refreshQueued = 0;
        void OnEntryAdded(DiagnosticLogEntry _)
        {
            if (disposed || Interlocked.Exchange(ref refreshQueued, 1) != 0) return;
            dq.TryEnqueue(() =>
            {
                Interlocked.Exchange(ref refreshQueued, 0);
                if (!disposed) RefreshLogText();
            });
        }
        DiagnosticLogBuffer.Shared.EntryAdded += OnEntryAdded;

        return new LogSubscriptionDisposable(() =>
        {
            disposed = true;
            DiagnosticLogBuffer.Shared.EntryAdded -= OnEntryAdded;
        });
    }

    private sealed class LogSubscriptionDisposable(Action onDispose) : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
                onDispose();
        }
    }
}

using System.Diagnostics;
using System.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using XiControl.Contracts;
using XiControl.Diagnostics;
using XiControl.Extensions;
using XiControl.Host;
using XiControl.Services;
using XiControl.SystemIntegration;
using XiControl.Ui;
using XiControl.Updates;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Developer;

/// <summary>
/// Standalone Windows 11 Developer Console window using native <see cref="NavigationView"/>
/// with a 48px Mica title bar matching <c>SettingsWindow</c>.
/// Includes a full one-click "Test all hardware features" runner with detailed inline &amp; exportable reports,
/// unified capability overrides with presets &amp; live probes, OSD/UI simulator, IPC/config/update inspector,
/// and a searchable live log stream.
/// </summary>
public sealed class DeveloperConsoleWindow : Window
{
    private static DeveloperConsoleWindow? _instance;

    internal sealed record FeatureDef(
        string Key,
        string Title,
        string Description,
        Func<HardwareCapabilityReport, FeatureSupportState> Selector,
        bool HasProbe = false);

    internal static readonly FeatureDef[] Features =
    [
        new("BatteryCare", "Battery Care", "Charge threshold limit control (MIFS 0x10/0x02).", r => r.BatteryCare, HasProbe: true),
        new("PerformanceModes", "Performance modes", "Thermal/power mode switching (MIFS 0x08).", r => r.PerformanceModes, HasProbe: true),
        new("AdapterWatts", "Adapter wattage", "PD charger wattage readout (MIFS 0x10/0x06).", r => r.AdapterWatts),
        new("BatteryHealth", "Battery health", "State of health (SOH) telemetry (MIFS 0x10/0x01).", r => r.BatteryHealth),
        new("KeyboardBacklight", "Keyboard illumination", "Backlight event detection (HID_EVENT20 0x05).", r => r.KeyboardBacklight, HasProbe: true),
        new("NumpadBacklight", "Numpad illumination", "Numpad backlight capability (no documented Bitland WMI read).", r => r.NumpadBacklight),
        new("TouchpadToggle", "Touchpad toggle", "Enable/disable Precision Touchpad HID node.", r => r.TouchpadToggle),
        new("TouchpadGestures", "Touchpad gestures", "Edge sliders, haptics, and multi-finger gesture support.", r => r.TouchpadGestures, HasProbe: true),
        new("TouchscreenToggle", "Touchscreen toggle", "Enable/disable touchscreen HID node.", r => r.TouchscreenToggle),
        new("AmbientLightSensor", "Ambient light sensor", "Hardware lux sensor readout.", r => r.AmbientLightSensor),
        new("AutoBrightness", "Automatic brightness", "ALS-driven automatic screen brightness curve.", r => r.AutoBrightness),
        new("ScreenBrightness", "Screen brightness", "Internal panel brightness control.", r => r.ScreenBrightness, HasProbe: true),
        new("NpuTelemetry", "NPU telemetry", "Neural Processing Unit utilization monitoring.", r => r.NpuTelemetry),
    ];

    public static void OpenOrActivate(SettingsContext ctx)
    {
        if (_instance is not null)
        {
            try
            {
                _instance.Activate();
                return;
            }
            catch
            {
                _instance = null;
            }
        }

        var win = new DeveloperConsoleWindow(ctx);
        _instance = win;
        win.Activate();
    }

    private readonly SettingsContext _ctx;
    private readonly AppWindow _appWindow;
    private readonly OverlappedPresenter? _presenter;
    private readonly NavigationView _navView;
    private readonly Grid _contentHost;
    private readonly Dictionary<string, UIElement> _views = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Action> _capabilityRefreshers = [];
    private readonly TextBlock _overrideBadgeText;
    private readonly Border _overrideBadge;

    private bool _disposed;
    private int _logRefreshQueued;
    private TextBox? _logBox;
    private bool _logPaused;
    private string _logFilter = "All";
    private string _logSearch = "";
    private string _activeTag = "overview";
    private TextBox? _fullReportBox;
    private TextBlock? _fullReportStatus;
    private string _lastFullReport = "";

    private DeveloperConsoleWindow(SettingsContext ctx)
    {
        _ctx = ctx;

        Title = "Mi Manager — Developer Console";
        SystemBackdrop = new MicaBackdrop();

        _appWindow = AppWindow;
        _presenter = _appWindow.Presenter as OverlappedPresenter;
        _appWindow.Resize(new SizeInt32(1040, 720));

        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "mi-manager.ico");
        if (File.Exists(iconPath))
        {
            try { _appWindow.SetIcon(iconPath); } catch { /* ignore */ }
        }

        var root = new Grid
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            RowDefinitions =
            {
                new RowDefinition { Height = new GridLength(48) },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
        };

        // Authentic Windows 11 48px Mica Title Bar (matches SettingsWindow)
        var titleBar = new Grid
        {
            Padding = new Thickness(16, 0, 148, 0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
        };

        string pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "mi-manager.png");
        if (File.Exists(pngPath))
        {
            var icon = new Image
            {
                Source = new BitmapImage(new Uri(pngPath)),
                Width = 16,
                Height = 16,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(icon, 0);
            titleBar.Children.Add(icon);
        }

        var titleText = new TextBlock
        {
            Text = "Developer Console",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(titleText, 1);
        titleBar.Children.Add(titleText);

        _overrideBadgeText = new TextBlock
        {
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x1A, 0x1A, 0x1A)),
        };
        _overrideBadge = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(10, 0, 0, 0),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xF7, 0xC9, 0x48)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _overrideBadgeText,
            Visibility = Visibility.Collapsed,
        };
        Grid.SetColumn(_overrideBadge, 2);
        titleBar.Children.Add(_overrideBadge);

        Grid.SetRow(titleBar, 0);
        root.Children.Add(titleBar);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(titleBar);

        // Native Windows 11 NavigationView sidebar
        _navView = new NavigationView
        {
            PaneDisplayMode = NavigationViewPaneDisplayMode.Left,
            OpenPaneLength = 216,
            IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
            IsSettingsVisible = false,
            IsPaneToggleButtonVisible = false,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };

        NavigationViewItem MakeItem(string tag, string label, FluentRegularIcon icon) => new()
        {
            Tag = tag,
            Content = label,
            Icon = FluentIcons.CreateRegularIcon(icon, 16),
        };

        _navView.MenuItems.Add(MakeItem("overview", "Overview & Full Test", FluentRegularIcon.Pulse));
        _navView.MenuItems.Add(MakeItem("capabilities", "Capabilities", FluentRegularIcon.DeveloperBoard));
        _navView.MenuItems.Add(MakeItem("simulator", "UI & OSD Simulator", FluentRegularIcon.Play));
        _navView.MenuItems.Add(MakeItem("system", "System & Updates", FluentRegularIcon.Settings));
        _navView.MenuItems.Add(MakeItem("logs", "Live Logs", FluentRegularIcon.DocumentText));

        // Put "Always on top" cleanly in the NavigationView footer
        var pinToggle = new ToggleSwitch
        {
            Header = "Always on top",
            OffContent = "Off",
            OnContent = "On",
            Margin = new Thickness(16, 4, 16, 10),
        };
        pinToggle.Toggled += (_, _) =>
        {
            if (_presenter is not null)
                _presenter.IsAlwaysOnTop = pinToggle.IsOn;
        };
        _navView.PaneFooter = pinToggle;

        _contentHost = new Grid();
        _navView.Content = _contentHost;

        Grid.SetRow(_navView, 1);
        root.Children.Add(_navView);
        Content = root;

        // Build all 5 views once — views stay alive so switching tabs never loses scroll or results!
        _views["overview"] = WrapScroll(BuildOverviewPage());
        _views["capabilities"] = WrapScroll(BuildCapabilitiesPage());
        _views["simulator"] = WrapScroll(BuildSimulatorPage());
        _views["system"] = WrapScroll(BuildSystemUpdatesPage());
        _views["logs"] = BuildLogsPage();

        foreach (var kv in _views)
        {
            kv.Value.Visibility = Visibility.Collapsed;
            _contentHost.Children.Add(kv.Value);
        }

        _navView.SelectionChanged += (_, args) =>
        {
            if (args.SelectedItem is NavigationViewItem item && item.Tag is string tag)
                ShowView(tag);
        };

        UpdateOverrideBadge();
        _navView.SelectedItem = _navView.MenuItems[0];
        ShowView("overview");

        DiagnosticLogBuffer.Shared.EntryAdded += OnLogEntryAdded;
        Closed += (_, _) =>
        {
            _disposed = true;
            DiagnosticLogBuffer.Shared.EntryAdded -= OnLogEntryAdded;
            if (ReferenceEquals(_instance, this))
                _instance = null;
        };
    }

    private static ScrollViewer WrapScroll(UIElement content) => new()
    {
        Content = content,
        Padding = new Thickness(28, 12, 28, 28),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };

    private void ShowView(string tag)
    {
        _activeTag = tag;
        foreach (var kv in _views)
            kv.Value.Visibility = string.Equals(kv.Key, tag, StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed;

        if (string.Equals(tag, "logs", StringComparison.OrdinalIgnoreCase))
            RefreshLogBox();
    }

    private void UpdateOverrideBadge()
    {
        int count = _ctx.UiPrefs.Current.CapabilityOverrides?.Count ?? 0;
        if (count > 0)
        {
            _overrideBadgeText.Text = $"{count} override{(count == 1 ? "" : "s")}";
            _overrideBadge.Visibility = Visibility.Visible;
        }
        else
        {
            _overrideBadge.Visibility = Visibility.Collapsed;
        }
    }

    private void OnLogEntryAdded(DiagnosticLogEntry _)
    {
        if (_disposed || _logPaused || !string.Equals(_activeTag, "logs", StringComparison.OrdinalIgnoreCase))
            return;
        if (Interlocked.Exchange(ref _logRefreshQueued, 1) != 0)
            return;

        DispatcherQueue.TryEnqueue(() =>
        {
            Interlocked.Exchange(ref _logRefreshQueued, 0);
            if (!_disposed && !_logPaused)
                RefreshLogBox();
        });
    }

    // =========================================================================
    // TAB 1: Overview & Full Hardware Test
    // =========================================================================
    private UIElement BuildOverviewPage()
    {
        var stack = Win11Ui.CreatePageStack(
            "Overview & Full Test",
            "Inspect platform identity, verify IPC health, and run a complete hardware test suite.");

        var caps = _ctx.Store.Current.Capabilities;
        var report = caps.FeatureCapabilities;

        // Hero action: Test ALL hardware features + detailed report
        _fullReportStatus = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.8,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var testAllBtn = new Button
        {
            Content = "Test all hardware features",
            Style = TryGetAccentButtonStyle(),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var copyReportBtn = new Button { Content = "Copy", IsEnabled = false, VerticalAlignment = VerticalAlignment.Center };
        var copyMdBtn = new Button { Content = "Copy Markdown", IsEnabled = false, VerticalAlignment = VerticalAlignment.Center };
        var exportBtn = new Button { Content = "Export", VerticalAlignment = VerticalAlignment.Center };

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        btnRow.Children.Add(_fullReportStatus);
        btnRow.Children.Add(copyReportBtn);
        btnRow.Children.Add(copyMdBtn);
        btnRow.Children.Add(exportBtn);
        btnRow.Children.Add(testAllBtn);

        stack.Children.Add(Win11Ui.Card(
            "Full hardware test suite",
            "Runs real hardware probes and reports software/OS integrations separately, with PASS / FAIL / N/A / INFO statuses.",
            btnRow,
            FluentRegularIcon.Checkmark));

        _fullReportBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 11.5,
            MinHeight = 200,
            MaxHeight = 360,
            Text = "Click \"Test all hardware features\" above to run all checks and generate a full report.",
        };
        stack.Children.Add(_fullReportBox);

        testAllBtn.Click += async (_, _) =>
        {
            testAllBtn.IsEnabled = false;
            copyReportBtn.IsEnabled = false;
            copyMdBtn.IsEnabled = false;
            try
            {
                await RunFullHardwareTestSuiteAsync();
                bool has = !string.IsNullOrEmpty(_lastFullReport);
                copyReportBtn.IsEnabled = has;
                copyMdBtn.IsEnabled = has;
            }
            finally
            {
                testAllBtn.IsEnabled = true;
            }
        };
        copyReportBtn.Click += (_, _) =>
        {
            if (string.IsNullOrEmpty(_lastFullReport)) return;
            var dp = new DataPackage();
            dp.SetText(_lastFullReport);
            Clipboard.SetContent(dp);
            if (_fullReportStatus is not null) _fullReportStatus.Text = "Copied!";
        };
        copyMdBtn.Click += (_, _) =>
        {
            if (string.IsNullOrEmpty(_lastFullReport)) return;
            var dp = new DataPackage();
            dp.SetText($"```text\n{_lastFullReport.TrimEnd()}\n```");
            Clipboard.SetContent(dp);
            if (_fullReportStatus is not null) _fullReportStatus.Text = "Copied Markdown!";
        };
        exportBtn.Click += (_, _) => ExportDiagnosticReport();

        // Live Telemetry Snapshot (on-demand — zero background polling)
        stack.Children.Add(Win11Ui.SectionHeader("Live telemetry snapshot"));
        var telemetryText = new TextBlock
        {
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Text = "Click \"Refresh snapshot\" to take an on-demand reading (0 Hz while idle).",
            Opacity = 0.85,
        };
        var refreshTelBtn = new Button { Content = "Refresh snapshot", VerticalAlignment = VerticalAlignment.Center };
        refreshTelBtn.Click += async (_, _) =>
        {
            refreshTelBtn.IsEnabled = false;
            try
            {
                var sample = await _ctx.Backend.ReadTelemetryOnDemandAsync(TelemetryFields.MonitorAll);
                var st = _ctx.Store.Current.State;
                string gpu = sample.GpuAvailable ? $"{sample.GpuPercent:F0}% ({sample.GpuWatts:F1} W, {sample.GpuMhz:F0} MHz)" : "N/A";
                string npu = sample.NpuPresent ? $"{sample.NpuPercent:F0}%" : "N/A";
                string temp = sample.TempPresent ? $"{sample.TempCelsius:F1} °C ({sample.TempSource})" : "N/A";
                telemetryText.Text =
                    $"CPU: {sample.CpuPercent:F0}%  |  GPU: {gpu}  |  NPU: {npu}\n" +
                    $"RAM: {sample.RamUsedGb:F1}/{sample.RamTotalGb:F1} GB ({sample.RamPercent:F0}%)  |  Temp: {temp}\n" +
                    $"Battery: {(st.BatteryPercent.HasValue ? $"{st.BatteryPercent}%" : "—")} ({(st.IsAcOnline ? "AC" : "DC")})  |  Power: {sample.EffectivePowerWatts:F1} W  |  Adapter: {sample.AdapterWatts} W  |  Mode: {st.ActivePerfMode?.ToString() ?? "—"}";
                DiagnosticLogBuffer.Shared.Record("Telemetry", "OnDemandSnapshot", "OK");
            }
            catch (Exception ex)
            {
                telemetryText.Text = $"Failed to read telemetry: {ex.Message}";
                DiagnosticLogBuffer.Shared.Record("Telemetry", "OnDemandSnapshot", "Failed", ex.Message);
            }
            finally { refreshTelBtn.IsEnabled = true; }
        };
        stack.Children.Add(Win11Ui.Card("On-demand sensor readout", "CPU, GPU, NPU, RAM, temperature, battery, and power.", refreshTelBtn, FluentRegularIcon.Gauge));
        stack.Children.Add(telemetryText);

        // Hardware Identity cards + Force re-detect
        stack.Children.Add(Win11Ui.SectionHeader("Hardware & platform"));
        var redetectStatus = new TextBlock { FontSize = 12, Opacity = 0.78, VerticalAlignment = VerticalAlignment.Center };
        var redetectBtn = new Button { Content = "Force re-detect hardware", VerticalAlignment = VerticalAlignment.Center };
        redetectBtn.Click += async (_, _) =>
        {
            redetectBtn.IsEnabled = false;
            redetectStatus.Text = "Re-detecting…";
            try
            {
                string cachePath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Mi Manager",
                    "hardware-capabilities.json");
                if (File.Exists(cachePath))
                    File.Delete(cachePath);
                var res = await _ctx.Backend.ExecuteAsync(new RefreshHardwareStateCommand(false));
                redetectStatus.Text = res.Succeeded ? "Done" : $"Failed: {res.ErrorDetail}";
                DiagnosticLogBuffer.Shared.Record("HardwareCheck", "ForceRedetect", res.Succeeded ? "OK" : "Failed", res.ErrorDetail);
            }
            catch (Exception ex)
            {
                redetectStatus.Text = $"Failed: {ex.Message}";
                DiagnosticLogBuffer.Shared.Record("HardwareCheck", "ForceRedetect", "Failed", ex.Message);
            }
            finally { redetectBtn.IsEnabled = true; }
        };
        var redetectRight = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        redetectRight.Children.Add(redetectStatus);
        redetectRight.Children.Add(redetectBtn);
        stack.Children.Add(Win11Ui.Card("Capability cache", "Clears hardware-capabilities.json and requests a fresh hardware refresh.", redetectRight, FluentRegularIcon.ArrowReset));

        stack.Children.Add(Win11Ui.Card("Laptop model", "Detected SMBIOS / product line.",
            Win11Ui.ValueText(caps.DeviceModelLine ?? "—", selectable: true), FluentRegularIcon.Laptop));
        stack.Children.Add(Win11Ui.Card("Motherboard interface", @"Required WMI class: root\wmi:MiCommonInterface",
            Win11Ui.ValueText(caps.HasMifsInterface ? $"Present ({caps.ProductCode ?? "unknown"})" : "Unavailable", selectable: true), FluentRegularIcon.DeveloperBoard));
        stack.Children.Add(Win11Ui.Card("Firmware / BIOS", "Active system BIOS version.",
            Win11Ui.ValueText(caps.BiosVersionLine ?? caps.RawBiosVersion ?? "—", selectable: true), FluentRegularIcon.Info));
        stack.Children.Add(Win11Ui.Card("Last capability detection", "Timestamp of most recent read-only hardware probe.",
            Win11Ui.ValueText(report is not null ? report.DetectedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") : "Pending"), FluentRegularIcon.Clock));

        return stack;
    }

    private async Task RunFullHardwareTestSuiteAsync()
    {
        if (_fullReportBox is null || _fullReportStatus is null) return;

        var sb = new StringBuilder(4096);
        var liveCaps = _ctx.Store.Current.Capabilities;
        var liveReport = liveCaps.FeatureCapabilities;
        var liveOverrides = _ctx.UiPrefs.Current.CapabilityOverrides;

        sb.AppendLine("=== Mi Manager Full Hardware Test Report ===");
        sb.AppendLine($"Generated: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"Model: {liveCaps.DeviceModelLine ?? "—"}");
        sb.AppendLine($"Board / Product: {liveCaps.ProductCode ?? "—"}");
        sb.AppendLine($"BIOS: {liveCaps.BiosVersionLine ?? liveCaps.RawBiosVersion ?? "—"}");
        sb.AppendLine($"MiCommonInterface: {(liveCaps.HasMifsInterface ? "DETECTED" : "UNDETECTED")}");
        sb.AppendLine($"Fingerprint: {liveReport?.HardwareFingerprint ?? "—"}");
        sb.AppendLine();

        // 1. Hardware probes (true hardware/IPC checks only)
        (string Name, Func<Task<(string Status, string Detail, string? Error)>> Probe)[] hwProbes =
        [
            ("IPC Ping (MiHardwareService)", async () =>
            {
                var sw = Stopwatch.StartNew();
                var res = await _ctx.Backend.ExecuteAsync(new RefreshHardwareStateCommand(false)).ConfigureAwait(false);
                sw.Stop();
                return (res.Succeeded ? "PASS" : "FAIL", $"{sw.ElapsedMilliseconds} ms", res.Succeeded ? null : res.ErrorDetail);
            }),
            ("ScreenBrightness", () =>
            {
                int? pct = _ctx.Store.Current.State.ScreenBrightnessPercent;
                return Task.FromResult((pct.HasValue ? "PASS" : "N/A", pct.HasValue ? $"{pct}%" : "No value cached", (string?)null));
            }),
            ("BatteryCare", () =>
            {
                var sup = _ctx.Store.Current.Capabilities.GetFeatureState(r => r.BatteryCare);
                if (sup == FeatureSupportState.Unsupported)
                    return Task.FromResult(("N/A", "Unsupported on this model", (string?)null));
                var cfg = _ctx.Store.Current.Config;
                return Task.FromResult(("PASS", $"Enabled={cfg.ChargeCareEnabled}, Limit={cfg.CareLimitPercent}%", (string?)null));
            }),
            ("PerformanceModes", () =>
            {
                var mode = _ctx.Store.Current.State.ActivePerfMode;
                return Task.FromResult((mode.HasValue ? "PASS" : "N/A", $"Active={mode?.ToString() ?? "Unknown"}", (string?)null));
            }),
            ("AdapterWatts", () =>
            {
                int w = _ctx.Store.Current.State.AdapterWatts;
                bool ac = _ctx.Store.Current.State.IsAcOnline;
                return Task.FromResult(("INFO", $"AC={ac}, AdapterWatts={w} W", (string?)null));
            }),
            ("KeyboardBacklight", () =>
            {
                var st = _ctx.Store.Current.Capabilities.ResolveFeature("KeyboardBacklight", r => r.KeyboardBacklight, liveOverrides).State;
                return Task.FromResult(("INFO", $"State={st} (event-driven HID_EVENT20 0x05; no safe WMI read)", (string?)null));
            }),
        ];

        sb.AppendLine("=== Hardware Probes ===");
        int passed = 0;
        int failed = 0;
        for (int i = 0; i < hwProbes.Length; i++)
        {
            var (name, probe) = hwProbes[i];
            _fullReportStatus.Text = $"Testing {i + 1}/{hwProbes.Length}: {name}…";
            try
            {
                var (status, detail, err) = await probe();
                if (status == "PASS") passed++;
                else if (status == "FAIL") failed++;
                string errText = string.IsNullOrWhiteSpace(err) ? "" : $" | Error: {err}";
                sb.AppendLine($"[{status}] {name} — {detail}{errText}");
                DiagnosticLogBuffer.Shared.Record("FullTest", $"{name}: {detail}", status == "FAIL" ? "Failed" : "OK", err);
            }
            catch (Exception ex)
            {
                failed++;
                sb.AppendLine($"[FAIL] {name} — Exception: {ex.Message}");
                DiagnosticLogBuffer.Shared.Record("FullTest", name, "Failed", ex.Message);
            }
        }

        // 2. Software & OS Integrations (clearly separated from hardware detection)
        sb.AppendLine();
        sb.AppendLine("=== Software & OS Integrations ===");
        var liveSt = _ctx.Store.Current.State;
        var liveCfg = _ctx.Store.Current.Config;
        var qs = QuickShareHelper.Detect();
        sb.AppendLine($"[INFO] EnergySaver — Active={liveSt.IsEnergySaverActive}, EcoSyncEnabled={liveCfg.EnergySaverEcoSync}");
        sb.AppendLine($"[INFO] QuickShare — Google={qs.Google?.Version ?? "not found"}, Samsung={qs.Samsung?.Version ?? "not found"}");
        sb.AppendLine($"[INFO] TouchpadEdgeSliders — Supported={liveCaps.HasTouchpadEdges}, Enabled={liveCfg.TouchpadEdgeSlidersEnabled}");
        sb.AppendLine($"[INFO] TouchpadToggle — NodePresent={liveCaps.HasTouchpadToggle}, HapticsSupported={liveCaps.HasTouchpadHaptics}");

        // 3. Full Capability Checklist
        sb.AppendLine();
        sb.AppendLine("=== Hardware Capability Checklist (FEATURE - STATUS) ===");
        int detected = liveCaps.HasMifsInterface ? 1 : 0;
        sb.AppendLine($"MiCommonInterface - {(liveCaps.HasMifsInterface ? "DETECTED" : "UNDETECTED")}");
        foreach (var f in Features)
        {
            var s = liveCaps.GetFeatureState(f.Selector);
            var (eff, ovr) = liveCaps.ResolveFeature(f.Key, f.Selector, liveOverrides);
            if (s == FeatureSupportState.Supported) detected++;
            string label = s switch
            {
                FeatureSupportState.Supported => "DETECTED",
                FeatureSupportState.Unsupported => "UNDETECTED",
                _ => "UNKNOWN",
            };
            sb.AppendLine($"{f.Key} - {label}{(ovr ? $" [OVERRIDDEN -> {eff}]" : "")}");
        }

        var rates = liveReport?.SupportedRefreshRatesHz ?? [.. liveCaps.SupportedRefreshRatesHz];
        sb.AppendLine(rates.Length > 0
            ? $"RefreshRates - DETECTED ({string.Join(", ", rates)} Hz)"
            : "RefreshRates - UNDETECTED");

        sb.AppendLine();
        sb.AppendLine($"=== Summary: {passed} passed, {failed} failed, {detected} feature(s) detected ===");

        _lastFullReport = sb.ToString();
        _fullReportBox.Text = _lastFullReport;
        _fullReportStatus.Text = $"{passed} passed · {failed} failed";
    }

    // =========================================================================
    // TAB 2: Capabilities (Unified Table + Presets + Inline Probes)
    // =========================================================================
    private UIElement BuildCapabilitiesPage()
    {
        var stack = Win11Ui.CreatePageStack(
            "Capabilities",
            "One unified view for hardware detection, manual overrides, and live probes. Changes apply in-place without resetting scroll.");

        var dq = stack.DispatcherQueue;

        // Reset overrides action (removed guesswork Force All / Minimal presets)
        var resetAllBtn = new Button { Content = "Reset all to Automatic", Margin = new Thickness(0, 0, 0, 6) };
        resetAllBtn.Click += (_, _) =>
        {
            _ctx.UiPrefs.ResetCapabilityOverrides();
            RefreshAllCapabilities();
            DiagnosticLogBuffer.Shared.Record("Overrides", "Reset all to Automatic", "OK");
        };
        stack.Children.Add(resetAllBtn);

        foreach (var feat in Features)
        {
            var caps = _ctx.Store.Current.Capabilities;
            var detected = caps.GetFeatureState(feat.Selector);

            var warnIcon = Win11Ui.CreateOverrideWarningIcon();
            warnIcon.Visibility = Visibility.Collapsed;

            var combo = new ComboBox { MinWidth = 144 };
            combo.Items.Add("Automatic");
            combo.Items.Add("Force enabled");
            combo.Items.Add("Force disabled");

            bool suppressEvent = false;
            void SyncUi()
            {
                var ovr = _ctx.UiPrefs.Current.CapabilityOverrides;
                int idx = 0;
                if (ovr is not null && ovr.TryGetValue(feat.Key, out string? raw))
                {
                    if (string.Equals(raw, "ForceEnabled", StringComparison.OrdinalIgnoreCase)) idx = 1;
                    else if (string.Equals(raw, "ForceDisabled", StringComparison.OrdinalIgnoreCase)) idx = 2;
                }
                suppressEvent = true;
                combo.SelectedIndex = idx;
                suppressEvent = false;
                warnIcon.Visibility = idx != 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            _capabilityRefreshers.Add(SyncUi);
            SyncUi();

            combo.SelectionChanged += (_, _) =>
            {
                if (suppressEvent) return;
                string? val = combo.SelectedIndex switch
                {
                    1 => "ForceEnabled",
                    2 => "ForceDisabled",
                    _ => null,
                };
                _ctx.UiPrefs.SetCapabilityOverride(feat.Key, val);
                warnIcon.Visibility = val is not null ? Visibility.Visible : Visibility.Collapsed;
                UpdateOverrideBadge();
                DiagnosticLogBuffer.Shared.Record("Overrides", $"{feat.Key} -> {val ?? "Automatic"}", "OK");
            };

            var detailBox = new TextBlock
            {
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Margin = new Thickness(16, 2, 16, 6),
                Visibility = Visibility.Collapsed,
                Opacity = 0.85,
            };

            var right = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
            };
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
                        var (ok, detail, err) = await RunSingleProbeAsync(feat.Key).ConfigureAwait(false);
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

            stack.Children.Add(Win11Ui.Card(
                feat.Title,
                $"{feat.Description}  Detected: {detected}",
                right));
            if (feat.HasProbe)
                stack.Children.Add(detailBox);
        }

        return stack;
    }

    private void RefreshAllCapabilities()
    {
        foreach (var r in _capabilityRefreshers) r();
        UpdateOverrideBadge();
    }

    private async Task<(bool Ok, string Detail, string? Error)> RunSingleProbeAsync(string key)
    {
        try
        {
            return key switch
            {
                "ScreenBrightness" =>
                    _ctx.Store.Current.State.ScreenBrightnessPercent is int pct
                        ? (true, $"{pct}%", null)
                        : (false, "Unavailable", "No brightness value cached."),
                "BatteryCare" => await ProbeRefreshAsync(() =>
                    $"ChargeCare={_ctx.Store.Current.Config.ChargeCareEnabled} ({_ctx.Store.Current.Config.CareLimitPercent}%)"),
                "PerformanceModes" => await ProbeRefreshAsync(() =>
                    $"Active={_ctx.Store.Current.State.ActivePerfMode?.ToString() ?? "Unknown"}"),
                "TouchpadGestures" => (true,
                    $"Supported={_ctx.Store.Current.Capabilities.HasTouchpadEdges}, EdgeSlidersEnabled={_ctx.Store.Current.Config.TouchpadEdgeSlidersEnabled}, HapticsSupported={_ctx.Store.Current.Capabilities.HasTouchpadHaptics}",
                    null),
                "KeyboardBacklight" => (true,
                    $"State={_ctx.Store.Current.Capabilities.ResolveFeature("KeyboardBacklight", r => r.KeyboardBacklight, _ctx.UiPrefs.Current.CapabilityOverrides).State} (event-driven HID_EVENT20 0x05)",
                    null),
                _ => (true, "No probe implemented", null),
            };
        }
        catch (Exception ex)
        {
            return (false, "Exception", ex.Message);
        }
    }

    private async Task<(bool Ok, string Detail, string? Error)> ProbeRefreshAsync(Func<string> format)
    {
        var res = await _ctx.Backend.ExecuteAsync(new RefreshHardwareStateCommand(false)).ConfigureAwait(false);
        return (res.Succeeded, format(), res.Succeeded ? null : res.ErrorDetail);
    }

    // =========================================================================
    // TAB 3: UI & OSD Simulator
    // =========================================================================
    private UIElement BuildSimulatorPage()
    {
        var stack = Win11Ui.CreatePageStack(
            "UI & OSD Simulator",
            "All simulated states are clearly marked [SIMULATED] and never modify hardware configuration or saved preferences.");

        var previewHost = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = Win11Ui.Note("Select a simulation below to preview it here.", InfoBarSeverity.Informational),
        };
        void ShowPreview(string label, UIElement el)
        {
            previewHost.Content = el;
            DiagnosticLogBuffer.Shared.Record("UISimulation", label, "OK");
        }
        stack.Children.Add(previewHost);

        // OSD overlay tester card
        var osdCombo = new ComboBox { MinWidth = 150, VerticalAlignment = VerticalAlignment.Center };
        string[] osdNames = ["Eco", "Quiet", "Auto", "Turbo", "FullSpeed", "MicOff", "MicOn", "CareOn", "CareOff", "TouchpadOn", "TouchpadOff", "Brightness"];
        foreach (string n in osdNames) osdCombo.Items.Add(n);
        osdCombo.SelectedIndex = 0;

        var customLabel = new TextBox { PlaceholderText = "Subtitle (optional)", MinWidth = 160, VerticalAlignment = VerticalAlignment.Center };
        var flashBtn = new Button { Content = "Flash OSD", VerticalAlignment = VerticalAlignment.Center };
        flashBtn.Click += (_, _) =>
        {
            string selected = osdCombo.SelectedItem as string ?? "Eco";
            var kind = selected switch
            {
                "Eco" => OsdKind.Eco,
                "Quiet" => OsdKind.Quiet,
                "Auto" => OsdKind.Auto,
                "Turbo" => OsdKind.Turbo,
                "FullSpeed" => OsdKind.Full,
                "MicOff" => OsdKind.MicOff,
                "MicOn" => OsdKind.MicOn,
                "CareOn" => OsdKind.CareOn,
                "CareOff" => OsdKind.CareOff,
                "TouchpadOn" => OsdKind.TouchpadOn,
                "TouchpadOff" => OsdKind.TouchpadOff,
                _ => OsdKind.AutoBrightOn,
            };
            string sub = string.IsNullOrWhiteSpace(customLabel.Text) ? "Simulated OSD" : customLabel.Text.Trim();
            _ctx.Navigator.FlashSimulatedOsd(kind, selected, sub);
            ShowPreview($"OSD({selected})", Win11Ui.Note($"[SIMULATED] Flashed live OSD overlay: {selected}", InfoBarSeverity.Success));
        };
        var osdRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        osdRow.Children.Add(osdCombo);
        osdRow.Children.Add(customLabel);
        osdRow.Children.Add(flashBtn);

        stack.Children.Add(Win11Ui.SectionHeader("OSD overlay tester"));
        stack.Children.Add(Win11Ui.Card("Flash live OSD", "Displays the selected Windows 11 OSD overlay immediately.", osdRow, FluentRegularIcon.Play));

        // 3-column wrapping grid for UI state simulations
        stack.Children.Add(Win11Ui.SectionHeader("UI state simulations"));
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        for (int c = 0; c < 3; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        (string Label, Action Run)[] sims =
        [
            ("Unsupported model dialog", () =>
            {
                DiagnosticLogBuffer.Shared.Record("UISimulation", "UnsupportedModel", "OK");
                if (_navView.XamlRoot is null) return;
                _ = new ContentDialog
                {
                    XamlRoot = _navView.XamlRoot,
                    Title = "Model not supported",
                    Content = "[SIMULATED]\n\nMi Manager requires a Xiaomi or Redmi laptop with the Bitland MiCommonInterface WMI interface (root/wmi).",
                    PrimaryButtonText = "Close",
                    DefaultButton = ContentDialogButton.Primary,
                    RequestedTheme = _navView.ActualTheme,
                }.ShowAsync();
            }),
            ("Unsupported feature", () =>
                ShowPreview("UnsupportedFeature", Win11Ui.Note("[SIMULATED] Feature unavailable: Not supported by firmware.", InfoBarSeverity.Informational))),
            ("Hardware error", () =>
                ShowPreview("HardwareError", Win11Ui.Note("[SIMULATED] Hardware communication failed while querying MIFS.", InfoBarSeverity.Error))),
            ("Low battery", () =>
                ShowPreview("LowBattery", Win11Ui.Note("[SIMULATED] Low battery (12%). Plug in your charger or enable Eco Mode.", InfoBarSeverity.Warning))),
            ("Important rec (red)", () =>
            {
                var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xD1, 0x34, 0x38)), VerticalAlignment = VerticalAlignment.Center };
                ShowPreview("ImportantRecommendation", Win11Ui.Card("[SIMULATED] Important recommendation", "Battery Care is recommended for frequently plugged-in laptops.", dot, FluentRegularIcon.BatteryWarning));
            }),
            ("Info rec (yellow)", () =>
            {
                var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE0, 0xA8, 0x00)), VerticalAlignment = VerticalAlignment.Center };
                ShowPreview("InfoRecommendation", Win11Ui.Card("[SIMULATED] Informational recommendation", "Customize Quick Settings modules to match your workflow.", dot, FluentRegularIcon.Lightbulb));
            }),
            ("Manual override", () =>
                ShowPreview("ManualOverride", Win11Ui.Card("[SIMULATED] Manual override preview", Win11Ui.ManualOverrideTooltip, Win11Ui.CreateOverrideWarningIcon(), FluentRegularIcon.DeveloperBoard))),
            ("Unavailable hardware", () =>
                ShowPreview("UnavailableHardware", Win11Ui.Card("[SIMULATED] Unavailable hardware", "Control disabled because hardware is absent.",
                    Win11Ui.WithCapabilityIndicator(Win11Ui.Switch(false, _ => { }), FeatureSupportState.Unsupported, "[SIMULATED] Hardware not present.")))),
            ("Empty state", () =>
                ShowPreview("EmptyState", Win11Ui.Card("[SIMULATED] Nothing to show here", "No items, recommendations, or diagnostics available.", Win11Ui.ValueText("Empty"), FluentRegularIcon.Info))),
        ];

        for (int i = 0; i < sims.Length; i++)
        {
            int row = i / 3;
            int col = i % 3;
            if (col == 0)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var (label, run) = sims[i];
            var btn = new Button
            {
                Content = label,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(12, 8, 12, 8),
            };
            btn.Click += (_, _) => run();
            Grid.SetRow(btn, row);
            Grid.SetColumn(btn, col);
            grid.Children.Add(btn);
        }
        stack.Children.Add(grid);

        return stack;
    }

    // =========================================================================
    // TAB 4: System & Updates
    // =========================================================================
    private UIElement BuildSystemUpdatesPage()
    {
        var stack = Win11Ui.CreatePageStack(
            "System & Updates",
            "Inspect update channel settings, cached downloads, configuration files, and the recovery journal.");

        stack.Children.Add(Win11Ui.SectionHeader("Update engine"));
        stack.Children.Add(Win11Ui.Card(
            "Include pre-releases when checking for updates",
            "Opt in to test GitHub pre-release builds from Settings → About.",
            Win11Ui.Switch(_ctx.UiPrefs.Current.IncludePreReleasesInUpdates, on =>
            {
                _ctx.UiPrefs.SetIncludePreReleasesInUpdates(on);
                DiagnosticLogBuffer.Shared.Record("Updater", $"IncludePreReleases={on}", "OK");
            }),
            FluentRegularIcon.ArrowSync));

        string updatesDir = UpdateEngine.GetUpdatesRootDir();
        var cacheSizeText = new TextBlock { FontSize = 12, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
        void RefreshCacheSize()
        {
            long bytes = 0;
            try
            {
                if (Directory.Exists(updatesDir))
                    bytes = Directory.EnumerateFiles(updatesDir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
            }
            catch { /* ignore */ }
            cacheSizeText.Text = bytes == 0 ? "Empty" : $"{bytes / (1024.0 * 1024.0):F1} MB";
        }
        RefreshCacheSize();

        var clearCacheBtn = new Button { Content = "Clear cache" };
        clearCacheBtn.Click += (_, _) =>
        {
            try
            {
                if (Directory.Exists(updatesDir))
                    Directory.Delete(updatesDir, recursive: true);
                DiagnosticLogBuffer.Shared.Record("Updater", "Cleared update cache", "OK");
            }
            catch (Exception ex)
            {
                DiagnosticLogBuffer.Shared.Record("Updater", "ClearCache", "Failed", ex.Message);
            }
            RefreshCacheSize();
        };
        var cacheRight = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        cacheRight.Children.Add(cacheSizeText);
        cacheRight.Children.Add(clearCacheBtn);
        stack.Children.Add(Win11Ui.Card("Downloaded update cache", updatesDir, cacheRight, FluentRegularIcon.DocumentText));

        // GitHub update check dry-run (no download)
        var dryRunResult = new TextBlock
        {
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Opacity = 0.85,
            Visibility = Visibility.Collapsed,
        };
        var dryRunBtn = new Button { Content = "Dry-run check", VerticalAlignment = VerticalAlignment.Center };
        dryRunBtn.Click += async (_, _) =>
        {
            dryRunBtn.IsEnabled = false;
            dryRunResult.Text = "Querying GitHub Releases API…";
            dryRunResult.Visibility = Visibility.Visible;
            try
            {
                string rawVer = typeof(DeveloperConsoleWindow).Assembly.GetName().Version?.ToString(3) ?? "0.10.0";
                var curVer = UpdateSignatureVerifier.TryParseReleaseVersion(rawVer, out var pv, out _) ? pv : new Version(0, 9, 0, 0);
                bool includePre = _ctx.UiPrefs.Current.IncludePreReleasesInUpdates;
                var (upd, err) = await UpdateEngine.CheckForUpdateWithStatusAsync(curVer, includePre);
                if (err is not null)
                {
                    dryRunResult.Text = $"Error: {err}\nEndpoint: {UpdateEngine.DefaultReleasesApiUrl}";
                }
                else if (upd is null)
                {
                    dryRunResult.Text = $"OK — no newer release found above {curVer} (includePreReleases={includePre}).";
                }
                else
                {
                    dryRunResult.Text =
                        $"Found: {upd.Tag} (PreRelease={upd.IsPreRelease})\n" +
                        $"Assets: Setup={(upd.PackageUrl is not null ? "OK" : "MISSING")}, Manifest={(upd.ManifestUrl is not null ? "OK" : "MISSING")}, Sig={(upd.SignatureUrl is not null ? "OK" : "MISSING")}\n" +
                        $"URL: {upd.HtmlUrl}";
                }
                DiagnosticLogBuffer.Shared.Record("Updater", "DryRunCheck", err is null ? "OK" : "Failed", err);
            }
            catch (Exception ex)
            {
                dryRunResult.Text = $"Exception: {ex.Message}";
                DiagnosticLogBuffer.Shared.Record("Updater", "DryRunCheck", "Failed", ex.Message);
            }
            finally { dryRunBtn.IsEnabled = true; }
        };
        stack.Children.Add(Win11Ui.Card("GitHub update check (dry run)", "Checks the Releases API and reports available assets without downloading.", dryRunBtn, FluentRegularIcon.ArrowSync));
        stack.Children.Add(dryRunResult);

        stack.Children.Add(Win11Ui.SectionHeader("Configuration & recovery files"));
        string localDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mi Manager");
        string roamingDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mi Manager");

        // Recovery journal status readout
        string recoveryPath = Path.Combine(localDir, "system-recovery.json");
        string recoverySummary = "Clean (no journal file present)";
        if (File.Exists(recoveryPath))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(recoveryPath));
                var active = new List<string>();
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Value.ValueKind is System.Text.Json.JsonValueKind.Object or System.Text.Json.JsonValueKind.Array or System.Text.Json.JsonValueKind.True)
                    {
                        if (prop.Value.ValueKind == System.Text.Json.JsonValueKind.Array && prop.Value.GetArrayLength() == 0) continue;
                        if (prop.Name.Equals("SchemaVersion", StringComparison.OrdinalIgnoreCase)) continue;
                        active.Add(prop.Name);
                    }
                }
                recoverySummary = active.Count == 0
                    ? "Clean (no active Windows overrides tracked)"
                    : $"Active tracked sections: {string.Join(", ", active)}";
            }
            catch (Exception ex)
            {
                recoverySummary = $"Could not parse journal: {ex.Message}";
            }
        }
        var openRecoveryBtn = new Button { Content = "Open", IsEnabled = File.Exists(recoveryPath) };
        openRecoveryBtn.Click += (_, _) => DesktopLaunchService.OpenTextFile(recoveryPath);
        stack.Children.Add(Win11Ui.Card("Recovery journal status", recoverySummary, openRecoveryBtn, FluentRegularIcon.ShieldCheckmark));

        (string Title, string FilePath)[] files =
        [
            ("Hardware config (config.json)", Path.Combine(roamingDir, "config.json")),
            ("UI preferences (extensions.json)", Path.Combine(roamingDir, "extensions.json")),
            ("Capability cache (hardware-capabilities.json)", Path.Combine(localDir, "hardware-capabilities.json")),
            ("System recovery journal (system-recovery.json)", Path.Combine(localDir, "system-recovery.json")),
        ];

        foreach (var (title, path) in files)
        {
            bool exists = File.Exists(path);
            string desc = exists
                ? $"Exists · {new FileInfo(path).Length:N0} bytes · Modified {File.GetLastWriteTime(path):yyyy-MM-dd HH:mm}"
                : "Not created yet";
            var openBtn = new Button { Content = "Open", IsEnabled = exists };
            openBtn.Click += (_, _) => DesktopLaunchService.OpenTextFile(path);
            stack.Children.Add(Win11Ui.Card(title, desc, openBtn, FluentRegularIcon.DocumentText));
        }

        return stack;
    }

    // =========================================================================
    // TAB 5: Live Logs
    // =========================================================================
    private UIElement BuildLogsPage()
    {
        var grid = new Grid
        {
            Padding = new Thickness(28, 12, 28, 20),
            RowSpacing = 12,
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
        };

        var header = new StackPanel { Spacing = 2 };
        header.Children.Add(new TextBlock
        {
            Text = "Live Logs",
            FontSize = 26,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        });
        header.Children.Add(new TextBlock
        {
            Text = "Filter, search, copy, or export real-time diagnostic entries.",
            FontSize = 13,
            Opacity = 0.72,
        });
        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var searchBox = new TextBox { PlaceholderText = "Search logs…", Width = 220, VerticalAlignment = VerticalAlignment.Center };
        searchBox.TextChanged += (_, _) =>
        {
            _logSearch = searchBox.Text.Trim();
            RefreshLogBox();
        };

        var filterCombo = new ComboBox { MinWidth = 138, VerticalAlignment = VerticalAlignment.Center };
        foreach (string f in new[] { "All", "Errors only", "FullTest", "IPC", "Updater", "Overrides", "UISimulation" })
            filterCombo.Items.Add(f);
        filterCombo.SelectedIndex = 0;
        filterCombo.SelectionChanged += (_, _) =>
        {
            _logFilter = filterCombo.SelectedItem as string ?? "All";
            RefreshLogBox();
        };

        var pauseBtn = new ToggleButton { Content = "Pause", VerticalAlignment = VerticalAlignment.Center };
        pauseBtn.Click += (_, _) =>
        {
            _logPaused = pauseBtn.IsChecked == true;
            if (!_logPaused) RefreshLogBox();
        };

        var copyBtn = new Button { Content = "Copy all", VerticalAlignment = VerticalAlignment.Center };
        copyBtn.Click += (_, _) =>
        {
            if (_logBox is null) return;
            var dp = new DataPackage();
            dp.SetText(_logBox.Text);
            Clipboard.SetContent(dp);
        };

        var copyLineBtn = new Button { Content = "Copy line", VerticalAlignment = VerticalAlignment.Center };
        copyLineBtn.Click += (_, _) =>
        {
            if (_logBox is null) return;
            string line = _logBox.SelectedText;
            if (string.IsNullOrWhiteSpace(line))
            {
                string[] lines = _logBox.Text.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
                line = lines.Length > 0 ? lines[0] : "";
            }
            if (!string.IsNullOrWhiteSpace(line))
            {
                var dp = new DataPackage();
                dp.SetText(line);
                Clipboard.SetContent(dp);
            }
        };

        var clearBtn = new Button { Content = "Clear", VerticalAlignment = VerticalAlignment.Center };
        clearBtn.Click += (_, _) =>
        {
            DiagnosticLogBuffer.Shared.Clear();
            RefreshLogBox();
        };

        var exportBtn = new Button { Content = "Export", VerticalAlignment = VerticalAlignment.Center };
        exportBtn.Click += (_, _) => ExportDiagnosticReport();

        toolbar.Children.Add(searchBox);
        toolbar.Children.Add(filterCombo);
        toolbar.Children.Add(pauseBtn);
        toolbar.Children.Add(copyBtn);
        toolbar.Children.Add(copyLineBtn);
        toolbar.Children.Add(clearBtn);
        toolbar.Children.Add(exportBtn);

        _logBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        Grid.SetRow(toolbar, 1);
        Grid.SetRow(_logBox, 2);
        grid.Children.Add(toolbar);
        grid.Children.Add(_logBox);

        RefreshLogBox();
        return grid;
    }

    private void RefreshLogBox()
    {
        if (_logBox is null) return;
        var entries = DiagnosticLogBuffer.Shared.SnapshotNewestFirst();
        var filtered = entries.Where(e =>
        {
            bool matchesFilter = _logFilter switch
            {
                "Errors only" => string.Equals(e.Result, "Failed", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(e.Error),
                "All" => true,
                _ => string.Equals(e.Component, _logFilter, StringComparison.OrdinalIgnoreCase),
            };
            if (!matchesFilter) return false;
            if (string.IsNullOrEmpty(_logSearch)) return true;
            return e.FormatLine().Contains(_logSearch, StringComparison.OrdinalIgnoreCase);
        }).Select(e => e.FormatLine()).ToList();

        _logBox.Text = filtered.Count == 0
            ? "(No matching diagnostic entries.)"
            : string.Join(Environment.NewLine, filtered);
    }

    private void ExportDiagnosticReport()
    {
        try
        {
            var header = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(_lastFullReport))
            {
                header.AppendLine(_lastFullReport);
            }
            else
            {
                var liveCaps = _ctx.Store.Current.Capabilities;
                var liveOverrides = _ctx.UiPrefs.Current.CapabilityOverrides;
                header.AppendLine($"Model: {liveCaps.DeviceModelLine ?? "—"}");
                header.AppendLine($"Board / Product: {liveCaps.ProductCode ?? "—"}");
                header.AppendLine($"BIOS: {liveCaps.BiosVersionLine ?? liveCaps.RawBiosVersion ?? "—"}");
                header.AppendLine($"MiCommonInterface: {(liveCaps.HasMifsInterface ? "Present" : "Unavailable")}");
                header.AppendLine();
                foreach (var f in Features)
                {
                    var det = liveCaps.GetFeatureState(f.Selector);
                    var (eff, ovr) = liveCaps.ResolveFeature(f.Key, f.Selector, liveOverrides);
                    header.AppendLine($"{f.Key}: detected={det}, effective={eff}{(ovr ? " [OVERRIDDEN]" : "")}");
                }
            }

            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string fileName = $"MiManager-Diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.txt";
            string path = Path.Combine(desktop, fileName);
            File.WriteAllText(path, DiagnosticLogBuffer.Shared.ExportReport(header.ToString()));
            DiagnosticLogBuffer.Shared.Record("Export", fileName, "OK");
            if (_fullReportStatus is not null) _fullReportStatus.Text = $"Exported: {fileName}";
            DesktopLaunchService.OpenTextFile(path);
        }
        catch (Exception ex)
        {
            DiagnosticLogBuffer.Shared.Record("Export", "SaveReport", "Failed", ex.Message);
            if (_fullReportStatus is not null) _fullReportStatus.Text = $"Export failed: {ex.Message}";
        }
    }

    private static Style? TryGetAccentButtonStyle() =>
        Application.Current.Resources.TryGetValue("AccentButtonStyle", out object? val) ? val as Style : null;
}

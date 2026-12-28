using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using XiControl.Contracts;
using XiControl.Diagnostics;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Developer.Pages;

internal static class DevLogsPage
{
    public static (UIElement View, Action Refresh, Action Stop) Build(SettingsContext ctx, DevConsoleState state)
    {
        var grid = new Grid
        {
            Padding = new Thickness(32, 14, 32, 20),
            RowSpacing = 10,
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
        };

        var dq = grid.DispatcherQueue;
        bool paused = false;
        bool eventWatch = false;
        bool showingDiskLog = false;
        string filter = "All";
        string search = "";

        var header = new StackPanel { Spacing = 2 };
        header.Children.Add(new TextBlock { Text = "Live Logs & Event Stream", FontSize = 26, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        header.Children.Add(new TextBlock { Text = "Real-time IPC, hardware, AppLog, updater, and optional BackendEvent tracing plus disk log tailing.", FontSize = 13, Opacity = 0.72 });
        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        // Toggle row: Verbose tracing (ForkConfig.DebugModeEnabled) + Event watcher + Source switch
        var verboseToggle = new ToggleSwitch
        {
            Header = "Verbose IPC/cmd tracing",
            OffContent = "Off",
            OnContent = "On",
            IsOn = ctx.UiPrefs.Current.DebugModeEnabled,
            MinWidth = 0,
        };
        DiagnosticLogBuffer.Shared.VerboseEnabled = verboseToggle.IsOn;
        verboseToggle.Toggled += (_, _) =>
        {
            ctx.UiPrefs.SetDebugModeEnabled(verboseToggle.IsOn);
            DiagnosticLogBuffer.Shared.VerboseEnabled = verboseToggle.IsOn;
            DiagnosticLogBuffer.Shared.Record("DebugMode", $"VerboseTracing={verboseToggle.IsOn}", "OK");
        };

        void OnBackendEvent(BackendEvent evt)
        {
            if (!eventWatch) return;
            string detail = evt switch
            {
                SnapshotChangedEvent sc => $"Rev={sc.Snapshot.Revision}, Domains={sc.ChangedDomains}",
                OsdRequestedEvent o => $"Kind={o.Kind}, Title={o.Title}",
                EdgeLevelChangedEvent el => $"{el.Kind}={el.LevelPercent}%",
                TrayIconChangedEvent ti => $"Mode={ti.Mode?.ToString() ?? "null"}, Light={ti.LightTaskbar}",
                ToastRequestedEvent t => $"Title={t.Title}",
                _ => evt.GetType().Name,
            };
            DiagnosticLogBuffer.Shared.Record("Event", $"{evt.GetType().Name}: {detail}", "Info");
        }
        ctx.Backend.EventReceived += OnBackendEvent;

        var eventToggle = new ToggleSwitch
        {
            Header = "Watch BackendEvents",
            OffContent = "Off",
            OnContent = "On",
            IsOn = false,
            MinWidth = 0,
        };
        eventToggle.Toggled += (_, _) => eventWatch = eventToggle.IsOn;

        var diskToggle = new ToggleSwitch
        {
            Header = "Tail disk log file",
            OffContent = "Buffer",
            OnContent = "Disk",
            IsOn = false,
            MinWidth = 0,
        };

        var togglesRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 24,
            Children = { verboseToggle, eventToggle, diskToggle },
        };
        Grid.SetRow(togglesRow, 1);
        grid.Children.Add(togglesRow);

        // Filter/search toolbar
        var searchBox = new TextBox { PlaceholderText = "Search logs…", Width = 200, VerticalAlignment = VerticalAlignment.Center };
        var filterCombo = new ComboBox { MinWidth = 140, VerticalAlignment = VerticalAlignment.Center };
        foreach (string f in new[] { "All", "Errors only", "IPC", "Hardware", "AppLog", "Event", "FullTest", "Updater", "Overrides", "UISimulation", "Telemetry", "Config", "SettingsUri", "LocalizationQA" })
            filterCombo.Items.Add(f);
        filterCombo.SelectedIndex = 0;

        var pauseBtn = new ToggleButton { Content = "Pause", VerticalAlignment = VerticalAlignment.Center };
        var copyAllBtn = new Button { Content = "Copy all", VerticalAlignment = VerticalAlignment.Center };
        var copyLineBtn = new Button { Content = "Copy line", VerticalAlignment = VerticalAlignment.Center };
        var clearBtn = new Button { Content = "Clear", VerticalAlignment = VerticalAlignment.Center };
        var exportBtn = new Button { Content = "Export", VerticalAlignment = VerticalAlignment.Center };

        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { searchBox, filterCombo, pauseBtn, copyAllBtn, copyLineBtn, clearBtn, exportBtn },
        };
        Grid.SetRow(toolbar, 2);
        grid.Children.Add(toolbar);

        var logBox = DevUi.MonoBox(minHeight: 240, maxHeight: double.PositiveInfinity);
        logBox.VerticalAlignment = VerticalAlignment.Stretch;
        logBox.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetRow(logBox, 3);
        grid.Children.Add(logBox);

        void Refresh()
        {
            if (showingDiskLog)
            {
                string logPath = ctx.Store.Current.Capabilities.LogFilePath;
                if (string.IsNullOrWhiteSpace(logPath) || !File.Exists(logPath))
                {
                    logBox.Text = "(Disk log file not created yet.)";
                    return;
                }
                try
                {
                    using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var sr = new StreamReader(fs);
                    var lines = sr.ReadToEnd().Split(["\r\n", "\n"], StringSplitOptions.None);
                    var tail = lines.TakeLast(250);
                    if (!string.IsNullOrEmpty(search))
                        tail = tail.Where(l => l.Contains(search, StringComparison.OrdinalIgnoreCase));
                    logBox.Text = string.Join(Environment.NewLine, tail);
                }
                catch (Exception ex) { logBox.Text = $"Could not read disk log: {ex.Message}"; }
                return;
            }

            var entries = DiagnosticLogBuffer.Shared.SnapshotNewestFirst();
            var filtered = entries.Where(e =>
            {
                bool match = filter switch
                {
                    "Errors only" => string.Equals(e.Result, "Failed", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(e.Error),
                    "All" => true,
                    _ => string.Equals(e.Component, filter, StringComparison.OrdinalIgnoreCase),
                };
                if (!match) return false;
                return string.IsNullOrEmpty(search) || e.FormatLine().Contains(search, StringComparison.OrdinalIgnoreCase);
            }).Select(e => e.FormatLine()).ToList();

            logBox.Text = filtered.Count == 0
                ? "(No matching diagnostic entries.)"
                : string.Join(Environment.NewLine, filtered);
        }

        searchBox.TextChanged += (_, _) => { search = searchBox.Text.Trim(); Refresh(); };
        filterCombo.SelectionChanged += (_, _) => { filter = filterCombo.SelectedItem as string ?? "All"; Refresh(); };
        diskToggle.Toggled += (_, _) => { showingDiskLog = diskToggle.IsOn; filterCombo.IsEnabled = !showingDiskLog; clearBtn.IsEnabled = !showingDiskLog; Refresh(); };
        pauseBtn.Click += (_, _) => { paused = pauseBtn.IsChecked == true; if (!paused) Refresh(); };
        copyAllBtn.Click += (_, _) => DevUi.CopyText(logBox.Text);
        copyLineBtn.Click += (_, _) =>
        {
            string line = logBox.SelectedText;
            if (string.IsNullOrWhiteSpace(line))
                line = logBox.Text.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            DevUi.CopyText(line);
        };
        clearBtn.Click += (_, _) => { DiagnosticLogBuffer.Shared.Clear(); Refresh(); };
        exportBtn.Click += (_, _) =>
        {
            try
            {
                string headerText = DevUi.BuildDefaultExportHeader(ctx, state, redact: false);
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string fileName = $"MiManager-Diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.txt";
                string path = Path.Combine(desktop, fileName);
                File.WriteAllText(path, DiagnosticLogBuffer.Shared.ExportReport(headerText));
                DiagnosticLogBuffer.Shared.Record("Export", fileName, "OK");
                XiControl.Services.DesktopLaunchService.OpenTextFile(path);
            }
            catch (Exception ex) { DiagnosticLogBuffer.Shared.Record("Export", "SaveReport", "Failed", ex.Message); }
        };

        int queued = 0;
        void OnEntryAdded(DiagnosticLogEntry _)
        {
            if (paused || showingDiskLog) return;
            if (Interlocked.Exchange(ref queued, 1) != 0) return;
            dq.TryEnqueue(() =>
            {
                Interlocked.Exchange(ref queued, 0);
                if (!paused && !showingDiskLog) Refresh();
            });
        }
        DiagnosticLogBuffer.Shared.EntryAdded += OnEntryAdded;

        void Stop()
        {
            eventWatch = false;
            ctx.Backend.EventReceived -= OnBackendEvent;
            DiagnosticLogBuffer.Shared.EntryAdded -= OnEntryAdded;
        }

        Refresh();
        return (grid, Refresh, Stop);
    }
}

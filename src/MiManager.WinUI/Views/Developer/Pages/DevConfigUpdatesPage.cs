using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MiManager.Diagnostics;
using MiManager.Services;
using MiManager.Updates;
using MiManager.WinUI.Controls;
using MiManager.WinUI.Helpers;
using MiManager.WinUI.Services;

namespace MiManager.WinUI.Views.Developer.Pages;

internal static class DevConfigUpdatesPage
{
    public static UIElement Build(SettingsContext ctx)
    {
        var caps = ctx.Store.Current.Capabilities;
        var stack = Win11Ui.CreatePageStack(
            "Config, Recovery & Updates",
            "Inspect portable-aware config files, schema metadata, both recovery journals, and the signed GitHub Releases updater.");

        // 1. Update Engine
        stack.Children.Add(Win11Ui.SectionHeader("Update engine"));
        stack.Children.Add(Win11Ui.Card(
            "Include pre-releases when checking for updates",
            "Opt in to test GitHub pre-release builds from Settings → About.",
            Win11Ui.Switch(ctx.UiPrefs.Current.IncludePreReleasesInUpdates, on =>
            {
                ctx.UiPrefs.SetIncludePreReleasesInUpdates(on);
                DiagnosticLogBuffer.Shared.Record("Updater", $"IncludePreReleases={on}", "OK");
            }),
            FluentRegularIcon.ArrowSync));

        stack.Children.Add(Win11Ui.Card(
            "Release signing key fingerprint",
            "ECDSA P-256 (SHA-256) trusted public key embedded in binary (first 8 bytes).",
            Win11Ui.ValueText(DevUi.GetReleaseKeyFingerprint(), selectable: true),
            FluentRegularIcon.ShieldCheckmark));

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
            catch (Exception ex) { DiagnosticLogBuffer.Shared.Record("Updater", "ClearCache", "Failed", ex.Message); }
            RefreshCacheSize();
        };
        var cacheRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { cacheSizeText, clearCacheBtn } };
        stack.Children.Add(Win11Ui.Card("Downloaded update cache", updatesDir, cacheRow, FluentRegularIcon.Folder));

        var dryRunResult = DevUi.MonoBlock();
        dryRunResult.Visibility = Visibility.Collapsed;
        var dryRunBtn = new Button { Content = "Dry-run check" };
        dryRunBtn.Click += async (_, _) =>
        {
            dryRunBtn.IsEnabled = false;
            dryRunResult.Text = "Querying GitHub Releases API…";
            dryRunResult.Visibility = Visibility.Visible;
            try
            {
                string rawVer = DevUi.AppVersion();
                var curVer = UpdateSignatureVerifier.TryParseReleaseVersion(rawVer, out var pv, out _) ? pv : new Version(0, 11, 0, 0);
                bool includePre = ctx.UiPrefs.Current.IncludePreReleasesInUpdates;
                var (upd, err) = await UpdateEngine.CheckForUpdateWithStatusAsync(curVer, includePre);
                if (err is not null)
                    dryRunResult.Text = $"Error: {err}\nEndpoint: {UpdateEngine.DefaultReleasesApiUrl}";
                else if (upd is null)
                    dryRunResult.Text = $"OK — no newer release found above {curVer} (includePreReleases={includePre}).";
                else
                    dryRunResult.Text =
                        $"Found: {upd.Tag} (PreRelease={upd.IsPreRelease})\n" +
                        $"Assets: Setup={(upd.PackageUrl is not null ? "OK" : "MISSING")}, Manifest={(upd.ManifestUrl is not null ? "OK" : "MISSING")}, Sig={(upd.SignatureUrl is not null ? "OK" : "MISSING")}\n" +
                        $"URL: {upd.HtmlUrl}";
                DiagnosticLogBuffer.Shared.Record("Updater", "DryRunCheck", err is null ? "OK" : "Failed", err);
            }
            catch (Exception ex)
            {
                dryRunResult.Text = $"Exception: {ex.Message}";
                DiagnosticLogBuffer.Shared.Record("Updater", "DryRunCheck", "Failed", ex.Message);
            }
            finally { dryRunBtn.IsEnabled = true; }
        };
        stack.Children.Add(Win11Ui.Card("GitHub update check (dry run)", "Queries Releases API and inspects assets without downloading.", dryRunBtn, FluentRegularIcon.ArrowSync));
        stack.Children.Add(dryRunResult);

        // 2. Config Metadata & Quarantined Files
        stack.Children.Add(Win11Ui.SectionHeader("Configuration metadata & recovery journals"));
        string dataDir = DevUi.ResolveConfigDir(caps);
        string localDir = DevUi.ResolveLocalAppDir(caps);
        string extPath = Path.Combine(dataDir, "extensions.json");

        string metaSummary = "extensions.json not found yet.";
        if (File.Exists(extPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(extPath));
                var r = doc.RootElement;
                string schema = r.TryGetProperty("ConfigSchemaVersion", out var s) ? s.ToString() : "missing";
                string origin = r.TryGetProperty("ConfigOrigin", out var o) ? (o.GetString() ?? "null") : "missing";
                string written = r.TryGetProperty("WrittenByVersion", out var w) ? (w.GetString() ?? "null") : "missing";
                string skipped = r.TryGetProperty("SkippedMiManagerVersion", out var sk) ? (sk.GetString() ?? "none") : "none";
                string customUrl = r.TryGetProperty("MiManagerReleasesApiUrl", out var cu) ? (cu.GetString() ?? "default") : "default";
                metaSummary =
                    $"SchemaVersion: {schema}  |  Origin: {origin}  |  WrittenBy: {written}\n" +
                    $"SkippedMiManagerVersion: {skipped}  |  ReleasesApiUrl: {customUrl}";
            }
            catch (Exception ex) { metaSummary = $"Failed to parse extensions.json: {ex.Message}"; }
        }
        var quarantined = Directory.Exists(dataDir)
            ? Directory.EnumerateFiles(dataDir, "*corrupt*").Concat(Directory.EnumerateFiles(dataDir, "*.bak")).Select(Path.GetFileName).ToList()
            : [];
        if (quarantined.Count > 0)
            metaSummary += $"\nQuarantined/Backup files ({quarantined.Count}): {string.Join(", ", quarantined.Take(6))}";
        stack.Children.Add(DevUi.MonoPanel(DevUi.MonoBlock(metaSummary)));

        // Both recovery journals (portable-aware!)
        string sysRecovery = Path.Combine(localDir, "system-recovery.json");
        string energyRecovery = Path.Combine(localDir, "energy-saver-recovery.json");
        AddJournalCard(stack, "System recovery journal (system-recovery.json)", sysRecovery);
        AddJournalCard(stack, "Energy Saver recovery (energy-saver-recovery.json)", energyRecovery);

        // Portable-aware config & log files
        string cfgPath = !string.IsNullOrWhiteSpace(caps.ConfigFilePath) ? caps.ConfigFilePath : Path.Combine(dataDir, "config.json");
        string logPath = !string.IsNullOrWhiteSpace(caps.LogFilePath) ? caps.LogFilePath : Path.Combine(dataDir, "log.txt");
        string capCachePath = Path.Combine(localDir, "hardware-capabilities.json");

        (string Title, string FilePath)[] files =
        [
            ("Hardware config (config.json)", cfgPath),
            ("UI preferences (extensions.json)", extPath),
            ("Capability cache (hardware-capabilities.json)", capCachePath),
            ("Disk diagnostic log", logPath),
        ];
        foreach (var (title, path) in files)
        {
            bool exists = !string.IsNullOrWhiteSpace(path) && File.Exists(path);
            var openBtn = new Button { Content = "Open", IsEnabled = exists };
            openBtn.Click += (_, _) => DesktopLaunchService.OpenTextFile(path);
            stack.Children.Add(Win11Ui.Card(title, $"{path} · {DevUi.SafeFileSummary(path)}", openBtn, FluentRegularIcon.DocumentText));
        }

        var openFolderBtn = new Button { Content = "Open data folder" };
        openFolderBtn.Click += (_, _) => DesktopLaunchService.OpenFolder(dataDir);
        stack.Children.Add(Win11Ui.Card("App data directory", caps.IsPortableMode ? "Portable mode directory" : dataDir, openFolderBtn, FluentRegularIcon.Folder));

        return stack;
    }

    private static void AddJournalCard(StackPanel stack, string title, string path)
    {
        string summary = "Clean (no journal file present)";
        bool exists = File.Exists(path);
        if (exists)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var active = new List<string>();
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Name.Equals("SchemaVersion", StringComparison.OrdinalIgnoreCase)) continue;
                    if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.True or JsonValueKind.Number)
                        active.Add($"{prop.Name}={prop.Value}");
                    else if (prop.Value.ValueKind == JsonValueKind.Array && prop.Value.GetArrayLength() > 0)
                        active.Add($"{prop.Name}[{prop.Value.GetArrayLength()}]");
                }
                summary = active.Count == 0
                    ? "Clean (no active Windows overrides tracked)"
                    : string.Join(", ", active);
            }
            catch (Exception ex) { summary = $"Could not parse: {ex.Message}"; }
        }
        var btn = new Button { Content = "Open", IsEnabled = exists };
        btn.Click += (_, _) => DesktopLaunchService.OpenTextFile(path);
        stack.Children.Add(Win11Ui.Card(title, summary, btn, FluentRegularIcon.ShieldCheckmark));
    }
}

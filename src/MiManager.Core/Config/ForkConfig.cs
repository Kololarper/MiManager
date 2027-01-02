using System.Text.Json;
using System.Text.Json.Serialization;
using MiManager.Config;

namespace MiManager.Extensions;

/// <summary>
/// Sidecar configuration for Mi Manager user preferences and fork feature state
/// (<c>extensions.json</c> inside <see cref="AppPaths.DataDir"/>).
/// <para>
/// Safe to delete during Factory Reset: all fields restore to enabled feature defaults cleanly.
/// System power-scheme recovery state lives separately in <c>%LOCALAPPDATA%\Mi Manager\energy-saver-recovery.json</c>
/// (<see cref="FileEnergySaverRecoveryStore"/>), never here.
/// </para>
/// </summary>
public sealed class ForkConfig
{
    public const int CurrentSchemaVersion = 1;
    public const string OfficialOrigin = "MiManager";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private string? _sourcePath;

    /// <summary>Schema version of this configuration file for upgrade/compatibility checks.</summary>
    public int ConfigSchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>Origin identifier ("MiManager" for official builds) used by the installer to detect foreign forks.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ConfigOrigin { get; set; } = OfficialOrigin;

    /// <summary>Mi Manager version that last wrote this configuration file.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WrittenByVersion { get; set; } = CurrentAppVersionString();

    /// <summary>Settings window theme preference: "system" (default), "dark", or "light".</summary>
    public string AppTheme { get; set; } = "system";

    /// <summary>One-time migration flag switching upstream's legacy center OSD default to modern Windows 11 bottom OSD.</summary>
    public bool ModernBottomOsdMigrated { get; set; }

    /// <summary>Bidirectional synchronization between Windows Energy Saver and Mi Manager Eco mode.</summary>
    public bool EnergySaverEcoSync { get; set; } = true;

    /// <summary>
    /// Legacy pre-0.3.1 import-only field kept for non-destructive migration to
    /// <see cref="FileEnergySaverRecoveryStore"/> (<c>energy-saver-recovery.json</c>). Never written in 0.3.1+.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SavedEnergySaverDcThreshold { get; set; }

    /// <summary>
    /// Legacy pre-0.3.1 import-only field kept for non-destructive migration to
    /// <see cref="FileEnergySaverRecoveryStore"/> (<c>energy-saver-recovery.json</c>). Never written in 0.3.1+.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SavedEnergySaverAcThreshold { get; set; }

    /// <summary>Enable background five-finger pinch gesture on Precision Touchpad to take a screenshot.</summary>
    public bool FiveFingerPinchScreenshot { get; set; } = true;

    /// <summary>Ordered list of enabled Quick Settings module IDs (null = built-in defaults).</summary>
    public List<string>? QuickPanelModules { get; set; }

    /// <summary>Ordered list of enabled Settings Homepage Bento card IDs (null = built-in defaults).</summary>
    public List<string>? HomeCards { get; set; }

    /// <summary>Dismissed homepage recommendation IDs -> Unix epoch ms expiry (long.MaxValue = permanent).</summary>
    public Dictionary<string, long> DismissedRecommendations { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Show or hide the Quick Share tile in Quick Settings.</summary>
    public bool QuickShareTileVisible { get; set; } = true;

    /// <summary>Preferred Quick Share provider when both Google and Samsung are installed ("google" or "samsung").</summary>
    public string QuickShareProvider { get; set; } = "google";

    /// <summary>Optional user-defined keyboard shortcut macros (name → chord like "Ctrl+Shift+M").</summary>
    public Dictionary<string, string> CustomShortcuts { get; set; } = new();

    /// <summary>Saved Monitor widget X screen coordinate (null = default taskbar flyout corner).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MonitorX { get; set; }

    /// <summary>Saved Monitor widget Y screen coordinate (null = default taskbar flyout corner).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MonitorY { get; set; }

    /// <summary>Saved Monitor widget view mode: null ("full"), "mini", or "power" (compact).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MonitorView { get; set; }

    /// <summary>Saved Monitor compact-mode metric: "power", "cpu", "gpu", "npu", "ram", or "temp".</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MonitorCompactMetric { get; set; }

    /// <summary>Whether the floating Hardware Monitor stays pinned above normal windows.</summary>
    public bool MonitorAlwaysOnTop { get; set; } = true;

    /// <summary>Monitor telemetry refresh interval in milliseconds (500, 1000, or 2000).</summary>
    public int MonitorIntervalMs { get; set; } = 1000;

    /// <summary>Master on/off switch for all Mi Manager on-screen display overlays.</summary>
    public bool OsdEnabled { get; set; } = true;

    /// <summary>Display binary status/lock/toggle OSDs as prominent centered Windows 11 OEM cards.</summary>
    public bool OsdCenteredStatusCards { get; set; } = true;

    /// <summary>Target monitor for OSDs: "active" (foreground window display) or "primary".</summary>
    public string OsdMonitorMode { get; set; } = "active";

    /// <summary>Show a standalone OSD when Scroll Lock is toggled.</summary>
    public bool OsdScrollLockEnabled { get; set; } = true;

    /// <summary>Watch OS-wide Caps Lock, Num Lock, and Scroll Lock changes (including external keyboards).</summary>
    public bool OsdExternalLockWatcher { get; set; } = true;

    /// <summary>Watch OS-wide default microphone mute changes via CoreAudio.</summary>
    public bool OsdExternalMicWatcher { get; set; } = true;

    /// <summary>Optional list of disabled OSD categories ("levels", "locks", "toggles", "modes", "power", "alerts").</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? OsdDisabledCategories { get; set; }

    /// <summary>One-time migration flag confirming Monitor preferences were imported from legacy AppConfig.</summary>
    public bool MonitorPreferencesMigrated { get; set; }

    /// <summary>Optional GitHub Releases API endpoint for Mi Manager's own releases (decoupled from upstream Oksion/XiControl).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MiManagerReleasesApiUrl { get; set; }

    /// <summary>Last Mi Manager release version for which a startup update toast was already shown.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SkippedMiManagerVersion { get; set; }

    /// <summary>UTC timestamp of the last automatic Mi Manager release check.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? LastMiManagerUpdateCheckUtc { get; set; }

    /// <summary>Cached UI language code mirrored from backend so secondary-instance dialogs localize without reading config.json.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CachedLanguage { get; set; }

    /// <summary>Whether Developer Options is pinned to the Settings navigation sidebar.</summary>
    public bool ShowDeveloperOptionsInSidebar { get; set; }

    /// <summary>Whether the user has acknowledged the Developer Options warning banner.</summary>
    public bool DeveloperOptionsWarningAccepted { get; set; }

    /// <summary>Whether Debug Mode (diagnostics, feature tests, and live log) is enabled.</summary>
    public bool DebugModeEnabled { get; set; }

    /// <summary>Whether Developer Options enables checking GitHub Pre-releases for updates.</summary>
    public bool IncludePreReleasesInUpdates { get; set; }

    /// <summary>Manual hardware capability overrides (key = capability name, value = ForceEnabled | ForceDisabled).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? CapabilityOverrides { get; set; }

    [JsonIgnore]
    public string? LastQuarantinedFilePath { get; private set; }

    [JsonIgnore]
    private volatile bool _loadDegraded;

    private static readonly object IoLock = new();

    public static string FilePath => Path.Combine(AppPaths.DataDir, "extensions.json");

    public static ForkConfig Load() => LoadFrom(FilePath);

    internal static ForkConfig LoadFrom(string path)
    {
        ForkConfig cfg;
        string? quarantined = null;
        lock (IoLock)
        {
            try
            {
                if (!File.Exists(path))
                {
                    cfg = new ForkConfig();
                }
                else
                {
                    string json = File.ReadAllText(path);
                    if (string.IsNullOrWhiteSpace(json))
                    {
                        cfg = new ForkConfig();
                    }
                    else
                    {
                        var parsed = JsonSerializer.Deserialize<ForkConfig>(json, JsonOpts);
                        if (parsed is null)
                        {
                            quarantined = JsonFileSafety.QuarantineCorruptFile(path, "ForkConfig");
                            cfg = new ForkConfig();
                        }
                        else
                        {
                            cfg = parsed;
                        }
                    }
                }
            }
            catch (JsonException ex)
            {
                Log.Ex("ForkConfig.Load", ex);
                quarantined = JsonFileSafety.QuarantineCorruptFile(path, "ForkConfig");
                cfg = new ForkConfig();
            }
            catch (NotSupportedException ex)
            {
                Log.Ex("ForkConfig.Load", ex);
                quarantined = JsonFileSafety.QuarantineCorruptFile(path, "ForkConfig");
                cfg = new ForkConfig();
            }
            catch (IOException ex)
            {
                Log.Ex("ForkConfig.Load.Io", ex);
                cfg = new ForkConfig { _loadDegraded = true };
            }
            catch (UnauthorizedAccessException ex)
            {
                Log.Ex("ForkConfig.Load.Access", ex);
                cfg = new ForkConfig { _loadDegraded = true };
            }
            catch (Exception ex)
            {
                Log.Ex("ForkConfig.Load", ex);
                cfg = new ForkConfig();
            }
        }

        cfg._sourcePath = path;
        cfg.LastQuarantinedFilePath = quarantined;
        cfg.Normalize();
        return cfg;
    }

    public void Normalize()
    {
        string theme = (AppTheme ?? "").Trim().ToLowerInvariant();
        AppTheme = theme is "system" or "dark" or "light" ? theme : "system";

        string provider = (QuickShareProvider ?? "").Trim().ToLowerInvariant();
        QuickShareProvider = provider is "google" or "samsung" ? provider : "google";

        var normalizedDismissed = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (DismissedRecommendations is not null)
        {
            foreach (var kv in DismissedRecommendations)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key))
                    normalizedDismissed[kv.Key.Trim()] = kv.Value;
            }
        }
        DismissedRecommendations = normalizedDismissed;

        var normalizedShortcuts = new Dictionary<string, string>();
        if (CustomShortcuts is not null)
        {
            foreach (var kv in CustomShortcuts)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                    normalizedShortcuts[kv.Key.Trim()] = kv.Value;
            }
        }
        CustomShortcuts = normalizedShortcuts;

        QuickPanelModules = NormalizeIdList(QuickPanelModules);
        HomeCards = NormalizeIdList(HomeCards);
        MonitorView = NormalizeMonitorView(MonitorView);
        MonitorCompactMetric = NormalizeMonitorMetric(MonitorCompactMetric);
        MonitorIntervalMs = NormalizeMonitorIntervalMs(MonitorIntervalMs);
        OsdMonitorMode = NormalizeOsdMonitorMode(OsdMonitorMode);
        OsdDisabledCategories = NormalizeIdList(OsdDisabledCategories);
        if (MonitorX is null || MonitorY is null)
        {
            MonitorX = null;
            MonitorY = null;
        }
        if (string.IsNullOrWhiteSpace(MiManagerReleasesApiUrl))
            MiManagerReleasesApiUrl = null;
    }

    internal static string? NormalizeMonitorView(string? view)
    {
        string v = (view ?? "").Trim().ToLowerInvariant();
        return v switch
        {
            "mini" => "mini",
            "power" or "compact" => "power",
            _ => null,
        };
    }

    internal static string? NormalizeMonitorMetric(string? metric)
    {
        string m = (metric ?? "").Trim().ToLowerInvariant();
        return m is "power" or "cpu" or "gpu" or "npu" or "ram" or "temp" ? m : null;
    }

    internal static int NormalizeMonitorIntervalMs(int ms) => ms switch
    {
        <= 600 => 500,
        >= 1500 => 2000,
        _ => 1000,
    };

    internal static string NormalizeOsdMonitorMode(string? mode) =>
        string.Equals(mode?.Trim(), "primary", StringComparison.OrdinalIgnoreCase) ? "primary" : "active";

    private static List<string>? NormalizeIdList(List<string>? ids)
    {
        if (ids is null) return null;
        var clean = ids
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return clean.Count > 0 ? clean : null;
    }

    /// <summary>
    /// Resets all user-customisable preferences in <c>extensions.json</c> to clean, feature-enabled defaults
    /// without deleting system recovery state in <c>energy-saver-recovery.json</c>.
    /// </summary>
    public void ResetUserPreferences(bool preserveMigrationState = true, bool save = true)
    {
        AppTheme = "system";
        EnergySaverEcoSync = true;
        FiveFingerPinchScreenshot = true;
        QuickPanelModules = null;
        HomeCards = null;
        DismissedRecommendations = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        QuickShareTileVisible = true;
        QuickShareProvider = "google";
        CustomShortcuts = new Dictionary<string, string>();
        MonitorX = null;
        MonitorY = null;
        MonitorView = null;
        MonitorCompactMetric = null;
        MonitorAlwaysOnTop = true;
        MonitorIntervalMs = 1000;
        OsdCenteredStatusCards = true;
        OsdMonitorMode = "active";
        OsdEnabled = true;
        OsdScrollLockEnabled = true;
        OsdExternalLockWatcher = true;
        OsdExternalMicWatcher = true;
        OsdDisabledCategories = null;
        SkippedMiManagerVersion = null;
        LastMiManagerUpdateCheckUtc = null;

        if (!preserveMigrationState)
        {
            ModernBottomOsdMigrated = false;
            MonitorPreferencesMigrated = false;
        }

        if (save)
            Save();
    }

    /// <summary>
    /// Non-destructively migrates legacy pre-0.3.1 Energy Saver threshold fields from <c>extensions.json</c>
    /// into <paramref name="recoveryStore"/> (<c>%LOCALAPPDATA%\Mi Manager\energy-saver-recovery.json</c>)
    /// without overwriting an existing valid recovery entry.
    /// </summary>
    internal bool MigrateLegacyEnergySaverThresholds(
        IEnergySaverRecoveryStore recoveryStore,
        Func<Guid?>? getActiveScheme = null,
        bool saveIfMigrated = true,
        string? savePath = null)
    {
        if (SavedEnergySaverDcThreshold is null && SavedEnergySaverAcThreshold is null)
            return false;

        int? legacyDc = SavedEnergySaverDcThreshold is >= 0 and < 100 ? SavedEnergySaverDcThreshold : null;
        int? legacyAc = SavedEnergySaverAcThreshold is >= 0 and < 100 ? SavedEnergySaverAcThreshold : null;

        if (legacyDc is not null || legacyAc is not null)
        {
            var existing = recoveryStore.Load();
            bool needsDc = legacyDc is not null && existing?.OriginalDcThreshold is null;
            bool needsAc = legacyAc is not null && existing?.OriginalAcThreshold is null;

            if (existing is null || needsDc || needsAc)
            {
                Guid scheme = existing is { SchemeGuid: var g } && g != Guid.Empty
                    ? g
                    : (getActiveScheme?.Invoke() ?? Guid.Empty);

                recoveryStore.Save(new EnergySaverRecoveryState
                {
                    SchemeGuid = scheme,
                    OriginalDcThreshold = existing?.OriginalDcThreshold ?? legacyDc,
                    OriginalAcThreshold = existing?.OriginalAcThreshold ?? legacyAc,
                    ForcedActive = existing?.ForcedActive ?? false,
                    PendingRestore = existing?.PendingRestore ?? false,
                });
            }
        }

        SavedEnergySaverDcThreshold = null;
        SavedEnergySaverAcThreshold = null;

        if (saveIfMigrated)
            SaveTo(savePath ?? _sourcePath ?? FilePath);

        return true;
    }

    private static string? CurrentAppVersionString()
    {
        var v = typeof(ForkConfig).Assembly.GetName().Version;
        return v is null ? null : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }

    public void Save() => SaveTo(_sourcePath ?? FilePath);

    internal void SaveTo(string path)
    {
        lock (IoLock)
        {
            if (_loadDegraded)
            {
                Log.Write($"ForkConfig.SaveTo: skipped write because existing '{path}' could not be read during LoadFrom().");
                return;
            }
            try
            {
                _sourcePath = path;
                ConfigSchemaVersion = CurrentSchemaVersion;
                ConfigOrigin = OfficialOrigin;
                WrittenByVersion = CurrentAppVersionString();
                string json = JsonSerializer.Serialize(this, JsonOpts);
                JsonFileSafety.AtomicWriteText(path, json);
            }
            catch (Exception ex)
            {
                Log.Ex("ForkConfig.Save", ex);
            }
        }
    }
}

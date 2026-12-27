using System.Text.Json;

namespace MiManager.Installer.Core;

public enum ConfigCompatibilityStatus
{
    Compatible,
    RequiresCleanInstall
}

public sealed record ConfigCompatibilityReport
{
    public ConfigCompatibilityStatus Status { get; init; } = ConfigCompatibilityStatus.Compatible;
    public string Reason { get; init; } = "";
    public string? DetectedVersion { get; init; }
    public string? DetectedOrigin { get; init; }
    public int? DetectedSchemaVersion { get; init; }
    public bool HasConfigFiles { get; init; }
    public string? ConfigDirectory { get; init; }

    public bool RequiresCleanInstall => Status == ConfigCompatibilityStatus.RequiresCleanInstall;
}

/// <summary>
/// Inspects existing Mi Manager configuration files (<c>extensions.json</c>, <c>config.json</c>,
/// <c>backend-extensions.json</c>) for corruption, foreign fork origin, unsupported newer schemas,
/// or versions older than <see cref="PayloadManifest.MinUpgradeFromVersion"/>, and safely backs up
/// user configs before performing an accepted clean install (never touching <c>system-recovery.json</c>).
/// </summary>
public static class ConfigCompatibilityInspector
{
    public const string OfficialOrigin = "MiManager";

    private static readonly string[] UserConfigFileNames =
    [
        "config.json",
        "extensions.json",
        "backend-extensions.json"
    ];

    public static ConfigCompatibilityReport Inspect(
        string configDir,
        string? installedAppVersion,
        PayloadManifest manifest)
    {
        if (string.IsNullOrWhiteSpace(configDir) || !Directory.Exists(configDir))
            return new ConfigCompatibilityReport { Status = ConfigCompatibilityStatus.Compatible };

        var presentFiles = UserConfigFileNames
            .Select(name => (Name: name, Path: Path.Combine(configDir, name)))
            .Where(f => File.Exists(f.Path))
            .ToArray();

        if (presentFiles.Length == 0)
            return new ConfigCompatibilityReport { Status = ConfigCompatibilityStatus.Compatible, ConfigDirectory = configDir };

        string? detectedOrigin = null;
        string? writtenVersion = null;
        int? detectedSchema = null;

        // 1. Validate every present config file parses as a JSON object (empty files treated as clean/default).
        foreach (var (name, fullPath) in presentFiles)
        {
            try
            {
                string raw = File.ReadAllText(fullPath);
                if (string.IsNullOrWhiteSpace(raw))
                    continue;

                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return Incompatible(
                        configDir,
                        $"Configuration file '{name}' does not have a valid JSON object structure.",
                        installedAppVersion,
                        detectedOrigin,
                        detectedSchema);
                }

                if (string.Equals(name, "extensions.json", StringComparison.OrdinalIgnoreCase))
                {
                    detectedOrigin = TryGetStringPropertyCaseInsensitive(doc.RootElement, "ConfigOrigin");
                    writtenVersion = TryGetStringPropertyCaseInsensitive(doc.RootElement, "WrittenByVersion");
                    detectedSchema = TryGetIntPropertyCaseInsensitive(doc.RootElement, "ConfigSchemaVersion");
                }
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                return Incompatible(
                    configDir,
                    $"Configuration file '{name}' is corrupted or unreadable ({ex.Message}).",
                    installedAppVersion,
                    detectedOrigin,
                    detectedSchema);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Avoid forcing destructive reset on a transient file lock / permission hiccup.
                return new ConfigCompatibilityReport
                {
                    Status = ConfigCompatibilityStatus.Compatible,
                    HasConfigFiles = true,
                    ConfigDirectory = configDir,
                    DetectedVersion = installedAppVersion,
                    Reason = $"Could not inspect '{name}': {ex.Message}"
                };
            }
        }

        string? effectiveVersion = !string.IsNullOrWhiteSpace(writtenVersion) ? writtenVersion : installedAppVersion;

        // 2. Origin check: missing/null means legacy Mi Manager (pre-0.10.0) and migrates seamlessly.
        if (!string.IsNullOrWhiteSpace(detectedOrigin) &&
            !string.Equals(detectedOrigin.Trim(), OfficialOrigin, StringComparison.OrdinalIgnoreCase))
        {
            return Incompatible(
                configDir,
                $"These settings come from a different fork or variant ('{detectedOrigin.Trim()}') and cannot be safely transferred to {manifest.ProductName}.",
                effectiveVersion,
                detectedOrigin.Trim(),
                detectedSchema);
        }

        // 3. Schema check: negative or newer-than-supported schema requires clean install.
        if (detectedSchema is int schema)
        {
            if (schema < 0)
            {
                return Incompatible(
                    configDir,
                    $"Configuration schema version ({schema}) is invalid.",
                    effectiveVersion,
                    detectedOrigin,
                    schema);
            }

            if (schema > manifest.SupportedConfigSchemaVersion)
            {
                return Incompatible(
                    configDir,
                    $"These settings use a newer format (schema v{schema}) than {manifest.ProductName} {manifest.AppVersion} supports (v{manifest.SupportedConfigSchemaVersion}).",
                    effectiveVersion,
                    detectedOrigin,
                    schema);
            }
        }

        // 4. Minimum upgrade version check.
        if (!string.IsNullOrWhiteSpace(effectiveVersion) &&
            !string.IsNullOrWhiteSpace(manifest.MinUpgradeFromVersion) &&
            TryParseVersion(effectiveVersion, out var parsedCur) &&
            TryParseVersion(manifest.MinUpgradeFromVersion, out var parsedMin) &&
            parsedCur < parsedMin)
        {
            return Incompatible(
                configDir,
                $"These settings come from version {effectiveVersion}, which is older than the minimum supported upgrade version ({manifest.MinUpgradeFromVersion}).",
                effectiveVersion,
                detectedOrigin,
                detectedSchema);
        }

        return new ConfigCompatibilityReport
        {
            Status = ConfigCompatibilityStatus.Compatible,
            HasConfigFiles = true,
            ConfigDirectory = configDir,
            DetectedVersion = effectiveVersion,
            DetectedOrigin = detectedOrigin,
            DetectedSchemaVersion = detectedSchema,
            Reason = "Existing configuration is compatible and will be preserved."
        };
    }

    public static (string? BackupDirectory, int RemovedCount) BackupAndResetConfigs(
        string configDir,
        string? versionLabel,
        IInstallerLogger log)
    {
        if (string.IsNullOrWhiteSpace(configDir) || !Directory.Exists(configDir))
            return (null, 0);

        var existing = UserConfigFileNames
            .Select(name => (Name: name, Path: Path.Combine(configDir, name)))
            .Where(f => File.Exists(f.Path))
            .ToArray();

        if (existing.Length == 0)
            return (null, 0);

        string safeLabel = SanitizeLabel(string.IsNullOrWhiteSpace(versionLabel) ? "unknown" : versionLabel);
        string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        string backupDir = Path.Combine(configDir, $"backup-pre-{safeLabel}-{stamp}");
        Directory.CreateDirectory(backupDir);

        int removed = 0;
        foreach (var (name, fullPath) in existing)
        {
            string dst = Path.Combine(backupDir, name);
            File.Copy(fullPath, dst, overwrite: true);
            File.Delete(fullPath);
            log.Info($"Backed up '{name}' to '{dst}' and cleared original for clean install.");
            removed++;
        }

        // system-recovery.json and energy-saver-recovery.json are intentionally NEVER deleted here.
        return (backupDir, removed);
    }

    public static bool TryParseVersion(string raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string s = raw.Trim().TrimStart('v', 'V');
        int plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];
        int dash = s.IndexOf('-');
        if (dash >= 0) s = s[..dash];

        if (!Version.TryParse(s, out var parsed))
            return false;

        version = new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build));
        return true;
    }

    private static ConfigCompatibilityReport Incompatible(
        string configDir,
        string reason,
        string? detectedVersion,
        string? detectedOrigin,
        int? detectedSchema) => new()
    {
        Status = ConfigCompatibilityStatus.RequiresCleanInstall,
        Reason = reason,
        DetectedVersion = detectedVersion,
        DetectedOrigin = detectedOrigin,
        DetectedSchemaVersion = detectedSchema,
        HasConfigFiles = true,
        ConfigDirectory = configDir
    };

    private static string? TryGetStringPropertyCaseInsensitive(JsonElement obj, string name)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase) &&
                prop.Value.ValueKind == JsonValueKind.String)
            {
                return prop.Value.GetString();
            }
        }
        return null;
    }

    private static int? TryGetIntPropertyCaseInsensitive(JsonElement obj, string name)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase) &&
                prop.Value.ValueKind == JsonValueKind.Number &&
                prop.Value.TryGetInt32(out int val))
            {
                return val;
            }
        }
        return null;
    }

    private static string SanitizeLabel(string raw)
    {
        var chars = raw.Trim().Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray();
        return chars.Length > 0 ? new string(chars) : "unknown";
    }
}

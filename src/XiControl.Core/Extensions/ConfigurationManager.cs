using XiControl.Diagnostics;
using XiControl.SystemIntegration;

namespace XiControl.Extensions;

/// <summary>Explicit ownership classification for every Mi Manager configuration domain.</summary>
public enum ConfigurationDomain
{
    UserPreferences,
    QuickSettingsLayout,
    HomepageLayout,
    DeveloperOptions,
    HardwareOverrides,
    RecommendationDismissals,
    ApplicationConfiguration,
    SystemRecovery,
}

/// <summary>Metadata describing one configuration domain, its backing store, and reset protection.</summary>
public sealed record ConfigurationDomainInfo(
    ConfigurationDomain Domain,
    string DisplayName,
    string StorageFile,
    bool IsProtectedFromOrdinaryReset,
    bool IsBackendOwned);

/// <summary>Summary returned by <see cref="ConfigurationManager.ResetAllSettings"/> and <see cref="ConfigurationManager.FactoryResetUserData"/>.</summary>
public sealed record ConfigurationResetResult(
    bool Succeeded,
    IReadOnlyList<ConfigurationDomain> ResetDomains,
    IReadOnlyList<ConfigurationDomain> PreservedDomains,
    string? Error = null);

/// <summary>
/// Centralised configuration authority defining ownership and safe reset semantics across
/// GUI preferences (<c>extensions.json</c>), capability cache (<c>hardware-capabilities.json</c>),
/// backend configuration (<c>config.json</c>), and protected system recovery data
/// (<c>system-recovery.json</c>).
/// </summary>
public static class ConfigurationManager
{
    /// <summary>Authoritative registry of all configuration domains and their reset protection rules.</summary>
    public static IReadOnlyList<ConfigurationDomainInfo> Domains { get; } =
    [
        new(ConfigurationDomain.UserPreferences, "User preferences", "extensions.json", IsProtectedFromOrdinaryReset: false, IsBackendOwned: false),
        new(ConfigurationDomain.QuickSettingsLayout, "Quick Settings customisation", "extensions.json", IsProtectedFromOrdinaryReset: false, IsBackendOwned: false),
        new(ConfigurationDomain.HomepageLayout, "Homepage customisation", "extensions.json", IsProtectedFromOrdinaryReset: false, IsBackendOwned: false),
        new(ConfigurationDomain.DeveloperOptions, "Developer Options", "extensions.json", IsProtectedFromOrdinaryReset: false, IsBackendOwned: false),
        new(ConfigurationDomain.HardwareOverrides, "Hardware overrides", "extensions.json", IsProtectedFromOrdinaryReset: false, IsBackendOwned: false),
        new(ConfigurationDomain.RecommendationDismissals, "Recommendation dismissals", "extensions.json", IsProtectedFromOrdinaryReset: false, IsBackendOwned: false),
        new(ConfigurationDomain.ApplicationConfiguration, "Application configuration", "config.json", IsProtectedFromOrdinaryReset: false, IsBackendOwned: true),
        new(ConfigurationDomain.SystemRecovery, "System recovery journal", "system-recovery.json", IsProtectedFromOrdinaryReset: true, IsBackendOwned: true),
    ];

    /// <summary>
    /// Resets all user-configurable GUI preferences, layouts, Developer Options overrides,
    /// and recommendation dismissals to defaults while strictly preserving integral application
    /// components and the protected system recovery journal.
    /// </summary>
    public static ConfigurationResetResult ResetAllSettings(UiPreferencesService uiPrefs, bool includeDeveloperOverrides = true)
    {
        ArgumentNullException.ThrowIfNull(uiPrefs);
        try
        {
            uiPrefs.ResetAllSettings(includeDeveloperOverrides);

            var reset = new List<ConfigurationDomain>
            {
                ConfigurationDomain.UserPreferences,
                ConfigurationDomain.QuickSettingsLayout,
                ConfigurationDomain.HomepageLayout,
                ConfigurationDomain.RecommendationDismissals,
            };
            var preserved = new List<ConfigurationDomain>
            {
                ConfigurationDomain.ApplicationConfiguration,
                ConfigurationDomain.SystemRecovery,
            };

            if (includeDeveloperOverrides)
            {
                reset.Add(ConfigurationDomain.DeveloperOptions);
                reset.Add(ConfigurationDomain.HardwareOverrides);
            }
            else
            {
                preserved.Add(ConfigurationDomain.DeveloperOptions);
                preserved.Add(ConfigurationDomain.HardwareOverrides);
            }

            DiagnosticLogBuffer.Shared.Record("Config", "ResetAllSettings", "OK");
            return new ConfigurationResetResult(true, reset, preserved);
        }
        catch (Exception ex)
        {
            AppLog.Ex("ConfigurationManager.ResetAllSettings", ex);
            DiagnosticLogBuffer.Shared.Record("Config", "ResetAllSettings", "Failed", ex.Message);
            return new ConfigurationResetResult(false, [], [ConfigurationDomain.SystemRecovery], ex.Message);
        }
    }

    /// <summary>
    /// Performs the GUI-side Factory Reset: restores all default user customisation and clears the
    /// hardware capability cache while strictly preserving integral application files and keeping
    /// <c>system-recovery.json</c> untouched until the recovery restorer confirms Windows state is restored.
    /// </summary>
    public static ConfigurationResetResult FactoryResetUserData(
        UiPreferencesService uiPrefs,
        string? capabilityCachePath = null)
    {
        ArgumentNullException.ThrowIfNull(uiPrefs);
        try
        {
            uiPrefs.ResetAllSettings(includeDeveloperOverrides: true);

            string cachePath = string.IsNullOrWhiteSpace(capabilityCachePath)
                ? HardwareCapabilityEngine.DefaultCachePath
                : capabilityCachePath;
            try
            {
                if (File.Exists(cachePath))
                    File.Delete(cachePath);
            }
            catch (Exception ex)
            {
                AppLog.Ex("ConfigurationManager.DeleteCapabilityCache", ex);
            }

            var reset = new[]
            {
                ConfigurationDomain.UserPreferences,
                ConfigurationDomain.QuickSettingsLayout,
                ConfigurationDomain.HomepageLayout,
                ConfigurationDomain.DeveloperOptions,
                ConfigurationDomain.HardwareOverrides,
                ConfigurationDomain.RecommendationDismissals,
            };
            // SystemRecovery is intentionally preserved until MiManager-Setup's RecoveryJournalRestorer
            // verifies that all Windows settings have been restored cleanly.
            var preserved = new[] { ConfigurationDomain.SystemRecovery };

            DiagnosticLogBuffer.Shared.Record("Config", "FactoryResetUserData", "OK");
            return new ConfigurationResetResult(true, reset, preserved);
        }
        catch (Exception ex)
        {
            AppLog.Ex("ConfigurationManager.FactoryResetUserData", ex);
            DiagnosticLogBuffer.Shared.Record("Config", "FactoryResetUserData", "Failed", ex.Message);
            return new ConfigurationResetResult(false, [], [ConfigurationDomain.SystemRecovery], ex.Message);
        }
    }
}

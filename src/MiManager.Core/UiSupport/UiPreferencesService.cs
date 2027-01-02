using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using MiManager.Config;
using MiManager.Localization;

namespace MiManager.Extensions;

/// <summary>Immutable snapshot of all GUI-owned personalization and layout preferences (<c>extensions.json</c>).</summary>
public sealed record UiPreferencesSnapshot(
    string AppTheme,
    ImmutableArray<string>? QuickPanelModules,
    ImmutableArray<string>? HomeCards,
    IReadOnlyDictionary<string, long> DismissedRecommendations,
    bool QuickShareTileVisible,
    string QuickShareProvider,
    IReadOnlyDictionary<string, string> CustomShortcuts,
    (int X, int Y)? MonitorPosition,
    string? MonitorView,
    string? MonitorCompactMetric,
    string? CachedLanguage,
    bool ShowDeveloperOptionsInSidebar = false,
    bool DeveloperOptionsWarningAccepted = false,
    IReadOnlyDictionary<string, string>? CapabilityOverrides = null,
    bool DebugModeEnabled = false,
    bool IncludePreReleasesInUpdates = false,
    bool MonitorAlwaysOnTop = true,
    int MonitorIntervalMs = 1000,
    bool OsdCenteredStatusCards = true,
    string OsdMonitorMode = "active",
    bool OsdScrollLockEnabled = true,
    bool OsdExternalLockWatcher = true,
    bool OsdExternalMicWatcher = true,
    ImmutableArray<string>? OsdDisabledCategories = null,
    bool OsdEnabled = true);

/// <summary>
/// Thread-safe single-writer authority for Mi Manager UI-owned preferences (<c>extensions.json</c>),
/// including window/widget layout, theme, Quick Settings &amp; Home customization, recommendations dismissals,
/// Quick Share tile settings, cached language, and seamless one-time migration of legacy Monitor preferences
/// out of <see cref="AppConfig"/> (<c>config.json</c>).
/// </summary>
public sealed class UiPreferencesService
{
    private readonly ForkConfig _cfg;
    private readonly object _gate = new();
    private UiPreferencesSnapshot _current;

    internal ForkConfig Config => _cfg;

    public UiPreferencesSnapshot Current
    {
        get { lock (_gate) return _current; }
    }

    public event Action<UiPreferencesSnapshot>? Changed;

    public UiPreferencesService(ForkConfig cfg)
    {
        _cfg = cfg ?? throw new ArgumentNullException(nameof(cfg));
        _current = BuildSnapshot(_cfg);
    }

    public static UiPreferencesService Load() => new(ForkConfig.Load());

    public static string ReadCachedLanguageOrDefault(string? dataDir = null)
    {
        try
        {
            string path = string.IsNullOrWhiteSpace(dataDir)
                ? ForkConfig.FilePath
                : Path.Combine(dataDir, "extensions.json");

            if (File.Exists(path))
            {
                string raw = File.ReadAllText(path);
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    using var doc = JsonDocument.Parse(raw);
                    if (doc.RootElement.TryGetProperty("CachedLanguage", out var prop) &&
                        prop.ValueKind == JsonValueKind.String)
                    {
                        string? code = prop.GetString();
                        if (!string.IsNullOrWhiteSpace(code))
                            return code;
                    }
                }
            }
        }
        catch { /* non-fatal fallback */ }

        return Loc.Resolve(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
    }

    public (int X, int Y)? MonitorPosition => Current.MonitorPosition;
    public string? MonitorView => Current.MonitorView;
    public string? MonitorCompactMetric => Current.MonitorCompactMetric;

    public void SetAppTheme(string? theme)
    {
        string normalized = (theme ?? "").Trim().ToLowerInvariant();
        if (normalized is not ("system" or "dark" or "light"))
            normalized = "system";

        UiPreferencesSnapshot next;
        lock (_gate)
        {
            if (string.Equals(_cfg.AppTheme, normalized, StringComparison.OrdinalIgnoreCase))
                return;
            _cfg.AppTheme = normalized;
            _cfg.Save();
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    public void SetQuickPanelModules(IReadOnlyList<string>? moduleIds)
    {
        List<string>? normalized = moduleIds is null
            ? null
            : moduleIds.Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        if (normalized is { Count: 0 })
            normalized = null;

        UiPreferencesSnapshot next;
        lock (_gate)
        {
            _cfg.QuickPanelModules = normalized;
            _cfg.Save();
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    public void SetHomeCards(IReadOnlyList<string>? cardIds)
    {
        List<string>? normalized = cardIds is null
            ? null
            : cardIds.Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        if (normalized is { Count: 0 })
            normalized = null;

        UiPreferencesSnapshot next;
        lock (_gate)
        {
            _cfg.HomeCards = normalized;
            _cfg.Save();
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    public IReadOnlyList<RecommendationItem> EvaluateRecommendations(RecommendationContext ctx, long nowUtcMs)
    {
        lock (_gate)
            return HomeRecommendations.Evaluate(ctx, _cfg, nowUtcMs);
    }

    public bool HasActiveRecommendationDismissals(long nowUtcMs)
    {
        lock (_gate)
            return HomeRecommendations.HasActiveDismissals(_cfg, nowUtcMs);
    }

    public void DismissRecommendationForOneWeek(string id, long nowUtcMs)
    {
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            HomeRecommendations.DismissForOneWeek(_cfg, id, nowUtcMs, save: true);
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    public void DismissRecommendationPermanently(string id)
    {
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            HomeRecommendations.DismissPermanently(_cfg, id, save: true);
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    public void ResetRecommendationDismissals()
    {
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            HomeRecommendations.ResetDismissals(_cfg, save: true);
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    public void SetQuickShareTileVisible(bool visible)
    {
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            if (_cfg.QuickShareTileVisible == visible) return;
            _cfg.QuickShareTileVisible = visible;
            _cfg.Save();
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    public void SetQuickShareProvider(string? provider)
    {
        string normalized = string.Equals(provider, "samsung", StringComparison.OrdinalIgnoreCase)
            ? "samsung"
            : "google";

        UiPreferencesSnapshot next;
        lock (_gate)
        {
            if (string.Equals(_cfg.QuickShareProvider, normalized, StringComparison.OrdinalIgnoreCase))
                return;
            _cfg.QuickShareProvider = normalized;
            _cfg.Save();
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    public void SetCachedLanguage(string? language)
    {
        string? normalized = string.IsNullOrWhiteSpace(language) ? null : language.Trim();
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            if (string.Equals(_cfg.CachedLanguage, normalized, StringComparison.Ordinal))
                return;
            _cfg.CachedLanguage = normalized;
            _cfg.Save();
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    public void SetMonitorPosition(int x, int y)
    {
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            if (_cfg.MonitorX == x && _cfg.MonitorY == y) return;
            _cfg.MonitorX = x;
            _cfg.MonitorY = y;
            _cfg.Save();
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    public void SetMonitorView(string? view)
    {
        string? normalized = ForkConfig.NormalizeMonitorView(view);
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            if (string.Equals(_cfg.MonitorView, normalized, StringComparison.OrdinalIgnoreCase)) return;
            _cfg.MonitorView = normalized;
            _cfg.Save();
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    public void SetMonitorCompactMetric(string? metric)
    {
        string? normalized = ForkConfig.NormalizeMonitorMetric(metric);
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            if (string.Equals(_cfg.MonitorCompactMetric, normalized, StringComparison.OrdinalIgnoreCase)) return;
            _cfg.MonitorCompactMetric = normalized;
            _cfg.Save();
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    public bool MonitorAlwaysOnTop => Current.MonitorAlwaysOnTop;
    public int MonitorIntervalMs => Current.MonitorIntervalMs;
    public bool OsdEnabled => Current.OsdEnabled;
    public bool OsdCenteredStatusCards => Current.OsdCenteredStatusCards;
    public string OsdMonitorMode => Current.OsdMonitorMode;
    public bool OsdScrollLockEnabled => Current.OsdScrollLockEnabled;
    public bool OsdExternalLockWatcher => Current.OsdExternalLockWatcher;
    public bool OsdExternalMicWatcher => Current.OsdExternalMicWatcher;

    public bool IsOsdCategoryEnabled(string categoryId)
    {
        var disabled = Current.OsdDisabledCategories;
        if (disabled is null || disabled.Value.IsDefaultOrEmpty) return true;
        return !disabled.Value.Any(c => string.Equals(c, categoryId, StringComparison.OrdinalIgnoreCase));
    }

    public void SetOsdEnabled(bool enabled)
    {
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            if (_cfg.OsdEnabled == enabled) return;
            _cfg.OsdEnabled = enabled;
            _cfg.Save();
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    public void SetOsdCenteredStatusCards(bool enabled)
    {
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            if (_cfg.OsdCenteredStatusCards == enabled) return;
            _cfg.OsdCenteredStatusCards = enabled;
            _cfg.Save();
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    public void SetOsdMonitorMode(string? mode)
    {
        string normalized = ForkConfig.NormalizeOsdMonitorMode(mode);
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            if (string.Equals(_cfg.OsdMonitorMode, normalized, StringComparison.OrdinalIgnoreCase)) return;
            _cfg.OsdMonitorMode = normalized;
            _cfg.Save();
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    public void SetOsdScrollLockEnabled(bool enabled)
    {
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            if (_cfg.OsdScrollLockEnabled == enabled) return;
            _cfg.OsdScrollLockEnabled = enabled;
            _cfg.Save();
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    public void SetOsdExternalLockWatcher(bool enabled)
    {
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            if (_cfg.OsdExternalLockWatcher == enabled) return;
            _cfg.OsdExternalLockWatcher = enabled;
            _cfg.Save();
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    public void SetOsdExternalMicWatcher(bool enabled)
    {
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            if (_cfg.OsdExternalMicWatcher == enabled) return;
            _cfg.OsdExternalMicWatcher = enabled;
            _cfg.Save();
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    public void SetOsdCategoryEnabled(string categoryId, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(categoryId)) return;
        string clean = categoryId.Trim().ToLowerInvariant();
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            var list = _cfg.OsdDisabledCategories is not null
                ? new List<string>(_cfg.OsdDisabledCategories)
                : new List<string>();
            if (enabled)
                list.RemoveAll(s => string.Equals(s, clean, StringComparison.OrdinalIgnoreCase));
            else if (!list.Any(s => string.Equals(s, clean, StringComparison.OrdinalIgnoreCase)))
                list.Add(clean);
            _cfg.OsdDisabledCategories = list.Count > 0 ? list : null;
            _cfg.Save();
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    public void SetMonitorAlwaysOnTop(bool alwaysOnTop)
    {
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            if (_cfg.MonitorAlwaysOnTop == alwaysOnTop) return;
            _cfg.MonitorAlwaysOnTop = alwaysOnTop;
            _cfg.Save();
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    public void SetMonitorIntervalMs(int intervalMs)
    {
        int normalized = ForkConfig.NormalizeMonitorIntervalMs(intervalMs);
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            if (_cfg.MonitorIntervalMs == normalized) return;
            _cfg.MonitorIntervalMs = normalized;
            _cfg.Save();
            next = _current = BuildSnapshot(_cfg);
        }
        Changed?.Invoke(next);
    }

    /// <summary>
    /// Performs a one-time non-destructive import of <c>MonitorX</c>, <c>MonitorY</c>,
    /// <c>MonitorView</c>, and <c>MonitorCompactMetric</c> from <see cref="AppConfig"/> (<c>config.json</c>)
    /// into <see cref="ForkConfig"/> (<c>extensions.json</c>), then clears the legacy fields from <c>config.json</c>.
    /// </summary>
    internal bool ImportLegacyMonitorPreferences(AppConfig legacyCfg, bool saveChanges = true)
    {
        ArgumentNullException.ThrowIfNull(legacyCfg);
        bool importedAny = false;
        bool clearedLegacy = false;
        UiPreferencesSnapshot? next = null;

        lock (_gate)
        {
            if (_cfg.MonitorPreferencesMigrated)
            {
                if (legacyCfg.MonitorX is not null || legacyCfg.MonitorY is not null ||
                    legacyCfg.MonitorView is not null || legacyCfg.MonitorCompactMetric is not null)
                {
                    legacyCfg.MonitorX = null;
                    legacyCfg.MonitorY = null;
                    legacyCfg.MonitorView = null;
                    legacyCfg.MonitorCompactMetric = null;
                    if (saveChanges) legacyCfg.Save();
                }
                return false;
            }

            if (_cfg.MonitorX is null && _cfg.MonitorY is null &&
                legacyCfg.MonitorX is int lx && legacyCfg.MonitorY is int ly)
            {
                _cfg.MonitorX = lx;
                _cfg.MonitorY = ly;
                importedAny = true;
            }

            if (_cfg.MonitorView is null && !string.IsNullOrWhiteSpace(legacyCfg.MonitorView))
            {
                _cfg.MonitorView = ForkConfig.NormalizeMonitorView(legacyCfg.MonitorView);
                if (_cfg.MonitorView is not null) importedAny = true;
            }

            if (_cfg.MonitorCompactMetric is null && !string.IsNullOrWhiteSpace(legacyCfg.MonitorCompactMetric))
            {
                _cfg.MonitorCompactMetric = ForkConfig.NormalizeMonitorMetric(legacyCfg.MonitorCompactMetric);
                if (_cfg.MonitorCompactMetric is not null) importedAny = true;
            }

            if (legacyCfg.MonitorX is not null || legacyCfg.MonitorY is not null ||
                legacyCfg.MonitorView is not null || legacyCfg.MonitorCompactMetric is not null)
            {
                legacyCfg.MonitorX = null;
                legacyCfg.MonitorY = null;
                legacyCfg.MonitorView = null;
                legacyCfg.MonitorCompactMetric = null;
                clearedLegacy = true;
            }

            _cfg.MonitorPreferencesMigrated = true;
            if (saveChanges)
                _cfg.Save();
            next = _current = BuildSnapshot(_cfg);
        }

        if (clearedLegacy && saveChanges)
            legacyCfg.Save();

        if (importedAny)
            Log.Write("UiPreferencesService: migrated Monitor position/view preferences from config.json -> extensions.json");

        if (next is not null)
            Changed?.Invoke(next);

        return importedAny;
    }

    public void SetShowDeveloperOptionsInSidebar(bool show)
    {
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            if (_cfg.ShowDeveloperOptionsInSidebar == show) return;
            _cfg.ShowDeveloperOptionsInSidebar = show;
            _cfg.Save();
            next = BuildSnapshot(_cfg);
            _current = next;
        }
        Changed?.Invoke(next);
    }

    public void SetDeveloperOptionsWarningAccepted(bool accepted)
    {
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            if (_cfg.DeveloperOptionsWarningAccepted == accepted) return;
            _cfg.DeveloperOptionsWarningAccepted = accepted;
            _cfg.Save();
            next = BuildSnapshot(_cfg);
            _current = next;
        }
        Changed?.Invoke(next);
    }

    public void SetCapabilityOverride(string capabilityKey, string? overrideValue)
    {
        if (string.IsNullOrWhiteSpace(capabilityKey)) return;
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            var dict = _cfg.CapabilityOverrides is not null
                ? new Dictionary<string, string>(_cfg.CapabilityOverrides, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(overrideValue) || string.Equals(overrideValue, "Automatic", StringComparison.OrdinalIgnoreCase))
                dict.Remove(capabilityKey);
            else
                dict[capabilityKey] = overrideValue;

            _cfg.CapabilityOverrides = dict.Count > 0 ? dict : null;
            _cfg.Save();
            next = BuildSnapshot(_cfg);
            _current = next;
        }
        Changed?.Invoke(next);
    }

    public void ResetCapabilityOverrides()
    {
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            if (_cfg.CapabilityOverrides is null || _cfg.CapabilityOverrides.Count == 0) return;
            _cfg.CapabilityOverrides = null;
            _cfg.Save();
            next = BuildSnapshot(_cfg);
            _current = next;
        }
        Changed?.Invoke(next);
    }

    public void SetDebugModeEnabled(bool enabled)
    {
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            if (_cfg.DebugModeEnabled == enabled) return;
            _cfg.DebugModeEnabled = enabled;
            _cfg.Save();
            next = BuildSnapshot(_cfg);
            _current = next;
        }
        Changed?.Invoke(next);
    }

    public void SetIncludePreReleasesInUpdates(bool include)
    {
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            if (_cfg.IncludePreReleasesInUpdates == include) return;
            _cfg.IncludePreReleasesInUpdates = include;
            _cfg.Save();
            next = BuildSnapshot(_cfg);
            _current = next;
        }
        Changed?.Invoke(next);
    }

    /// <summary>
    /// Resets all user-configurable preferences and layouts to their default values while preserving
    /// migration flags, update metadata, and never touching backend configuration or system recovery.
    /// </summary>
    public void ResetAllSettings(bool includeDeveloperOverrides = true)
    {
        UiPreferencesSnapshot next;
        lock (_gate)
        {
            _cfg.ResetUserPreferences(preserveMigrationState: true, save: false);

            if (includeDeveloperOverrides)
            {
                _cfg.ShowDeveloperOptionsInSidebar = false;
                _cfg.DeveloperOptionsWarningAccepted = false;
                _cfg.DebugModeEnabled = false;
                _cfg.CapabilityOverrides = null;
            }

            _cfg.Normalize();
            _cfg.Save();
            next = BuildSnapshot(_cfg);
            _current = next;
        }
        Changed?.Invoke(next);
    }

    private static UiPreferencesSnapshot BuildSnapshot(ForkConfig cfg) => new(
        AppTheme: cfg.AppTheme ?? "system",
        QuickPanelModules: cfg.QuickPanelModules is { Count: > 0 } qp ? [.. qp] : null,
        HomeCards: cfg.HomeCards is { Count: > 0 } hc ? [.. hc] : null,
        DismissedRecommendations: cfg.DismissedRecommendations is { Count: > 0 } d
            ? new Dictionary<string, long>(d, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase),
        QuickShareTileVisible: cfg.QuickShareTileVisible,
        QuickShareProvider: cfg.QuickShareProvider ?? "google",
        CustomShortcuts: cfg.CustomShortcuts is { Count: > 0 } cs
            ? new Dictionary<string, string>(cs)
            : new Dictionary<string, string>(),
        MonitorPosition: cfg.MonitorX is int x && cfg.MonitorY is int y ? (x, y) : null,
        MonitorView: cfg.MonitorView,
        MonitorCompactMetric: cfg.MonitorCompactMetric,
        CachedLanguage: cfg.CachedLanguage,
        ShowDeveloperOptionsInSidebar: cfg.ShowDeveloperOptionsInSidebar,
        DeveloperOptionsWarningAccepted: cfg.DeveloperOptionsWarningAccepted,
        CapabilityOverrides: cfg.CapabilityOverrides is { Count: > 0 } co
            ? new Dictionary<string, string>(co, StringComparer.OrdinalIgnoreCase)
            : null,
        DebugModeEnabled: cfg.DebugModeEnabled,
        IncludePreReleasesInUpdates: cfg.IncludePreReleasesInUpdates,
        MonitorAlwaysOnTop: cfg.MonitorAlwaysOnTop,
        MonitorIntervalMs: cfg.MonitorIntervalMs,
        OsdCenteredStatusCards: cfg.OsdCenteredStatusCards,
        OsdMonitorMode: cfg.OsdMonitorMode ?? "active",
        OsdScrollLockEnabled: cfg.OsdScrollLockEnabled,
        OsdExternalLockWatcher: cfg.OsdExternalLockWatcher,
        OsdExternalMicWatcher: cfg.OsdExternalMicWatcher,
        OsdDisabledCategories: cfg.OsdDisabledCategories is { Count: > 0 } dc ? [.. dc] : null,
        OsdEnabled: cfg.OsdEnabled);
}

using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using XiControl.Config;
using XiControl.SystemIntegration;

namespace XiControl.Extensions;

internal sealed record AppConfigRecoveryFields(
    int? AwakeSavedLidAc,
    Guid? AwakeSavedLidScheme,
    string? TouchpadDeviceId,
    bool TouchpadPersistOff,
    bool TouchpadSoftOff,
    bool TouchpadKeepOff,
    string? TouchscreenDeviceId,
    bool TouchscreenPersistOff,
    bool TouchscreenSoftOff,
    bool TouchscreenKeepOff,
    bool TouchpadDeadZone,
    bool TouchpadEdgeSliders,
    IReadOnlyDictionary<string, string>? OemServiceStartTypes)
{
    public static AppConfigRecoveryFields From(AppConfig cfg) => new(
        cfg.AwakeSavedLidAc,
        cfg.AwakeSavedLidScheme,
        cfg.TouchpadDeviceId,
        cfg.TouchpadPersistOff,
        cfg.TouchpadSoftOff,
        cfg.TouchpadKeepOff,
        cfg.TouchscreenDeviceId,
        cfg.TouchscreenPersistOff,
        cfg.TouchscreenSoftOff,
        cfg.TouchscreenKeepOff,
        cfg.TouchpadDeadZone,
        cfg.TouchpadEdgeSliders,
        cfg.OemServiceStartTypes is { Count: > 0 } d
            ? new Dictionary<string, string>(d, StringComparer.OrdinalIgnoreCase)
            : null);
}

public sealed record AwakeLidRecoveryState
{
    public int OriginalLidAc { get; init; }
    public Guid? SchemeGuid { get; init; }
}

public sealed record HidDeviceRecoveryState
{
    public string? DeviceId { get; init; }
    public bool PersistOff { get; init; }
    public bool SoftOff { get; init; }
    public bool KeepOff { get; init; }

    [JsonIgnore]
    public bool HasActiveMutation => PersistOff || SoftOff;
}

public sealed record SuperCurtainRecoveryState
{
    public bool BottomDeadZoneActive { get; init; }
    public bool EdgeCurtainsActive { get; init; }

    [JsonIgnore]
    public bool HasAnyActive => BottomDeadZoneActive || EdgeCurtainsActive;
}

public sealed record OemServiceRecoveryState
{
    public Dictionary<string, string> OriginalStartTypes { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> DisabledByUs { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool HasAnyState => OriginalStartTypes.Count > 0 || DisabledByUs.Count > 0;
}

public sealed record SystemRecoverySnapshot
{
    public int SchemaVersion { get; init; } = 1;
    public DateTimeOffset UpdatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public EnergySaverRecoveryState? EnergySaver { get; init; }
    public AwakeLidRecoveryState? AwakeLid { get; init; }
    public HidDeviceRecoveryState? Touchpad { get; init; }
    public HidDeviceRecoveryState? Touchscreen { get; init; }
    public SuperCurtainRecoveryState? SuperCurtains { get; init; }
    public OemServiceRecoveryState? OemServices { get; init; }

    [JsonIgnore]
    public bool IsClean =>
        EnergySaver is null &&
        AwakeLid is null &&
        (Touchpad is null || !Touchpad.HasActiveMutation) &&
        (Touchscreen is null || !Touchscreen.HasActiveMutation) &&
        (SuperCurtains is null || !SuperCurtains.HasAnyActive) &&
        (OemServices is null || !OemServices.HasAnyState);
}

/// <summary>
/// Unified crash-, reset-, and uninstall-resilient system recovery journal persisted at
/// <c>%LOCALAPPDATA%\Mi Manager\system-recovery.json</c>.
/// <para>
/// Tracks temporary OS and hardware mutations made by Mi Manager:
/// Windows Energy Saver thresholds, <see cref="AwakeMode"/> AC lid-close overrides,
/// <see cref="HidNodeToggle"/> disabled devnodes (Touchpad &amp; Touchscreen),
/// Precision Touchpad <c>SuperCurtain*</c> HKLM keys, and Xiaomi OEM service takeover state.
/// </para>
/// </summary>
internal sealed class SystemStateRecoveryJournal : IEnergySaverRecoveryStore
{
    public const string FileName = "system-recovery.json";
    public const string LegacyEnergySaverFileName = "energy-saver-recovery.json";
    private const string PrecisionTouchpadRegKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\PrecisionTouchPad";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _path;
    private readonly string _legacyEnergySaverPath;
    private readonly Action<string, string> _writeText;
    private readonly object _gate = new();
    private string? _lastSerialized;
    private long _nextConfigSyncSeq;
    private long _lastAppliedConfigSyncSeq;

    public string FilePath => _path;

    public SystemStateRecoveryJournal(string? path = null, string? legacyEnergySaverPath = null)
        : this(path, legacyEnergySaverPath, writeTextOverride: null)
    {
    }

    internal SystemStateRecoveryJournal(
        string? path,
        string? legacyEnergySaverPath,
        Action<string, string>? writeTextOverride)
    {
        _writeText = writeTextOverride ?? JsonFileSafety.AtomicWriteText;
        if (!string.IsNullOrWhiteSpace(path))
        {
            _path = path;
            string dir = Path.GetDirectoryName(path) ?? ".";
            _legacyEnergySaverPath = legacyEnergySaverPath ?? Path.Combine(dir, LegacyEnergySaverFileName);
        }
        else
        {
            string localDir = Path.Combine(ResolveLocalAppData(), "Mi Manager");
            _path = Path.Combine(localDir, FileName);
            _legacyEnergySaverPath = legacyEnergySaverPath ?? Path.Combine(localDir, LegacyEnergySaverFileName);
        }

        MigrateLegacyEnergySaverFileIfNeeded();
    }

    public SystemRecoverySnapshot LoadSnapshot()
    {
        lock (_gate)
        {
            return LoadSnapshotCore().Snapshot;
        }
    }

    public void SaveSnapshot(SystemRecoverySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
        {
            _ = SaveSnapshotCore(snapshot);
        }
    }

    // ---- IEnergySaverRecoveryStore implementation ----

    EnergySaverRecoveryState? IEnergySaverRecoveryStore.Load() => LoadEnergySaver();

    public EnergySaverRecoveryState? LoadEnergySaver()
    {
        lock (_gate)
        {
            return LoadSnapshotCore().Snapshot.EnergySaver;
        }
    }

    public void Save(EnergySaverRecoveryState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_gate)
        {
            var (current, loadOk) = LoadSnapshotCore();
            if (!loadOk)
            {
                Log.Write("SystemRecoveryJournal: skipped EnergySaver Save because existing journal could not be read");
                return;
            }
            _ = SaveSnapshotCore(current with
            {
                EnergySaver = state,
                UpdatedAtUtc = DateTimeOffset.UtcNow,
            });
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            var (current, loadOk) = LoadSnapshotCore();
            if (!loadOk)
            {
                Log.Write("SystemRecoveryJournal: skipped EnergySaver Clear because existing journal could not be read");
                return;
            }
            if (current.EnergySaver is null) return;
            _ = SaveSnapshotCore(current with
            {
                EnergySaver = null,
                UpdatedAtUtc = DateTimeOffset.UtcNow,
            });
        }
    }

    /// <summary>
    /// Mirrors live recovery-critical fields from <see cref="AppConfig"/> whenever <c>config.json</c> is saved.
    /// Avoids touching disk when none of the tracked recovery domains have changed.
    /// </summary>
    public void SyncFromAppConfig(AppConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        SyncFromAppConfigSnapshot(AppConfigRecoveryFields.From(cfg));
    }

    /// <summary>
    /// Allocates a strictly increasing sequence number for <see cref="AtomicConfigStore"/> saves
    /// so overlapping config writes can never apply an older recovery snapshot over a newer one.
    /// </summary>
    internal long AllocateConfigSyncSequence() => Interlocked.Increment(ref _nextConfigSyncSeq);

    internal void SyncFromAppConfigSnapshot(AppConfigRecoveryFields fields, long? syncSequence = null)
    {
        ArgumentNullException.ThrowIfNull(fields);
        lock (_gate)
        {
            if (syncSequence is long seq && seq <= _lastAppliedConfigSyncSeq)
                return;

            var (current, loadOk) = LoadSnapshotCore();
            if (!loadOk)
            {
                Log.Write("SystemRecoveryJournal: skipped SyncFromAppConfig because existing journal could not be read");
                return;
            }

            AwakeLidRecoveryState? awake = fields.AwakeSavedLidAc is int savedLid
                ? new AwakeLidRecoveryState { OriginalLidAc = savedLid, SchemeGuid = fields.AwakeSavedLidScheme }
                : null;

            HidDeviceRecoveryState? touchpad = (fields.TouchpadPersistOff || fields.TouchpadSoftOff)
                ? new HidDeviceRecoveryState
                {
                    DeviceId = fields.TouchpadDeviceId,
                    PersistOff = fields.TouchpadPersistOff,
                    SoftOff = fields.TouchpadSoftOff,
                    KeepOff = fields.TouchpadKeepOff,
                }
                : null;

            HidDeviceRecoveryState? touchscreen = (fields.TouchscreenPersistOff || fields.TouchscreenSoftOff)
                ? new HidDeviceRecoveryState
                {
                    DeviceId = fields.TouchscreenDeviceId,
                    PersistOff = fields.TouchscreenPersistOff,
                    SoftOff = fields.TouchscreenSoftOff,
                    KeepOff = fields.TouchscreenKeepOff,
                }
                : null;

            // Mirrors live AppConfig SuperCurtain settings once journal sync is armed (after startup hydration).
            bool bottomActive = fields.TouchpadDeadZone;
            bool edgesActive = fields.TouchpadEdgeSliders;
            SuperCurtainRecoveryState? curtains = (bottomActive || edgesActive)
                ? new SuperCurtainRecoveryState
                {
                    BottomDeadZoneActive = bottomActive,
                    EdgeCurtainsActive = edgesActive,
                }
                : null;

            OemServiceRecoveryState? oem = MergeOemState(current.OemServices, fields.OemServiceStartTypes);

            var next = current with
            {
                AwakeLid = awake,
                Touchpad = touchpad,
                Touchscreen = touchscreen,
                SuperCurtains = curtains,
                OemServices = oem,
            };

            if (SnapshotsSemanticallyEqual(current, next))
            {
                if (syncSequence is long eqSeq)
                    _lastAppliedConfigSyncSeq = eqSeq;
                return;
            }

            if (SaveSnapshotCore(next with { UpdatedAtUtc = DateTimeOffset.UtcNow }) && syncSequence is long savedSeq)
                _lastAppliedConfigSyncSeq = savedSeq;
        }
    }

    /// <summary>
    /// Records explicit Xiaomi OEM service takeover or re-enable actions from Settings -> Drivers.
    /// </summary>
    public void RecordOemServiceTransition(string serviceName, bool enabled, Dictionary<string, string>? configuredStartTypes)
    {
        if (string.IsNullOrWhiteSpace(serviceName)) return;
        lock (_gate)
        {
            var (current, loadOk) = LoadSnapshotCore();
            if (!loadOk)
            {
                Log.Write("SystemRecoveryJournal: skipped RecordOemServiceTransition because existing journal could not be read");
                return;
            }
            var startTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (current.OemServices?.OriginalStartTypes is { } prevTypes)
            {
                foreach (var kv in prevTypes)
                    startTypes[kv.Key] = kv.Value;
            }
            if (configuredStartTypes is not null)
            {
                foreach (var kv in configuredStartTypes)
                    if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                        startTypes[kv.Key] = kv.Value;
            }

            var disabledByUs = new HashSet<string>(
                current.OemServices?.DisabledByUs ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            if (!enabled)
                disabledByUs.Add(serviceName);
            else
                disabledByUs.Remove(serviceName);

            OemServiceRecoveryState? nextOem = (startTypes.Count > 0 || disabledByUs.Count > 0)
                ? new OemServiceRecoveryState { OriginalStartTypes = startTypes, DisabledByUs = disabledByUs }
                : null;

            _ = SaveSnapshotCore(current with
            {
                OemServices = nextOem,
                UpdatedAtUtc = DateTimeOffset.UtcNow,
            });
        }
    }

    /// <summary>
    /// Reconciles recovery state into <paramref name="cfg"/> prior to <see cref="Ui.AppController.Startup"/>.
    /// If <c>config.json</c> was reset or deleted after an abnormal crash/kill while temporary OS mutations
    /// were active, re-hydrates the recovery bookkeeping so upstream's startup recovery routines restore
    /// Windows lid-close actions, disabled HID devnodes, and orphaned Precision Touchpad <c>SuperCurtain*</c> keys.
    /// <para>
    /// Intentional recovery semantics:
    /// <list type="bullet">
    /// <item><c>OemServices.DisabledByUs</c> is intentionally persisted for Phase 5 uninstall/factory-reset restoration
    /// and is not auto-re-enabled on normal app startup; only <c>OriginalStartTypes</c> is hydrated so Settings -&gt; Drivers
    /// always knows the pre-takeover start type.</item>
    /// <item><c>HidDeviceRecoveryState.KeepOff</c> is recorded for diagnostic/uninstall awareness; after a <c>config.json</c>
    /// wipe/reset, <c>freshCfg.TouchpadKeepOff</c> defaults to <c>false</c>, intentionally allowing upstream
    /// <c>RestoreAfterBoot()</c> to re-enable previously disabled input devices so a reset never locks the user out
    /// of their touchpad or touchscreen.</item>
    /// </list>
    /// </para>
    /// </summary>
    public bool HydrateConfigForStartupRecovery(
        AppConfig cfg,
        Func<bool, bool, bool>? cleanOrphanedSuperCurtains = null,
        Action? onSuperCurtainsCleaned = null)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        bool hydratedConfig = false;
        bool cleanBottomCurtain = false;
        bool cleanEdgeCurtains = false;

        lock (_gate)
        {
            var (snap, loadOk) = LoadSnapshotCore();
            if (!loadOk)
                return false;

            // 1. AwakeMode lid-close recovery
            if (cfg.AwakeSavedLidAc is null && snap.AwakeLid is { } lid)
            {
                cfg.AwakeSavedLidAc = lid.OriginalLidAc;
                cfg.AwakeSavedLidScheme = lid.SchemeGuid;
                hydratedConfig = true;
                Log.Write($"SystemRecoveryJournal: hydrated AwakeMode lid-close recovery (savedLid={lid.OriginalLidAc}, scheme={lid.SchemeGuid})");
            }

            // 2. Touchpad devnode recovery (KeepOff intentionally NOT restored so reset never locks out input)
            if (!cfg.TouchpadPersistOff && !cfg.TouchpadSoftOff && snap.Touchpad is { HasActiveMutation: true } tp)
            {
                if (!string.IsNullOrWhiteSpace(tp.DeviceId))
                    cfg.TouchpadDeviceId ??= tp.DeviceId;
                cfg.TouchpadPersistOff = tp.PersistOff;
                cfg.TouchpadSoftOff = tp.SoftOff;
                hydratedConfig = true;
                Log.Write($"SystemRecoveryJournal: hydrated Touchpad devnode recovery (persistOff={tp.PersistOff}, softOff={tp.SoftOff})");
            }

            // 3. Touchscreen devnode recovery (KeepOff intentionally NOT restored so reset never locks out input)
            if (!cfg.TouchscreenPersistOff && !cfg.TouchscreenSoftOff && snap.Touchscreen is { HasActiveMutation: true } ts)
            {
                if (!string.IsNullOrWhiteSpace(ts.DeviceId))
                    cfg.TouchscreenDeviceId ??= ts.DeviceId;
                cfg.TouchscreenPersistOff = ts.PersistOff;
                cfg.TouchscreenSoftOff = ts.SoftOff;
                hydratedConfig = true;
                Log.Write($"SystemRecoveryJournal: hydrated Touchscreen devnode recovery (persistOff={ts.PersistOff}, softOff={ts.SoftOff})");
            }

            // 4. Preserve pre-takeover OEM service start types across config.json resets (DisabledByUs is for Phase 5 uninstall/reset)
            if ((cfg.OemServiceStartTypes is null || cfg.OemServiceStartTypes.Count == 0) &&
                snap.OemServices?.OriginalStartTypes is { Count: > 0 } origOem)
            {
                cfg.OemServiceStartTypes = new Dictionary<string, string>(origOem, StringComparer.OrdinalIgnoreCase);
                hydratedConfig = true;
                Log.Write("SystemRecoveryJournal: hydrated Xiaomi OEM service original start types");
            }

            // 5. Orphaned Precision Touchpad SuperCurtain* HKLM keys when config.json has them disabled
            if (snap.SuperCurtains is { HasAnyActive: true } curtains)
            {
                cleanBottomCurtain = curtains.BottomDeadZoneActive && !cfg.TouchpadDeadZone;
                cleanEdgeCurtains = curtains.EdgeCurtainsActive && !cfg.TouchpadEdgeSliders;
            }
        }

        if (cleanBottomCurtain || cleanEdgeCurtains)
        {
            var cleaner = cleanOrphanedSuperCurtains ?? TryCleanRegistrySuperCurtains;
            bool cleaned = false;
            try
            {
                cleaned = cleaner(cleanBottomCurtain, cleanEdgeCurtains);
            }
            catch (Exception ex)
            {
                Log.Ex("SystemRecoveryJournal.CleanSuperCurtains", ex);
            }

            if (cleaned)
            {
                lock (_gate)
                {
                    var (snap, loadOk) = LoadSnapshotCore();
                    if (loadOk && snap.SuperCurtains is { } cur)
                    {
                        bool remBottom = cleanBottomCurtain ? false : cur.BottomDeadZoneActive;
                        bool remEdges = cleanEdgeCurtains ? false : cur.EdgeCurtainsActive;
                        _ = SaveSnapshotCore(snap with
                        {
                            SuperCurtains = (remBottom || remEdges)
                                ? new SuperCurtainRecoveryState { BottomDeadZoneActive = remBottom, EdgeCurtainsActive = remEdges }
                                : null,
                            UpdatedAtUtc = DateTimeOffset.UtcNow,
                        });
                    }
                }

                try { onSuperCurtainsCleaned?.Invoke(); }
                catch (Exception ex) { Log.Ex("SystemRecoveryJournal.OnSuperCurtainsCleaned", ex); }
            }
            else
            {
                Log.Write("SystemRecoveryJournal: orphaned SuperCurtain* registry cleanup did not complete; retaining recovery flags");
            }
        }

        return hydratedConfig;
    }

    private static bool TryCleanRegistrySuperCurtains(bool cleanBottom, bool cleanEdges)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(PrecisionTouchpadRegKey, writable: true);
            if (key is null)
            {
                using var readOnly = Registry.LocalMachine.OpenSubKey(PrecisionTouchpadRegKey, writable: false);
                if (readOnly is null)
                    return true; // Key does not exist at all — nothing orphaned.

                Log.Write($"SystemRecoveryJournal: cannot open HKLM\\{PrecisionTouchpadRegKey} writable (insufficient permissions); retaining SuperCurtains recovery flags");
                return false;
            }

            if (cleanBottom)
            {
                key.DeleteValue("SuperCurtainBottom", throwOnMissingValue: false);
                Log.Write("SystemRecoveryJournal: removed orphaned HKLM SuperCurtainBottom");
            }
            if (cleanEdges)
            {
                key.DeleteValue("SuperCurtainLeft", throwOnMissingValue: false);
                key.DeleteValue("SuperCurtainRight", throwOnMissingValue: false);
                Log.Write("SystemRecoveryJournal: removed orphaned HKLM SuperCurtainLeft/SuperCurtainRight");
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Ex("SystemRecoveryJournal.TryCleanRegistrySuperCurtains", ex);
            return false;
        }
    }

    private void MigrateLegacyEnergySaverFileIfNeeded()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_legacyEnergySaverPath))
                    return;

                string raw;
                try
                {
                    raw = File.ReadAllText(_legacyEnergySaverPath);
                }
                catch (IOException ex)
                {
                    Log.Ex("SystemRecoveryJournal.MigrateLegacyReadIo", ex);
                    return; // Transient IO error — preserve legacy file for next launch.
                }
                catch (UnauthorizedAccessException ex)
                {
                    Log.Ex("SystemRecoveryJournal.MigrateLegacyReadAccess", ex);
                    return; // Permission error — preserve legacy file.
                }

                if (string.IsNullOrWhiteSpace(raw))
                {
                    try { File.Delete(_legacyEnergySaverPath); } catch { /* best effort */ }
                    return;
                }

                EnergySaverRecoveryState? legacy;
                try
                {
                    legacy = JsonSerializer.Deserialize<EnergySaverRecoveryState>(raw, JsonOpts);
                }
                catch (JsonException ex)
                {
                    Log.Ex("SystemRecoveryJournal.MigrateLegacyParse", ex);
                    _ = JsonFileSafety.QuarantineCorruptFile(_legacyEnergySaverPath, "SystemRecoveryJournal.LegacyEnergySaver");
                    return;
                }
                catch (NotSupportedException ex)
                {
                    Log.Ex("SystemRecoveryJournal.MigrateLegacyParse", ex);
                    _ = JsonFileSafety.QuarantineCorruptFile(_legacyEnergySaverPath, "SystemRecoveryJournal.LegacyEnergySaver");
                    return;
                }

                var (current, loadOk) = LoadSnapshotCore();
                if (!loadOk)
                    return; // Existing journal unreadable right now — preserve legacy file.

                if (legacy is not null && current.EnergySaver is null)
                {
                    bool saved = SaveSnapshotCore(current with
                    {
                        EnergySaver = legacy,
                        UpdatedAtUtc = DateTimeOffset.UtcNow,
                    });
                    if (!saved || !File.Exists(_path))
                    {
                        Log.Write("SystemRecoveryJournal: legacy migration write failed; preserving energy-saver-recovery.json");
                        return;
                    }
                    Log.Write("SystemRecoveryJournal: migrated legacy energy-saver-recovery.json -> system-recovery.json");
                }

                try { File.Delete(_legacyEnergySaverPath); } catch { /* best effort */ }
            }
            catch (Exception ex)
            {
                Log.Ex("SystemRecoveryJournal.MigrateLegacy", ex);
            }
        }
    }

    private (SystemRecoverySnapshot Snapshot, bool LoadSucceeded) LoadSnapshotCore()
    {
        try
        {
            if (!File.Exists(_path))
                return (new SystemRecoverySnapshot(), true);

            string raw = File.ReadAllText(_path);
            if (string.IsNullOrWhiteSpace(raw))
                return (new SystemRecoverySnapshot(), true);

            var parsed = JsonSerializer.Deserialize<SystemRecoverySnapshot>(raw, JsonOpts);
            if (parsed is null)
            {
                JsonFileSafety.QuarantineCorruptFile(_path, "SystemRecoveryJournal");
                _lastSerialized = null;
                return (new SystemRecoverySnapshot(), true);
            }

            _lastSerialized = raw;
            return (NormalizeSnapshot(parsed), true);
        }
        catch (JsonException ex)
        {
            Log.Ex("SystemRecoveryJournal.Load", ex);
            JsonFileSafety.QuarantineCorruptFile(_path, "SystemRecoveryJournal");
            _lastSerialized = null;
            return (new SystemRecoverySnapshot(), true);
        }
        catch (NotSupportedException ex)
        {
            Log.Ex("SystemRecoveryJournal.Load", ex);
            JsonFileSafety.QuarantineCorruptFile(_path, "SystemRecoveryJournal");
            _lastSerialized = null;
            return (new SystemRecoverySnapshot(), true);
        }
        catch (IOException ex)
        {
            Log.Ex("SystemRecoveryJournal.Load.Io", ex);
            return (new SystemRecoverySnapshot(), false);
        }
        catch (UnauthorizedAccessException ex)
        {
            Log.Ex("SystemRecoveryJournal.Load.Access", ex);
            return (new SystemRecoverySnapshot(), false);
        }
        catch (Exception ex)
        {
            Log.Ex("SystemRecoveryJournal.Load", ex);
            return (new SystemRecoverySnapshot(), false);
        }
    }

    private bool SaveSnapshotCore(SystemRecoverySnapshot snapshot)
    {
        try
        {
            var normalized = NormalizeSnapshot(snapshot);
            if (normalized.IsClean)
            {
                _lastSerialized = null;
                if (File.Exists(_path))
                    File.Delete(_path);
                return true;
            }

            string json = JsonSerializer.Serialize(normalized, JsonOpts);
            if (json == _lastSerialized && File.Exists(_path))
                return true;

            _writeText(_path, json);
            _lastSerialized = json;
            return true;
        }
        catch (Exception ex)
        {
            Log.Ex("SystemRecoveryJournal.Save", ex);
            return false;
        }
    }

    private static SystemRecoverySnapshot NormalizeSnapshot(SystemRecoverySnapshot snap)
    {
        OemServiceRecoveryState? oem = null;
        if (snap.OemServices is { } rawOem)
        {
            var types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (rawOem.OriginalStartTypes is not null)
            {
                foreach (var kv in rawOem.OriginalStartTypes)
                    if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                        types[kv.Key.Trim()] = kv.Value.Trim();
            }

            var disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (rawOem.DisabledByUs is not null)
            {
                foreach (string s in rawOem.DisabledByUs)
                    if (!string.IsNullOrWhiteSpace(s))
                        disabled.Add(s.Trim());
            }

            if (types.Count > 0 || disabled.Count > 0)
                oem = new OemServiceRecoveryState { OriginalStartTypes = types, DisabledByUs = disabled };
        }

        return snap with
        {
            Touchpad = snap.Touchpad is { HasActiveMutation: true } tp ? tp : null,
            Touchscreen = snap.Touchscreen is { HasActiveMutation: true } ts ? ts : null,
            SuperCurtains = snap.SuperCurtains is { HasAnyActive: true } sc ? sc : null,
            OemServices = oem,
        };
    }

    private static OemServiceRecoveryState? MergeOemState(
        OemServiceRecoveryState? existing,
        IReadOnlyDictionary<string, string>? cfgStartTypes)
    {
        var types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (existing?.OriginalStartTypes is not null)
        {
            foreach (var kv in existing.OriginalStartTypes)
                types[kv.Key] = kv.Value;
        }
        if (cfgStartTypes is not null)
        {
            foreach (var kv in cfgStartTypes)
                if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                    types[kv.Key.Trim()] = kv.Value.Trim();
        }

        var disabled = new HashSet<string>(
            existing?.DisabledByUs ?? Enumerable.Empty<string>(),
            StringComparer.OrdinalIgnoreCase);

        return (types.Count > 0 || disabled.Count > 0)
            ? new OemServiceRecoveryState { OriginalStartTypes = types, DisabledByUs = disabled }
            : null;
    }

    private static bool SnapshotsSemanticallyEqual(SystemRecoverySnapshot a, SystemRecoverySnapshot b)
    {
        if (a.EnergySaver != b.EnergySaver) return false;
        if (a.AwakeLid != b.AwakeLid) return false;
        if (a.Touchpad != b.Touchpad) return false;
        if (a.Touchscreen != b.Touchscreen) return false;
        if (a.SuperCurtains != b.SuperCurtains) return false;

        var ao = a.OemServices;
        var bo = b.OemServices;
        if (ao is null && bo is null) return true;
        if (ao is null || bo is null) return false;
        if (ao.OriginalStartTypes.Count != bo.OriginalStartTypes.Count) return false;
        if (!ao.DisabledByUs.SetEquals(bo.DisabledByUs)) return false;
        foreach (var kv in ao.OriginalStartTypes)
        {
            if (!bo.OriginalStartTypes.TryGetValue(kv.Key, out string? v) ||
                !string.Equals(kv.Value, v, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        return true;
    }

    private static string ResolveLocalAppData()
    {
        try
        {
            string expanded = SessionUser.Expand("%LOCALAPPDATA%");
            if (!string.IsNullOrWhiteSpace(expanded) && !expanded.Contains('%'))
                return expanded;
        }
        catch { /* ignore */ }
        return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    }
}

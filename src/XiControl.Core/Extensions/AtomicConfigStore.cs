using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using XiControl.Config;
using XiControl.Localization;

namespace XiControl.Extensions;

/// <summary>
/// Crash-safe <see cref="IConfigStore"/> wrapper for <see cref="AppConfig"/> (<c>config.json</c>)
/// without modifying <c>upstream/</c>:
/// <list type="bullet">
/// <item>Writes atomically via <c>.tmp</c> + <see cref="File.Move(string,string,bool)"/> so crashes or power loss never truncate <c>config.json</c>.</item>
/// <item>Quarantines malformed non-empty <c>config.json</c> files to <c>config.corrupt.&lt;timestamp&gt;.json</c> before restoring defaults.</item>
/// <item>Mirrors recovery-critical fields into <see cref="SystemStateRecoveryJournal"/> (<c>%LOCALAPPDATA%\Mi Manager\system-recovery.json</c>) on every save.</item>
/// </list>
/// </summary>
internal sealed class AtomicConfigStore : IConfigStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _dir;
    private readonly SystemStateRecoveryJournal? _recoveryJournal;
    private readonly object _saveLock = new();
    private bool _journalSyncArmed;
    private long _latestConfigSyncSeq;

    public string FilePath => Path.Combine(_dir, "config.json");

    public string? LastQuarantinedFilePath { get; private set; }

    public AtomicConfigStore(string? dir = null, SystemStateRecoveryJournal? recoveryJournal = null, bool deferJournalSync = false)
    {
        _dir = dir ?? AppPaths.DataDir;
        _recoveryJournal = recoveryJournal;
        _journalSyncArmed = !deferJournalSync;
    }

    public void ArmJournalSync(AppConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        AppConfigRecoveryFields? snapshot;
        long syncSeq = 0;
        lock (_saveLock)
        {
            _journalSyncArmed = true;
            if (_recoveryJournal is not null)
            {
                snapshot = AppConfigRecoveryFields.From(cfg);
                syncSeq = _recoveryJournal.AllocateConfigSyncSequence();
                Volatile.Write(ref _latestConfigSyncSeq, syncSeq);
            }
            else
            {
                snapshot = null;
            }
        }

        if (snapshot is not null && syncSeq == Volatile.Read(ref _latestConfigSyncSeq))
        {
            try
            {
                _recoveryJournal!.SyncFromAppConfigSnapshot(snapshot, syncSeq);
            }
            catch (Exception ex)
            {
                Log.Ex("AtomicConfigStore.ArmJournalSync", ex);
            }
        }
    }

    private volatile bool _loadDegraded;

    public bool IsLoadDegraded => _loadDegraded;

    public AppConfig Load()
    {
        AppConfig cfg;
        lock (_saveLock)
        {
            _loadDegraded = false;
            LastQuarantinedFilePath = null;
            try
            {
                if (!File.Exists(FilePath))
                {
                    cfg = Fresh();
                }
                else
                {
                    string raw = File.ReadAllText(FilePath);
                    if (string.IsNullOrWhiteSpace(raw))
                    {
                        cfg = Fresh();
                    }
                    else
                    {
                        var parsed = JsonSerializer.Deserialize<AppConfig>(raw, JsonOpts);
                        if (parsed is null)
                        {
                            LastQuarantinedFilePath = JsonFileSafety.QuarantineCorruptFile(FilePath, "AtomicConfigStore");
                            cfg = Fresh();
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
                Log.Ex("AtomicConfigStore.Load", ex);
                LastQuarantinedFilePath = JsonFileSafety.QuarantineCorruptFile(FilePath, "AtomicConfigStore");
                cfg = Fresh();
            }
            catch (NotSupportedException ex)
            {
                Log.Ex("AtomicConfigStore.Load", ex);
                LastQuarantinedFilePath = JsonFileSafety.QuarantineCorruptFile(FilePath, "AtomicConfigStore");
                cfg = Fresh();
            }
            catch (IOException ex)
            {
                Log.Ex("AtomicConfigStore.Load.Io", ex);
                _loadDegraded = true;
                cfg = Fresh();
            }
            catch (UnauthorizedAccessException ex)
            {
                Log.Ex("AtomicConfigStore.Load.Access", ex);
                _loadDegraded = true;
                cfg = Fresh();
            }
            catch (Exception ex)
            {
                Log.Ex("AtomicConfigStore.Load", ex);
                cfg = Fresh();
            }

            cfg.MigrateKeyActions();
            cfg.Store = this;
        }

        // Never sync freshly loaded defaults into the recovery journal here;
        // startup recovery hydration must run first before ArmJournalSync().
        return cfg;
    }

    public void Save(AppConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        AppConfigRecoveryFields? recoverySnapshot = null;
        long syncSeq = 0;
        lock (_saveLock)
        {
            if (_loadDegraded)
            {
                Log.Write($"AtomicConfigStore.Save: skipped write because existing '{FilePath}' could not be read during Load().");
                return;
            }
            bool wroteConfig = false;
            try
            {
                string json = JsonSerializer.Serialize(cfg, JsonOpts);
                JsonFileSafety.AtomicWriteText(FilePath, json);
                wroteConfig = true;
            }
            catch (Exception ex)
            {
                Log.Ex("AtomicConfigStore.Save", ex);
            }

            if (wroteConfig && _journalSyncArmed && _recoveryJournal is not null)
            {
                recoverySnapshot = AppConfigRecoveryFields.From(cfg);
                syncSeq = _recoveryJournal.AllocateConfigSyncSequence();
                Volatile.Write(ref _latestConfigSyncSeq, syncSeq);
            }
        }

        if (recoverySnapshot is not null && syncSeq == Volatile.Read(ref _latestConfigSyncSeq))
        {
            try
            {
                _recoveryJournal!.SyncFromAppConfigSnapshot(recoverySnapshot, syncSeq);
            }
            catch (Exception ex)
            {
                Log.Ex("AtomicConfigStore.SyncRecoveryOnSave", ex);
            }
        }
    }

    private static AppConfig Fresh() => new()
    {
        Language = Loc.Resolve(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName),
    };
}

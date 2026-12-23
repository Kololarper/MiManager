using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace MiManager.Installer.Core;

public sealed record RecoveryJournalEnergySaver
{
    public Guid SchemeGuid { get; init; }
    public int? OriginalDcThreshold { get; init; }
    public int? OriginalAcThreshold { get; init; }
    public bool ForcedActive { get; init; }
    public bool PendingRestore { get; init; }
}

public sealed record RecoveryJournalAwakeLid
{
    public int OriginalLidAc { get; init; }
    public Guid? SchemeGuid { get; init; }
}

public sealed record RecoveryJournalHidDevice
{
    public string? DeviceId { get; init; }
    public bool PersistOff { get; init; }
    public bool SoftOff { get; init; }
    public bool KeepOff { get; init; }

    [JsonIgnore]
    public bool HasActiveMutation => PersistOff || SoftOff;
}

public sealed record RecoveryJournalSuperCurtains
{
    public bool BottomDeadZoneActive { get; init; }
    public bool EdgeCurtainsActive { get; init; }

    [JsonIgnore]
    public bool HasAnyActive => BottomDeadZoneActive || EdgeCurtainsActive;
}

public sealed record RecoveryJournalOemServices
{
    public Dictionary<string, string> OriginalStartTypes { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> DisabledByUs { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool HasAnyState => OriginalStartTypes.Count > 0 || DisabledByUs.Count > 0;
}

public sealed record RecoveryJournalDocument
{
    public int SchemaVersion { get; init; } = 1;
    public DateTimeOffset UpdatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public RecoveryJournalEnergySaver? EnergySaver { get; init; }
    public RecoveryJournalAwakeLid? AwakeLid { get; init; }
    public RecoveryJournalHidDevice? Touchpad { get; init; }
    public RecoveryJournalHidDevice? Touchscreen { get; init; }
    public RecoveryJournalSuperCurtains? SuperCurtains { get; init; }
    public RecoveryJournalOemServices? OemServices { get; init; }

    [JsonIgnore]
    public bool IsClean =>
        EnergySaver is null &&
        AwakeLid is null &&
        (Touchpad is null || !Touchpad.HasActiveMutation) &&
        (Touchscreen is null || !Touchscreen.HasActiveMutation) &&
        (SuperCurtains is null || !SuperCurtains.HasAnyActive) &&
        (OemServices is null || OemServices.DisabledByUs.Count == 0);
}

public sealed record RecoveryRestoreReport(
    bool AllRestored,
    int RestoredDomains,
    IReadOnlyList<string> Warnings);

public interface ISystemRecoveryOperations
{
    bool RestoreEnergySaver(Guid schemeGuid, int? originalDc, int? originalAc);
    bool RestoreAwakeLid(Guid? schemeGuid, int originalLidAc);
    bool EnableHidDevice(string deviceId);
    bool CleanSuperCurtains(bool cleanBottom, bool cleanEdges);
    bool RestoreOemService(string serviceName, string? originalStartType);
}

public interface IRecoveryJournalRestorer
{
    RecoveryRestoreReport RestoreFromJournal(UserSessionContext user);
}

/// <summary>
/// Independent installer-side reader and restorer for <c>%LOCALAPPDATA%\Mi Manager\system-recovery.json</c>
/// (plus legacy <c>energy-saver-recovery.json</c>). Ensures Factory Reset and Uninstall restore temporary
/// OS and hardware modifications even when MMHP crashed or was forcibly terminated.
/// Any domain whose restoration fails is preserved in the journal for retry.
/// </summary>
public sealed class RecoveryJournalRestorer : IRecoveryJournalRestorer
{
    public const string JournalFileName = "system-recovery.json";
    public const string LegacyEnergySaverFileName = "energy-saver-recovery.json";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly ISystemRecoveryOperations _ops;
    private readonly IInstallerLogger _log;

    public RecoveryJournalRestorer(ISystemRecoveryOperations ops, IInstallerLogger log)
    {
        _ops = ops ?? throw new ArgumentNullException(nameof(ops));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public RecoveryRestoreReport RestoreFromJournal(UserSessionContext user)
    {
        string localDir = Path.Combine(user.LocalAppDataDir, "Mi Manager");
        string journalPath = Path.Combine(localDir, JournalFileName);
        string legacyPath = Path.Combine(localDir, LegacyEnergySaverFileName);
        var warnings = new List<string>();
        int restoredCount = 0;

        RecoveryJournalDocument? doc = null;
        bool hadJournalFile = File.Exists(journalPath);
        bool journalLoadFailed = false;
        if (hadJournalFile)
        {
            if (!TryLoadJson(journalPath, out doc, warnings))
            {
                journalLoadFailed = true;
                doc = null;
            }
        }

        RecoveryJournalEnergySaver? legacyEs = null;
        bool hadLegacyFile = File.Exists(legacyPath);
        if (hadLegacyFile && !TryLoadJson(legacyPath, out legacyEs, warnings))
        {
            // Keep warning and continue restoring system-recovery.json if present.
            legacyEs = null;
        }

        if (journalLoadFailed && legacyEs is null)
            return new RecoveryRestoreReport(false, 0, warnings);

        doc ??= new RecoveryJournalDocument();
        bool legacyUsed = false;
        if (doc.EnergySaver is null && legacyEs is not null)
        {
            doc = doc with { EnergySaver = legacyEs };
            legacyUsed = true;
        }

        if (doc.IsClean)
        {
            if (hadJournalFile)
                TryDeleteFile(journalPath);
            if (hadLegacyFile && !warnings.Any(w => w.Contains(LegacyEnergySaverFileName, StringComparison.OrdinalIgnoreCase)))
                TryDeleteFile(legacyPath);
            return new RecoveryRestoreReport(warnings.Count == 0, 0, warnings);
        }

        var remaining = doc;

        // 1. Energy Saver thresholds
        if (doc.EnergySaver is { } es)
        {
            bool ok = SafeRun(() => _ops.RestoreEnergySaver(es.SchemeGuid, es.OriginalDcThreshold, es.OriginalAcThreshold), "Energy Saver thresholds", warnings);
            if (ok)
            {
                remaining = remaining with { EnergySaver = null };
                restoredCount++;
                _log.Info("RecoveryJournalRestorer: restored original Windows Energy Saver thresholds.");
                if (legacyUsed)
                    TryDeleteFile(legacyPath);
            }
            else
            {
                warnings.Add("Could not restore Windows Energy Saver thresholds; recovery data was preserved.");
            }
        }

        // 2. AwakeMode AC lid-close action
        if (doc.AwakeLid is { } lid)
        {
            bool ok = SafeRun(() => _ops.RestoreAwakeLid(lid.SchemeGuid, lid.OriginalLidAc), "lid-close action", warnings);
            if (ok)
            {
                remaining = remaining with { AwakeLid = null };
                restoredCount++;
                _log.Info($"RecoveryJournalRestorer: restored original lid-close action ({lid.OriginalLidAc}).");
            }
            else
            {
                warnings.Add("Could not restore original lid-close action; recovery data was preserved.");
            }
        }

        // 3. Touchpad devnode
        if (doc.Touchpad is { HasActiveMutation: true } tp)
        {
            if (string.IsNullOrWhiteSpace(tp.DeviceId))
            {
                warnings.Add("Touchpad recovery entry has no DeviceId; recovery data was preserved.");
            }
            else if (SafeRun(() => _ops.EnableHidDevice(tp.DeviceId!), "touchpad device", warnings))
            {
                remaining = remaining with { Touchpad = null };
                restoredCount++;
                _log.Info($"RecoveryJournalRestorer: re-enabled touchpad device '{tp.DeviceId}'.");
            }
            else
            {
                warnings.Add("Could not re-enable touchpad device; recovery data was preserved.");
            }
        }

        // 4. Touchscreen devnode
        if (doc.Touchscreen is { HasActiveMutation: true } ts)
        {
            if (string.IsNullOrWhiteSpace(ts.DeviceId))
            {
                warnings.Add("Touchscreen recovery entry has no DeviceId; recovery data was preserved.");
            }
            else if (SafeRun(() => _ops.EnableHidDevice(ts.DeviceId!), "touchscreen device", warnings))
            {
                remaining = remaining with { Touchscreen = null };
                restoredCount++;
                _log.Info($"RecoveryJournalRestorer: re-enabled touchscreen device '{ts.DeviceId}'.");
            }
            else
            {
                warnings.Add("Could not re-enable touchscreen device; recovery data was preserved.");
            }
        }

        // 5. Precision Touchpad SuperCurtain* HKLM keys
        if (doc.SuperCurtains is { HasAnyActive: true } sc)
        {
            bool ok = SafeRun(() => _ops.CleanSuperCurtains(sc.BottomDeadZoneActive, sc.EdgeCurtainsActive), "SuperCurtain registry keys", warnings);
            if (ok)
            {
                remaining = remaining with { SuperCurtains = null };
                restoredCount++;
                _log.Info("RecoveryJournalRestorer: cleaned Precision Touchpad SuperCurtain registry keys.");
            }
            else
            {
                warnings.Add("Could not clean Precision Touchpad SuperCurtain registry keys; recovery data was preserved.");
            }
        }

        // 6. Xiaomi OEM services disabled by Mi Manager
        if (doc.OemServices is { DisabledByUs.Count: > 0 } oem)
        {
            var stillDisabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string svc in oem.DisabledByUs)
            {
                string? origStart = oem.OriginalStartTypes.TryGetValue(svc, out string? v) ? v : null;
                if (SafeRun(() => _ops.RestoreOemService(svc, origStart), $"OEM service '{svc}'", warnings))
                {
                    restoredCount++;
                    _log.Info($"RecoveryJournalRestorer: restored OEM service '{svc}' (startType={origStart ?? "demand"}).");
                }
                else
                {
                    stillDisabled.Add(svc);
                    warnings.Add($"Could not restore OEM service '{svc}'; recovery data was preserved.");
                }
            }

            remaining = remaining with
            {
                OemServices = stillDisabled.Count > 0
                    ? new RecoveryJournalOemServices
                    {
                        OriginalStartTypes = new Dictionary<string, string>(oem.OriginalStartTypes, StringComparer.OrdinalIgnoreCase),
                        DisabledByUs = stillDisabled
                    }
                    : null
            };
        }

        bool allRestored = remaining.IsClean && !journalLoadFailed;
        if (allRestored)
        {
            if (File.Exists(journalPath))
                TryDeleteFile(journalPath);
            if (legacyUsed && File.Exists(legacyPath))
                TryDeleteFile(legacyPath);
        }
        else if (!journalLoadFailed)
        {
            TryWriteRemainingJournal(journalPath, remaining, warnings);
        }
        else if (legacyUsed && remaining.EnergySaver is null && File.Exists(legacyPath))
        {
            TryDeleteFile(legacyPath);
        }

        return new RecoveryRestoreReport(allRestored, restoredCount, warnings);
    }

    private bool SafeRun(Func<bool> action, string domainLabel, List<string> warnings)
    {
        try
        {
            return action();
        }
        catch (Exception ex)
        {
            _log.Warn($"RecoveryJournalRestorer: failed restoring {domainLabel}: {ex.Message}");
            warnings.Add($"Failed restoring {domainLabel}: {ex.Message}");
            return false;
        }
    }

    private bool TryLoadJson<T>(string path, out T? result, List<string> warnings) where T : class
    {
        result = null;
        try
        {
            string raw = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(raw))
                return true;

            result = JsonSerializer.Deserialize<T>(raw, JsonOpts);
            if (result is null)
            {
                string msg = $"Recovery journal '{path}' deserialized to null and was preserved for inspection.";
                _log.Warn(msg);
                warnings.Add(msg);
                return false;
            }
            return true;
        }
        catch (JsonException ex)
        {
            string msg = $"Recovery journal '{path}' is corrupt and was preserved for inspection: {ex.Message}";
            _log.Warn(msg);
            warnings.Add(msg);
            return false;
        }
        catch (Exception ex)
        {
            string msg = $"Could not read recovery journal '{path}': {ex.Message}";
            _log.Warn(msg);
            warnings.Add(msg);
            return false;
        }
    }

    private void TryWriteRemainingJournal(string path, RecoveryJournalDocument remaining, List<string> warnings)
    {
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            string tmp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            string json = JsonSerializer.Serialize(remaining with { UpdatedAtUtc = DateTimeOffset.UtcNow }, JsonOpts);
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                using (var writer = new StreamWriter(fs, new System.Text.UTF8Encoding(false)))
                {
                    writer.Write(json);
                    writer.Flush();
                    fs.Flush(flushToDisk: true);
                }
                File.Move(tmp, path, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
                throw;
            }
        }
        catch (Exception ex)
        {
            string msg = $"Could not persist remaining recovery journal entries to '{path}': {ex.Message}";
            _log.Warn(msg);
            warnings.Add(msg);
        }
    }

    private void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { _log.Warn($"Could not delete '{path}': {ex.Message}"); }
    }
}

public sealed class WindowsSystemRecoveryOperations : ISystemRecoveryOperations
{
    private const string PrecisionTouchpadRegKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\PrecisionTouchPad";

    private static Guid SubEnergySaver = new("DE830923-A562-41AF-A086-E3A2C6BAD2DA");
    private static Guid SettingEsBattThreshold = new("E69653CA-CF7F-4F05-AA73-CB833FA90AD4");
    private static Guid SubButtons = new("4f971e89-eebd-4455-a8de-9e59040e7347");
    private static Guid LidAction = new("5ca83367-6e45-459f-a27b-476b1d01c936");

    private readonly IInstallerLogger _log;

    public WindowsSystemRecoveryOperations(IInstallerLogger log) => _log = log;

    public bool RestoreEnergySaver(Guid schemeGuid, int? originalDc, int? originalAc)
    {
        if (originalDc is null && originalAc is null)
            return true;

        Guid scheme = schemeGuid != Guid.Empty ? schemeGuid : GetActiveSchemeGuid();
        if (scheme == Guid.Empty)
            return false;

        bool wroteAny = false;
        bool ok = true;
        if (originalDc is int dc and >= 0 and <= 100)
        {
            uint rc = PowerWriteDCValueIndex(nint.Zero, ref scheme, ref SubEnergySaver, ref SettingEsBattThreshold, (uint)dc);
            if (rc == 0) wroteAny = true;
            else ok = false;
        }
        if (originalAc is int ac and >= 0 and <= 100)
        {
            uint rc = PowerWriteACValueIndex(nint.Zero, ref scheme, ref SubEnergySaver, ref SettingEsBattThreshold, (uint)ac);
            if (rc == 0) wroteAny = true;
            else ok = false;
        }
        if (wroteAny)
            _ = PowerSetActiveScheme(nint.Zero, ref scheme);
        return ok;
    }

    public bool RestoreAwakeLid(Guid? schemeGuid, int originalLidAc)
    {
        Guid scheme = schemeGuid is { } g && g != Guid.Empty ? g : GetActiveSchemeGuid();
        if (scheme == Guid.Empty)
            return false;

        uint rc = PowerWriteACValueIndex(nint.Zero, ref scheme, ref SubButtons, ref LidAction, (uint)originalLidAc);
        if (rc != 0) return false;
        _ = PowerSetActiveScheme(nint.Zero, ref scheme);
        return true;
    }

    public bool EnableHidDevice(string deviceId)
    {
        string pnputil = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "pnputil.exe");
        int rc = RunHidden(pnputil, $"/enable-device \"{deviceId}\"");
        return rc == 0;
    }

    public bool CleanSuperCurtains(bool cleanBottom, bool cleanEdges)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(PrecisionTouchpadRegKey, writable: true);
            if (key is null)
            {
                using var readOnly = Registry.LocalMachine.OpenSubKey(PrecisionTouchpadRegKey, writable: false);
                return readOnly is null; // Missing key means nothing orphaned.
            }

            if (cleanBottom)
                key.DeleteValue("SuperCurtainBottom", throwOnMissingValue: false);
            if (cleanEdges)
            {
                key.DeleteValue("SuperCurtainLeft", throwOnMissingValue: false);
                key.DeleteValue("SuperCurtainRight", throwOnMissingValue: false);
            }
            return true;
        }
        catch (Exception ex)
        {
            _log.Warn($"CleanSuperCurtains failed: {ex.Message}");
            return false;
        }
    }

    public bool RestoreOemService(string serviceName, string? originalStartType)
    {
        string sc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "sc.exe");
        string scStart = (originalStartType ?? "").Trim().ToLowerInvariant() switch
        {
            "auto" or "automatic" => "auto",
            "delayedauto" or "delayed-auto" => "delayed-auto",
            _ => "demand"
        };

        int cfgRc = RunHidden(sc, $"config \"{serviceName}\" start= {scStart}");
        if (cfgRc != 0) return false;

        if (scStart is "auto" or "delayed-auto")
            _ = RunHidden(sc, $"start \"{serviceName}\"");
        return true;
    }

    private static Guid GetActiveSchemeGuid()
    {
        if (PowerGetActiveScheme(nint.Zero, out nint ptr) != 0 || ptr == nint.Zero)
            return Guid.Empty;
        try { return Marshal.PtrToStructure<Guid>(ptr); }
        finally { _ = LocalFree(ptr); }
    }

    private static int RunHidden(string exe, string args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var p = Process.Start(psi);
            if (p is null) return -1;
            _ = p.StandardOutput.ReadToEnd();
            _ = p.StandardError.ReadToEnd();
            p.WaitForExit(10000);
            return p.HasExited ? p.ExitCode : -1;
        }
        catch
        {
            return -1;
        }
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(nint userRootPowerKey, out nint activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteDCValueIndex(
        nint rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, uint dcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(
        nint rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(nint userRootPowerKey, ref Guid schemeGuid);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint hMem);
}

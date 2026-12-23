using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using XiControl.Config;
using XiControl.SystemIntegration;
using XiControl.Ui;
using XiControl.Wmi;

namespace XiControl.Extensions;

public sealed record EnergySaverRecoveryState
{
    public Guid SchemeGuid { get; init; }
    public int? OriginalDcThreshold { get; init; }
    public int? OriginalAcThreshold { get; init; }
    public bool ForcedActive { get; init; }
    public bool PendingRestore { get; init; }
}

internal interface IEnergySaverRecoveryStore
{
    EnergySaverRecoveryState? Load();
    void Save(EnergySaverRecoveryState state);
    void Clear();
}

/// <summary>
/// Persists original Windows power-scheme Energy Saver thresholds under <c>%LOCALAPPDATA%\Mi Manager</c>
/// (separate from <c>%APPDATA%\Mi Manager\extensions.json</c> so Factory Reset or crashes never lose them).
/// </summary>
internal sealed class FileEnergySaverRecoveryStore : IEnergySaverRecoveryStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _path;
    private readonly object _gate = new();

    public FileEnergySaverRecoveryStore(string? path = null)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            _path = path;
        }
        else
        {
            string local = ResolveLocalAppData();
            _path = Path.Combine(local, "Mi Manager", "energy-saver-recovery.json");
        }
    }

    public EnergySaverRecoveryState? Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path)) return null;
                return JsonSerializer.Deserialize<EnergySaverRecoveryState>(File.ReadAllText(_path), JsonOpts);
            }
            catch (Exception ex)
            {
                Log.Ex("EnergySaverRecoveryStore.Load", ex);
                return null;
            }
        }
    }

    public void Save(EnergySaverRecoveryState state)
    {
        lock (_gate)
        {
            try
            {
                string? dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                string tmp = _path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(state, JsonOpts));
                File.Move(tmp, _path, overwrite: true);
            }
            catch (Exception ex)
            {
                Log.Ex("EnergySaverRecoveryStore.Save", ex);
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(_path)) File.Delete(_path);
            }
            catch (Exception ex)
            {
                Log.Ex("EnergySaverRecoveryStore.Clear", ex);
            }
        }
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

internal readonly record struct EnergySaverOsWriteRequest(
    bool Enable,
    bool SuppressOsCallback,
    bool SyncEcoToActual);

/// <summary>
/// Bidirectional synchronizer between Windows 11 Energy Saver (<c>GUID_ENERGY_SAVER_STATUS</c> /
/// <c>GUID_POWER_SAVING_STATUS</c> / <c>ESBATTTHRESHOLD</c>) and Mi Manager's <see cref="PerfMode.Eco"/> mode.
/// Uses native OS power callbacks, coalesced single-writer async transitions, and persistent threshold
/// recovery safe across crashes, Factory Reset, and clean shutdown.
/// </summary>
internal sealed class EnergySaverSync : IDisposable
{
    private const uint DEVICE_NOTIFY_CALLBACK = 2;
    private const uint PBT_POWERSETTINGCHANGE = 0x8013;
    private const long SuppressWindowMs = 1800;
    private const int FallbackPollIntervalMs = 3000;

    internal static readonly Guid GuidEnergySaverStatus = new("550E8400-E29B-41D4-A716-446655440000");
    internal static readonly Guid GuidPowerSavingStatus = new("E00958C0-C213-4ACE-AC77-FECCED2EEEA5");
    private static Guid SubEnergySaver = new("DE830923-A562-41AF-A086-E3A2C6BAD2DA");
    private static Guid SettingEsBattThreshold = new("E69653CA-CF7F-4F05-AA73-CB833FA90AD4");

    private readonly ForkConfig _forkCfg;
    private readonly Func<bool> _isEcoSyncEnabled;
    private readonly Action<PerfMode> _setMode;
    private readonly IMifsClient _mifs;
    private readonly IPowerEvents _power;
    private readonly IEnergySaverRecoveryStore _recovery;

    private readonly Func<bool> _readOsSaver;
    private readonly Func<bool, CancellationToken, Task>? _customWriteOsSaverAsync;
    private readonly Func<bool> _isThreshold100;
    private readonly Action<Action> _postUi;
    private readonly Action<Action> _runBg;
    private readonly Func<long> _nowTick;
    private readonly Func<int, CancellationToken, Task> _delayAsync;
    private readonly int _resumeSettleMs;

    private readonly object _lock = new();
    private readonly object _writeGate = new();
    private readonly CancellationTokenSource _disposeCts = new();

    private EnergySaverOsWriteRequest? _pendingWrite;
    private bool _writeWorkerActive;
    private bool _pendingReconcile;
    private bool _reconcileActive;

    private DeviceNotifyCallback? _callbackDelegate;
    private nint _subscribePtr;
    private nint _regHandleEnergySaver;
    private nint _regHandlePowerSaving;
    private Timer? _fallbackPollTimer;

    private volatile int _energySaverStatus2 = -1; // -1=unseen, 0=Off, 1=Standard, 2=HighSavings
    private volatile int _legacyPowerSaving = -1;  // -1=unseen, 0=Off, 1=On
    private volatile bool _initializingCallbacks;

    private long _suppressOsUntilTick;
    private long _suppressModeUntilTick;
    private volatile bool _lastOsState;
    private volatile bool _disposed;

    public event Action<bool>? EnergySaverChanged;

    public bool IsEnergySaverOn => _readOsSaver();
    public bool CachedEnergySaverOn => _lastOsState;

    public EnergySaverSync(
        ForkConfig forkCfg,
        AppController controller,
        IMifsClient mifs,
        IPowerEvents power,
        IEnergySaverRecoveryStore? recoveryStore = null,
        Func<bool>? isEcoSyncEnabled = null)
        : this(forkCfg, controller.SetMode, mifs, power, null, null, null, null, null, null, 400, recoveryStore, null, isEcoSyncEnabled)
    {
    }

    internal EnergySaverSync(
        ForkConfig forkCfg,
        Action<PerfMode> setMode,
        IMifsClient mifs,
        IPowerEvents power,
        Func<bool>? readOsSaver = null,
        Action<bool>? writeOsSaver = null,
        Func<bool>? isThreshold100 = null,
        Action<Action>? postUi = null,
        Action<Action>? runBg = null,
        Func<long>? nowTick = null,
        int resumeSettleMs = 400,
        IEnergySaverRecoveryStore? recoveryStore = null,
        Func<int, CancellationToken, Task>? delayAsync = null,
        Func<bool>? isEcoSyncEnabled = null)
    {
        _forkCfg = forkCfg;
        _isEcoSyncEnabled = isEcoSyncEnabled ?? (() => _forkCfg.EnergySaverEcoSync);
        _setMode = setMode;
        _mifs = mifs;
        _power = power;
        _recovery = recoveryStore ?? new FileEnergySaverRecoveryStore();

        _readOsSaver = readOsSaver ?? ReadLiveOsSaver;
        if (writeOsSaver is not null)
            _customWriteOsSaverAsync = (enable, _) => { writeOsSaver(enable); return Task.CompletedTask; };
        _isThreshold100 = isThreshold100 ?? IsThresholdForcedTo100;
        _postUi = postUi ?? UiDispatcher.Post;
        _runBg = runBg ?? (work => _ = Task.Run(work));
        _nowTick = nowTick ?? (() => Environment.TickCount64);
        _resumeSettleMs = Math.Max(0, resumeSettleMs);
        _delayAsync = delayAsync ?? ((ms, ct) => ms <= 0 ? Task.CompletedTask : Task.Delay(ms, ct));

        _lastOsState = _readOsSaver();
        _power.PowerModeChanged += OnPowerModeChanged;
    }

    public void Start()
    {
        try
        {
            _callbackDelegate = OnDeviceNotify;
            var sub = new DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS
            {
                Callback = Marshal.GetFunctionPointerForDelegate(_callbackDelegate),
                Context = 0,
            };
            _subscribePtr = Marshal.AllocHGlobal(Marshal.SizeOf<DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS>());
            Marshal.StructureToPtr(sub, _subscribePtr, false);

            Guid gEs = GuidEnergySaverStatus;
            Guid gPs = GuidPowerSavingStatus;

            _initializingCallbacks = true;
            uint rcEs = PowerSettingRegisterNotification(ref gEs, DEVICE_NOTIFY_CALLBACK, _subscribePtr, out _regHandleEnergySaver);
            uint rcPs = PowerSettingRegisterNotification(ref gPs, DEVICE_NOTIFY_CALLBACK, _subscribePtr, out _regHandlePowerSaving);
            _initializingCallbacks = false;

            if (rcEs != 0)
                Log.Write($"EnergySaverSync: GUID_ENERGY_SAVER_STATUS registration failed rc=0x{rcEs:X}");
            if (rcPs != 0)
                Log.Write($"EnergySaverSync: GUID_POWER_SAVING_STATUS registration failed rc=0x{rcPs:X}");

            _lastOsState = _readOsSaver();

            if (rcEs != 0)
                _fallbackPollTimer = new Timer(_ => PollOsEnergySaver(), null, FallbackPollIntervalMs, FallbackPollIntervalMs);

            ReconcileOrRecoverAsync();
        }
        catch (Exception ex)
        {
            _initializingCallbacks = false;
            Log.Ex("EnergySaverSync.Start", ex);
        }
    }

    /// <summary>Called when the user toggles the Energy Saver ↔ Eco sync setting in Mi Manager Settings.</summary>
    public void OnSyncSettingChanged(bool enabled)
    {
        if (_disposed) return;
        if (!enabled)
        {
            var rec = _recovery.Load();
            if (rec is { ForcedActive: true } || rec is { PendingRestore: true })
                RecoverThresholdsAsync();
            return;
        }
        ReconcileOrRecoverAsync();
    }

    private void RecoverThresholdsAsync()
    {
        EnqueueWrite(new EnergySaverOsWriteRequest(Enable: false, SuppressOsCallback: true, SyncEcoToActual: false));
    }

    internal void RecoverIfNeededOnStartup()
    {
        _forkCfg.MigrateLegacyEnergySaverThresholds(_recovery, TryGetActiveSchemeGuid, saveIfMigrated: true);

        var rec = _recovery.Load();
        _pendingRestoreCached = rec is { PendingRestore: true };
        if (rec is null || (!rec.ForcedActive && !rec.PendingRestore))
            return;

        if (!_isEcoSyncEnabled() || SafeGetMode() != PerfMode.Eco)
        {
            Log.Write("EnergySaverSync: detected unrecovered forced thresholds from prior session — restoring");
            EnqueueWrite(new EnergySaverOsWriteRequest(Enable: false, SuppressOsCallback: true, SyncEcoToActual: false));
        }
    }

    private Guid? TryGetActiveSchemeGuid()
    {
        try
        {
            if (PowerGetActiveScheme(nint.Zero, out nint pScheme) != 0 || pScheme == nint.Zero)
                return null;
            try
            {
                return Marshal.PtrToStructure<Guid>(pScheme);
            }
            finally
            {
                _ = LocalFree(pScheme);
            }
        }
        catch
        {
            return null;
        }
    }

    private void ReconcileOrRecoverAsync()
    {
        lock (_writeGate)
        {
            if (_disposed) return;
            _pendingReconcile = true;
            if (_reconcileActive) return;
            _reconcileActive = true;
        }

        _runBg(() =>
        {
            try
            {
                while (!_disposed)
                {
                    lock (_writeGate)
                    {
                        if (!_pendingReconcile || _disposed)
                        {
                            _reconcileActive = false;
                            return;
                        }
                        _pendingReconcile = false;
                    }

                    RecoverIfNeededOnStartup();

                    if (!_isEcoSyncEnabled())
                        continue;

                    bool osOn = _readOsSaver();
                    var curMode = SafeGetMode();
                    if (osOn && curMode != PerfMode.Eco)
                    {
                        ApplyEcoFromOs(true);
                    }
                    else if (!osOn && curMode == PerfMode.Eco)
                    {
                        EnqueueWrite(new EnergySaverOsWriteRequest(Enable: true, SuppressOsCallback: true, SyncEcoToActual: false));
                    }
                }
            }
            catch (Exception ex) { Log.Ex("EnergySaverSync.Reconcile", ex); }
            finally
            {
                lock (_writeGate) { _reconcileActive = false; }
            }
        });
    }

    /// <summary>Explicitly toggles Windows Energy Saver (e.g. from Quick Settings or Home) and syncs Eco if enabled.</summary>
    public void SetEnergySaver(bool on)
    {
        if (_disposed) return;
        EnqueueWrite(new EnergySaverOsWriteRequest(Enable: on, SuppressOsCallback: true, SyncEcoToActual: _isEcoSyncEnabled()));
    }

    /// <summary>Called whenever Mi Manager observes a firmware or UI performance mode transition.</summary>
    public void OnPerfModeChanged(PerfMode mode)
    {
        if (_disposed || !_isEcoSyncEnabled()) return;
        if (_nowTick() < Interlocked.Read(ref _suppressModeUntilTick)) return;

        bool wantSaver = mode == PerfMode.Eco;
        EnqueueWrite(new EnergySaverOsWriteRequest(Enable: wantSaver, SuppressOsCallback: true, SyncEcoToActual: false));
    }

    private void EnqueueWrite(EnergySaverOsWriteRequest request)
    {
        lock (_writeGate)
        {
            if (_disposed) return;
            _pendingWrite = request;
            if (_writeWorkerActive) return;
            _writeWorkerActive = true;
        }

        _runBg(() => _ = ProcessWriteQueueAsync());
    }

    private async Task ProcessWriteQueueAsync()
    {
        try
        {
            while (!_disposed)
            {
                EnergySaverOsWriteRequest req;
                lock (_writeGate)
                {
                    if (_disposed || _pendingWrite is not { } next)
                    {
                        _writeWorkerActive = false;
                        return;
                    }
                    _pendingWrite = null;
                    req = next;
                }

                await ExecuteWriteRequestAsync(req, _disposeCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_disposed) { /* normal shutdown */ }
        catch (Exception ex) { Log.Ex("EnergySaverSync.WriteQueue", ex); }
        finally
        {
            bool disposeCts;
            lock (_writeGate)
            {
                _writeWorkerActive = false;
                disposeCts = _disposeCtsPendingDispose;
                _disposeCtsPendingDispose = false;
            }
            if (disposeCts)
                try { _disposeCts.Dispose(); } catch { /* ignore */ }
        }
    }

    private async Task ExecuteWriteRequestAsync(EnergySaverOsWriteRequest req, CancellationToken ct)
    {
        if (_disposed || ct.IsCancellationRequested) return;

        bool suppress = req.SuppressOsCallback;
        bool needWrite;
        if (_customWriteOsSaverAsync is not null)
        {
            bool cur = _readOsSaver();
            bool forced = _isThreshold100();
            needWrite = req.Enable ? (!cur || !forced) : (cur || forced);
        }
        else
        {
            needWrite = req.Enable
                ? (!_readOsSaver() || !_isThreshold100())
                : (_readOsSaver() || _isThreshold100() || _recovery.Load() is { PendingRestore: true } or { ForcedActive: true });
        }

        bool actual;
        bool stateChanged;
        if (needWrite)
        {
            if (suppress)
                Interlocked.Exchange(ref _suppressOsUntilTick, _nowTick() + SuppressWindowMs);

            if (_customWriteOsSaverAsync is not null)
                await _customWriteOsSaverAsync(req.Enable, ct).ConfigureAwait(false);
            else
                await SetWindowsEnergySaverInternalAsync(req.Enable, ct).ConfigureAwait(false);

            actual = _readOsSaver();
            lock (_lock)
            {
                stateChanged = actual != _lastOsState;
                _lastOsState = actual;
            }
        }
        else
        {
            actual = _readOsSaver();
            lock (_lock)
            {
                stateChanged = actual != _lastOsState;
                _lastOsState = actual;
            }
        }

        if (req.SyncEcoToActual && _isEcoSyncEnabled())
            ApplyEcoFromOs(actual);

        if (stateChanged || needWrite)
            EnergySaverChanged?.Invoke(actual);
    }

    /// <summary>
    /// Restores any Windows power-scheme threshold previously modified by Mi Manager during shutdown or
    /// session ending so exiting cleanly never leaves Energy Saver forced at 100%.
    /// </summary>
    private volatile bool _pendingRestoreCached;
    private volatile bool _shuttingDown;
    private bool _disposeCtsPendingDispose;

    private void SaveRecovery(EnergySaverRecoveryState state)
    {
        _pendingRestoreCached = state.PendingRestore;
        _recovery.Save(state);
    }

    private void ClearRecovery()
    {
        _pendingRestoreCached = false;
        _recovery.Clear();
    }

    public void RestoreOnShutdown()
    {
        _shuttingDown = true;
        lock (_writeGate)
        {
            _pendingWrite = null;
        }
        try { _disposeCts.Cancel(); } catch (ObjectDisposedException) { }

        // Wait briefly for any in-flight write worker to exit so it cannot re-apply 100% after restore.
        var deadline = Environment.TickCount64 + 1500;
        while (Environment.TickCount64 < deadline)
        {
            lock (_writeGate)
            {
                if (!_writeWorkerActive) break;
            }
            Thread.Sleep(15);
        }

        if (_customWriteOsSaverAsync is not null) return;
        var rec = _recovery.Load();
        if (rec is null || !rec.ForcedActive) return;

        if (PowerGetActiveScheme(nint.Zero, out nint pScheme) != 0 || pScheme == 0)
            return;

        try
        {
            Guid scheme = Marshal.PtrToStructure<Guid>(pScheme);
            if (scheme != rec.SchemeGuid) return;

            bool online = PowerLine.IsOnline();
            int? battPct = PowerStatus.Read().BatteryPercent;
            RestoreThresholdsForScheme(scheme, rec, online, battPct, waitBeforeApply: false);
        }
        catch (Exception ex)
        {
            Log.Ex("EnergySaverSync.RestoreOnShutdown", ex);
        }
        finally
        {
            _ = LocalFree(pScheme);
        }
    }

    internal void SimulateOsEnergySaverChange(bool osOn) => HandleOsEnergySaverNotification(osOn);

    internal void SimulateGuidNotify(Guid guid, int status)
    {
        bool isOn;
        if (guid == GuidEnergySaverStatus)
        {
            _energySaverStatus2 = status;
            isOn = status != 0;
        }
        else if (guid == GuidPowerSavingStatus)
        {
            _legacyPowerSaving = status;
            if (_energySaverStatus2 >= 0) return;
            isOn = status != 0;
        }
        else
        {
            return;
        }

        HandleOsEnergySaverNotification(isOn);
    }

    private void PollOsEnergySaver()
    {
        if (_disposed) return;
        try
        {
            bool current = _readOsSaver();
            bool changed;
            lock (_lock) { changed = current != _lastOsState; }
            if (changed)
                HandleOsEnergySaverNotification(current);
        }
        catch (Exception ex)
        {
            Log.Ex("EnergySaverSync.Poll", ex);
        }
    }

    private uint OnDeviceNotify(nint context, uint type, nint setting)
    {
        if (type == PBT_POWERSETTINGCHANGE && setting != 0)
        {
            try
            {
                Guid guid = Marshal.PtrToStructure<Guid>(setting);
                int status = Marshal.ReadInt32(setting, 20);
                bool isOn;

                if (guid == GuidEnergySaverStatus)
                {
                    _energySaverStatus2 = status;
                    isOn = status != 0;
                }
                else if (guid == GuidPowerSavingStatus)
                {
                    _legacyPowerSaving = status;
                    if (_energySaverStatus2 >= 0)
                        return 0;
                    isOn = status != 0;
                }
                else
                {
                    return 0;
                }

                if (_initializingCallbacks)
                {
                    _lastOsState = isOn;
                    return 0;
                }

                HandleOsEnergySaverNotification(isOn);
            }
            catch (Exception ex) { Log.Ex("EnergySaverSync.Notify", ex); }
        }
        return 0;
    }

    private void OnPowerModeChanged(PowerModes mode)
    {
        if (_disposed || _shuttingDown) return;

        if (mode == PowerModes.Resume)
        {
            CancellationToken token;
            try { token = _disposeCts.Token; }
            catch (ObjectDisposedException) { return; }
            _runBg(() => _ = HandleResumeAsync(token));
            return;
        }

        if (mode != PowerModes.StatusChange) return;

        // Use cached flag to avoid synchronous disk I/O on the UI/message-pump thread.
        if (_pendingRestoreCached && _customWriteOsSaverAsync is null)
            EnqueueWrite(new EnergySaverOsWriteRequest(Enable: false, SuppressOsCallback: true, SyncEcoToActual: false));

        bool cur = _readOsSaver();
        bool diff;
        lock (_lock) { diff = cur != _lastOsState; }
        if (diff)
            HandleOsEnergySaverNotification(cur);
    }

    private async Task HandleResumeAsync(CancellationToken ct)
    {
        try
        {
            if (_resumeSettleMs > 0)
                await _delayAsync(_resumeSettleMs, ct).ConfigureAwait(false);
            if (_disposed || ct.IsCancellationRequested) return;

            bool current = _readOsSaver();
            bool changed;
            lock (_lock) { changed = current != _lastOsState; }
            if (changed)
                HandleOsEnergySaverNotification(current);
            else if (_isEcoSyncEnabled())
                ReconcileOrRecoverAsync();
        }
        catch (OperationCanceledException) when (_disposed) { /* normal shutdown */ }
        catch (Exception ex) { Log.Ex("EnergySaverSync.Resume", ex); }
    }

    private void HandleOsEnergySaverNotification(bool osOn)
    {
        lock (_lock)
        {
            if (_disposed) return;
            if (osOn == _lastOsState) return;
            _lastOsState = osOn;
        }

        EnergySaverChanged?.Invoke(osOn);

        if (_disposed || !_isEcoSyncEnabled()) return;
        if (_nowTick() < Interlocked.Read(ref _suppressOsUntilTick)) return;

        // Marshal firmware check onto background runner if invoked from OS callback thread
        _runBg(() =>
        {
            try
            {
                if (_disposed || !_isEcoSyncEnabled()) return;
                ApplyEcoFromOs(osOn);
            }
            catch (Exception ex) { Log.Ex("EnergySaverSync.NotifySync", ex); }
        });
    }

    private void ApplyEcoFromOs(bool osOn)
    {
        if (_disposed || !_isEcoSyncEnabled()) return;

        // Read MIFS mode OFF the UI thread first so _postUi only applies the controller transition
        var cur = SafeGetMode();
        PerfMode? desired = osOn
            ? (cur != PerfMode.Eco ? PerfMode.Eco : null)
            : (cur == PerfMode.Eco ? PerfMode.Auto : null);

        if (desired is not PerfMode nextMode)
            return;

        Interlocked.Exchange(ref _suppressModeUntilTick, _nowTick() + SuppressWindowMs);
        _postUi(() =>
        {
            if (_disposed || !_isEcoSyncEnabled()) return;
            _setMode(nextMode);
            Log.Write(osOn
                ? "EnergySaverSync: Windows Energy Saver ON → Eco"
                : "EnergySaverSync: Windows Energy Saver OFF → Auto");
        });
    }

    private PerfMode? SafeGetMode()
    {
        try { return _mifs.GetPerfMode(); }
        catch { return null; }
    }

    private bool ReadLiveOsSaver()
    {
        int es2 = _energySaverStatus2;
        if (es2 >= 0)
            return es2 != 0;
        int legacy = _legacyPowerSaving;
        if (legacy >= 0)
            return legacy != 0 || ReadSystemEnergySaver();
        return ReadSystemEnergySaver();
    }

    public static bool ReadSystemEnergySaver()
    {
        try
        {
            if (GetSystemPowerStatus(out var sps))
                return (sps.SystemStatusFlag & 1) != 0;
        }
        catch { /* ignore */ }
        return false;
    }

    private static bool IsThresholdForcedTo100()
    {
        if (PowerGetActiveScheme(nint.Zero, out nint pScheme) != 0 || pScheme == 0)
            return false;

        try
        {
            Guid scheme = Marshal.PtrToStructure<Guid>(pScheme);
            bool dc100 = PowerReadDCValueIndex(nint.Zero, ref scheme, ref SubEnergySaver, ref SettingEsBattThreshold, out uint dc) == 0 && dc >= 100;
            bool ac100 = PowerReadACValueIndex(nint.Zero, ref scheme, ref SubEnergySaver, ref SettingEsBattThreshold, out uint ac) == 0 && ac >= 100;
            return dc100 || ac100;
        }
        catch
        {
            return false;
        }
        finally
        {
            _ = LocalFree(pScheme);
        }
    }

    private async Task SetWindowsEnergySaverInternalAsync(bool enable, CancellationToken ct)
    {
        if (PowerGetActiveScheme(nint.Zero, out nint pScheme) != 0 || pScheme == 0)
        {
            Log.Write("EnergySaverSync: WARNING PowerGetActiveScheme failed; cannot modify Windows Energy Saver");
            _lastOsState = ReadLiveOsSaver();
            return;
        }

        try
        {
            Interlocked.Exchange(ref _suppressOsUntilTick, _nowTick() + SuppressWindowMs);
            Guid scheme = Marshal.PtrToStructure<Guid>(pScheme);

            if (enable)
            {
                var existing = _recovery.Load();
                int? origDc = existing is { ForcedActive: true } && existing.SchemeGuid == scheme
                    ? existing.OriginalDcThreshold
                    : null;
                int? origAc = existing is { ForcedActive: true } && existing.SchemeGuid == scheme
                    ? existing.OriginalAcThreshold
                    : null;

                if (origDc is null &&
                    PowerReadDCValueIndex(nint.Zero, ref scheme, ref SubEnergySaver, ref SettingEsBattThreshold, out uint curDc) == 0 &&
                    curDc < 100)
                {
                    origDc = (int)curDc;
                }
                else if (origDc is null && _forkCfg.SavedEnergySaverDcThreshold is int cfgDc && cfgDc >= 0 && cfgDc < 100)
                {
                    origDc = cfgDc;
                }

                if (origAc is null &&
                    PowerReadACValueIndex(nint.Zero, ref scheme, ref SubEnergySaver, ref SettingEsBattThreshold, out uint curAc) == 0 &&
                    curAc < 100)
                {
                    origAc = (int)curAc;
                }
                else if (origAc is null && _forkCfg.SavedEnergySaverAcThreshold is int cfgAc && cfgAc >= 0 && cfgAc < 100)
                {
                    origAc = cfgAc;
                }

                SaveRecovery(new EnergySaverRecoveryState
                {
                    SchemeGuid = scheme,
                    OriginalDcThreshold = origDc,
                    OriginalAcThreshold = origAc,
                    ForcedActive = true,
                    PendingRestore = false,
                });

                uint rcDc = PowerWriteDCValueIndex(nint.Zero, ref scheme, ref SubEnergySaver, ref SettingEsBattThreshold, 100);
                uint rcAc = PowerWriteACValueIndex(nint.Zero, ref scheme, ref SubEnergySaver, ref SettingEsBattThreshold, 100);
                uint rcAct = PowerSetActiveScheme(nint.Zero, ref scheme);
                LogIfPowerWriteFailed("Enable(100)", rcDc, rcAc, rcAct);
            }
            else
            {
                uint rcDc0 = PowerWriteDCValueIndex(nint.Zero, ref scheme, ref SubEnergySaver, ref SettingEsBattThreshold, 0);
                uint rcAc0 = PowerWriteACValueIndex(nint.Zero, ref scheme, ref SubEnergySaver, ref SettingEsBattThreshold, 0);
                uint rcAct0 = PowerSetActiveScheme(nint.Zero, ref scheme);
                LogIfPowerWriteFailed("Disable(0)", rcDc0, rcAc0, rcAct0);

                await _delayAsync(70, ct).ConfigureAwait(false);
                if (ReadLiveOsSaver() || ReadSystemEnergySaver())
                {
                    // Force Windows power manager through a 100 -> 0 threshold transition to clear Standard/manual latch
                    uint rcDc1 = PowerWriteDCValueIndex(nint.Zero, ref scheme, ref SubEnergySaver, ref SettingEsBattThreshold, 100);
                    uint rcAc1 = PowerWriteACValueIndex(nint.Zero, ref scheme, ref SubEnergySaver, ref SettingEsBattThreshold, 100);
                    uint rcAct1 = PowerSetActiveScheme(nint.Zero, ref scheme);
                    LogIfPowerWriteFailed("LatchPulse(100)", rcDc1, rcAc1, rcAct1);
                    await _delayAsync(50, ct).ConfigureAwait(false);
                    uint rcDc2 = PowerWriteDCValueIndex(nint.Zero, ref scheme, ref SubEnergySaver, ref SettingEsBattThreshold, 0);
                    uint rcAc2 = PowerWriteACValueIndex(nint.Zero, ref scheme, ref SubEnergySaver, ref SettingEsBattThreshold, 0);
                    uint rcAct2 = PowerSetActiveScheme(nint.Zero, ref scheme);
                    LogIfPowerWriteFailed("LatchPulse(0)", rcDc2, rcAc2, rcAct2);
                    await _delayAsync(50, ct).ConfigureAwait(false);
                }

                if (!ReadLiveOsSaver() && !ReadSystemEnergySaver())
                {
                    var rec = _recovery.Load();
                    var fallback = rec ?? (_forkCfg.SavedEnergySaverDcThreshold is not null || _forkCfg.SavedEnergySaverAcThreshold is not null
                        ? new EnergySaverRecoveryState
                        {
                            SchemeGuid = scheme,
                            OriginalDcThreshold = _forkCfg.SavedEnergySaverDcThreshold,
                            OriginalAcThreshold = _forkCfg.SavedEnergySaverAcThreshold,
                            ForcedActive = true,
                        }
                        : null);

                    if (fallback is not null && fallback.SchemeGuid == scheme)
                    {
                        bool online = PowerLine.IsOnline();
                        int? battPct = PowerStatus.Read().BatteryPercent;
                        RestoreThresholdsForScheme(scheme, fallback, online, battPct, waitBeforeApply: true);
                    }
                }
            }

            await _delayAsync(60, ct).ConfigureAwait(false);
            bool actual = ReadLiveOsSaver();
            _lastOsState = actual;
            if (actual != enable)
                Log.Write($"EnergySaverSync: WARNING requested={(enable ? "ON" : "OFF")} but actual OS Energy Saver state={actual}");
            else
                Log.Write($"EnergySaverSync: Windows Energy Saver synchronized to {(actual ? "ON" : "OFF")}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            /* shutdown cancellation */
        }
        catch (Exception ex)
        {
            Log.Ex("EnergySaverSync.SetWindowsEnergySaver", ex);
            _lastOsState = ReadLiveOsSaver();
        }
        finally
        {
            _ = LocalFree(pScheme);
        }
    }

    internal static (int? ApplyDc, int? ApplyAc, bool KeepPendingDc) PlanSafeThresholdRestore(
        int? savedDc,
        int? savedAc,
        bool online,
        int? batteryPercent,
        uint? schemeDefaultDc = null,
        uint? schemeDefaultAc = null)
    {
        int? effDc = savedDc is >= 0 and < 100
            ? savedDc
            : (schemeDefaultDc is uint defDc && defDc < 100 ? (int)defDc : null);
        int? effAc = savedAc is >= 0 and < 100
            ? savedAc
            : (schemeDefaultAc is uint defAc && defAc < 100 ? (int)defAc : null);

        int? applyDc = null;
        bool keepPendingDc = false;
        if (effDc is int dc)
        {
            // Never restore a threshold >= current battery while on battery, otherwise Windows immediately re-engages Energy Saver!
            if (dc == 0 || online || (batteryPercent is int pct && pct > dc))
                applyDc = dc;
            else
                keepPendingDc = true;
        }

        return (applyDc, effAc, keepPendingDc);
    }

    private void RestoreThresholdsForScheme(
        Guid scheme,
        EnergySaverRecoveryState rec,
        bool online,
        int? batteryPercent,
        bool waitBeforeApply)
    {
        _ = waitBeforeApply;
        uint? defDc = null;
        uint? defAc = null;
        if (rec.OriginalDcThreshold is null &&
            PowerReadDCDefaultIndex(nint.Zero, ref scheme, ref SubEnergySaver, ref SettingEsBattThreshold, out uint ddc) == 0 &&
            ddc < 100)
        {
            defDc = ddc;
        }
        if (rec.OriginalAcThreshold is null &&
            PowerReadACDefaultIndex(nint.Zero, ref scheme, ref SubEnergySaver, ref SettingEsBattThreshold, out uint dac) == 0 &&
            dac < 100)
        {
            defAc = dac;
        }

        var (applyDc, applyAc, keepPendingDc) = PlanSafeThresholdRestore(
            rec.OriginalDcThreshold,
            rec.OriginalAcThreshold,
            online,
            batteryPercent,
            defDc,
            defAc);

        bool wroteAny = false;
        uint rcDc = 0, rcAc = 0, rcAct = 0;
        if (applyDc is int dcVal)
        {
            rcDc = PowerWriteDCValueIndex(nint.Zero, ref scheme, ref SubEnergySaver, ref SettingEsBattThreshold, (uint)dcVal);
            wroteAny = true;
        }
        if (applyAc is int acVal)
        {
            rcAc = PowerWriteACValueIndex(nint.Zero, ref scheme, ref SubEnergySaver, ref SettingEsBattThreshold, (uint)acVal);
            wroteAny = true;
        }

        if (wroteAny)
            rcAct = PowerSetActiveScheme(nint.Zero, ref scheme);

        bool allWritesOk = rcDc == 0 && rcAc == 0 && rcAct == 0;
        if (!allWritesOk)
        {
            LogIfPowerWriteFailed("RestoreThresholds", rcDc, rcAc, rcAct);
            return;
        }

        if (keepPendingDc)
        {
            SaveRecovery(rec with
            {
                ForcedActive = false,
                PendingRestore = true,
            });
            Log.Write($"EnergySaverSync: deferred DC threshold restore ({rec.OriginalDcThreshold}%) until above threshold or on AC");
        }
        else
        {
            ClearRecovery();
        }
    }

    private static void LogIfPowerWriteFailed(string op, uint rcDc, uint rcAc, uint rcAct)
    {
        if (rcDc != 0 || rcAc != 0 || rcAct != 0)
            Log.Write($"EnergySaverSync: {op} failed (DC=0x{rcDc:X}, AC=0x{rcAc:X}, Activate=0x{rcAct:X})");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _power.PowerModeChanged -= OnPowerModeChanged;

        try { _disposeCts.Cancel(); } catch { /* ignore */ }
        bool workerExited;
        lock (_writeGate)
        {
            workerExited = !_writeWorkerActive;
            if (!workerExited)
                _disposeCtsPendingDispose = true;
        }
        if (workerExited)
            try { _disposeCts.Dispose(); } catch { /* ignore */ }

        try { _fallbackPollTimer?.Dispose(); } catch { /* ignore */ }
        _fallbackPollTimer = null;

        if (_regHandleEnergySaver != 0)
        {
            try { _ = PowerSettingUnregisterNotification(_regHandleEnergySaver); } catch { /* ignore */ }
            _regHandleEnergySaver = 0;
        }
        if (_regHandlePowerSaving != 0)
        {
            try { _ = PowerSettingUnregisterNotification(_regHandlePowerSaving); } catch { /* ignore */ }
            _regHandlePowerSaving = 0;
        }
        if (_subscribePtr != 0)
        {
            Marshal.FreeHGlobal(_subscribePtr);
            _subscribePtr = 0;
        }
    }

    private delegate uint DeviceNotifyCallback(nint context, uint type, nint setting);

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS
    {
        public nint Callback;
        public nint Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint hMem);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSettingRegisterNotification(ref Guid SettingGuid, uint Flags, nint Recipient, out nint RegistrationHandle);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSettingUnregisterNotification(nint RegistrationHandle);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(nint UserRootPowerKey, out nint ActivePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(nint UserRootPowerKey, ref Guid SchemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(nint RootPowerKey, ref Guid SchemeGuid, ref Guid SubGroupOfPowerSettingsGuid, ref Guid PowerSettingGuid, out uint DcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCDefaultIndex(nint RootPowerKey, ref Guid SchemeGuid, ref Guid SubGroupOfPowerSettingsGuid, ref Guid PowerSettingGuid, out uint DefaultDcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteDCValueIndex(nint RootPowerKey, ref Guid SchemeGuid, ref Guid SubGroupOfPowerSettingsGuid, ref Guid PowerSettingGuid, uint DcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(nint RootPowerKey, ref Guid SchemeGuid, ref Guid SubGroupOfPowerSettingsGuid, ref Guid PowerSettingGuid, out uint AcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACDefaultIndex(nint RootPowerKey, ref Guid SchemeGuid, ref Guid SubGroupOfPowerSettingsGuid, ref Guid PowerSettingGuid, out uint DefaultAcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(nint RootPowerKey, ref Guid SchemeGuid, ref Guid SubGroupOfPowerSettingsGuid, ref Guid PowerSettingGuid, uint AcValueIndex);
}

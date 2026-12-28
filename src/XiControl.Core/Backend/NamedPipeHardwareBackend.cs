using System.Collections.Concurrent;
using System.IO.Pipes;
using XiControl.Contracts;
using XiControl.Diagnostics;
using XiControl.Extensions;
using XiControl.Host;

namespace XiControl.Backend;

/// <summary>
/// Named Pipe IPC implementation of <see cref="IHardwareBackend"/> for the unelevated
/// <c>MiManager.exe</c> GUI process. Transparently reconnects to <c>MiHardwareService.exe</c>
/// with jittered exponential backoff and resyncs full state on reconnect.
/// </summary>
internal sealed class NamedPipeHardwareBackend : IHardwareBackend
{
    private readonly record struct TelemetrySubEntry(TelemetryFields Fields, int IntervalMs, Action<TelemetrySample> Callback);

    private readonly string _pipeName;
    private readonly Func<CancellationToken, Task>? _ensureServerRunning;
    private readonly TimeSpan _commandTimeout;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<IpcMessage>> _pending = new();
    private readonly CoalescedAsyncWriter<int> _brightnessWriter;

    private readonly object _telLock = new();
    private readonly Dictionary<long, TelemetrySubEntry> _telSubs = new();
    private long _nextTelSubId;
    private TelemetryFields _lastSentMask = TelemetryFields.None;
    private int _lastSentIntervalMs = 2000;

    private readonly object _luxLock = new();
    private readonly Dictionary<long, Action<float>> _luxSubs = new();
    private long _nextLuxSubId;
    private bool _lastSentLuxEnabled;
    private float _lastLux = float.NaN;

    private sealed class TelemetryBox(TelemetrySample sample)
    {
        public readonly TelemetrySample Sample = sample;
    }

    private NamedPipeClientStream? _pipe;
    private Task? _connectionLoop;
    private long _nextRequestId;
    private long _nextSeqId;
    private long _clientRevision;
    private BackendSnapshot _snapshot = BackendSnapshot.Empty;
    private TelemetryBox _latestTelemetry = new(TelemetrySample.Empty);
    private UiSurfaceState _lastSurfaceState;
    private volatile bool _connected;
    private volatile bool _started;
    private int _disposed;

    public BackendSnapshot CurrentSnapshot => Volatile.Read(ref _snapshot);
    public TelemetrySample LatestTelemetrySample => Volatile.Read(ref _latestTelemetry).Sample;
    public bool IsConnected => _connected;
    internal string? LastError { get; private set; }

    public event Action<BackendEvent>? EventReceived;

    public NamedPipeHardwareBackend(
        string? pipeName = null,
        Func<CancellationToken, Task>? ensureServerRunning = null,
        TimeSpan? commandTimeout = null)
    {
        _pipeName = string.IsNullOrWhiteSpace(pipeName) ? IpcConstants.GetCurrentUserPipeName() : pipeName;
        _ensureServerRunning = ensureServerRunning;
        _commandTimeout = commandTimeout ?? TimeSpan.FromMilliseconds(IpcConstants.DefaultCommandTimeoutMs);

        _brightnessWriter = new CoalescedAsyncWriter<int>(level =>
        {
            int clamped = Math.Clamp(level, 0, 100);
            _ = SendFireAndForgetAsync(new IpcCommandRequest(NextRequestId(), new SetUserBrightnessCommand(clamped)));
        }, "NamedPipeBackend.Brightness");
    }

    public Task StartAsync(CancellationToken ct = default)
    {
        if (_started || Volatile.Read(ref _disposed) != 0)
            return Task.CompletedTask;

        _started = true;
        _connectionLoop = Task.Run(() => ConnectionLoopAsync(_cts.Token), ct);
        return Task.CompletedTask;
    }

    public async ValueTask<HardwareCommandResult> ExecuteAsync(HardwareCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (Volatile.Read(ref _disposed) != 0)
            return HardwareCommandResult.Fail(HardwareErrorCode.BackendDisposed, CurrentSnapshot.Revision);

        if (!_connected)
        {
            DiagnosticLogBuffer.Shared.Record("IPC", command.GetType().Name, "Failed", "Hardware service is reconnecting.");
            return HardwareCommandResult.Fail(HardwareErrorCode.OperationBusy, CurrentSnapshot.Revision, "Hardware service is reconnecting.");
        }

        if (command is SetUserBrightnessCommand briCmd)
        {
            int clamped = Math.Clamp(briCmd.Percent, 0, 100);
            _brightnessWriter.Enqueue(clamped);
            return HardwareCommandResult.Ok(CurrentSnapshot.Revision);
        }

        long reqId = NextRequestId();
        var sw = DiagnosticLogBuffer.Shared.VerboseEnabled ? System.Diagnostics.Stopwatch.StartNew() : null;
        var res = await SendRequestAsync(new IpcCommandRequest(reqId, command), reqId, ct).ConfigureAwait(false);
        if (res is IpcCommandResponse cmdRes)
        {
            if (!cmdRes.Result.Succeeded)
                DiagnosticLogBuffer.Shared.Record("IPC", command.GetType().Name, "Failed", cmdRes.Result.ErrorDetail ?? cmdRes.Result.ErrorCode.ToString());
            else if (sw is not null)
                DiagnosticLogBuffer.Shared.Record("IPC", $"{command.GetType().Name} ({sw.ElapsedMilliseconds} ms)", "OK");
            return cmdRes.Result;
        }

        DiagnosticLogBuffer.Shared.Record("IPC", command.GetType().Name, "Failed", "Timed out waiting for hardware service.");
        return HardwareCommandResult.Fail(HardwareErrorCode.TimedOut, CurrentSnapshot.Revision, "Hardware service did not respond in time.");
    }

    public IDisposable SubscribeTelemetry(
        string consumerName,
        TelemetryFields fields,
        TimeSpan interval,
        Action<TelemetrySample> onSample)
    {
        _ = consumerName;
        ArgumentNullException.ThrowIfNull(onSample);
        if (Volatile.Read(ref _disposed) != 0 || fields == TelemetryFields.None)
            return NoopDisposable.Instance;

        int intervalMs = (int)Math.Clamp(Math.Round(interval.TotalMilliseconds), 250, 60_000);
        long id;
        lock (_telLock)
        {
            id = ++_nextTelSubId;
            _telSubs[id] = new TelemetrySubEntry(fields, intervalMs, onSample);
        }
        SyncTelemetrySubscription(force: false);
        return new ActionDisposable(() =>
        {
            lock (_telLock) _telSubs.Remove(id);
            SyncTelemetrySubscription(force: false);
        });
    }

    public async ValueTask<TelemetrySample> ReadTelemetryOnDemandAsync(
        TelemetryFields fields,
        CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0 || fields == TelemetryFields.None || !_connected)
            return LatestTelemetrySample;

        long reqId = NextRequestId();
        var res = await SendRequestAsync(new IpcTelemetryReadRequest(reqId, fields), reqId, ct).ConfigureAwait(false);
        if (res is IpcTelemetryReadResponse readRes)
        {
            Volatile.Write(ref _latestTelemetry, new TelemetryBox(readRes.Sample));
            return readRes.Sample;
        }
        return LatestTelemetrySample;
    }

    public IDisposable SubscribeAmbientLux(string consumerName, Action<float> onLuxChanged)
    {
        _ = consumerName;
        ArgumentNullException.ThrowIfNull(onLuxChanged);
        if (Volatile.Read(ref _disposed) != 0)
            return NoopDisposable.Instance;

        long id;
        float initial;
        bool shouldSend = false;
        lock (_luxLock)
        {
            id = ++_nextLuxSubId;
            _luxSubs[id] = onLuxChanged;
            if (_luxSubs.Count == 1)
                shouldSend = true;
            initial = _lastLux;
        }

        try { onLuxChanged(initial); } catch { /* ignore */ }
        if (shouldSend)
            SyncAmbientLuxSubscription(force: false);

        return new ActionDisposable(() =>
        {
            bool empty;
            lock (_luxLock)
            {
                _luxSubs.Remove(id);
                empty = _luxSubs.Count == 0;
            }
            if (empty)
                SyncAmbientLuxSubscription(force: false);
        });
    }

    public async ValueTask<BatteryHealthSnapshot> GetBatteryHealthAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        if (!_connected) return new BatteryHealthSnapshot(null, null, 0, 0);
        long reqId = NextRequestId();
        var res = await SendRequestAsync(new IpcBatteryHealthRequest(reqId, forceRefresh), reqId, ct).ConfigureAwait(false);
        return res is IpcBatteryHealthResponse br ? br.Report : new BatteryHealthSnapshot(null, null, 0, 0);
    }

    public async ValueTask<IReadOnlyList<ThermalDomainSnapshot>> GetThermalDomainsAsync(CancellationToken ct = default)
    {
        if (!_connected) return [];
        long reqId = NextRequestId();
        var res = await SendRequestAsync(new IpcThermalDomainsRequest(reqId), reqId, ct).ConfigureAwait(false);
        return res is IpcThermalDomainsResponse tr ? tr.Domains : [];
    }

    public async ValueTask<IReadOnlyDictionary<string, string>> ReadFirmwareVersionsAsync(CancellationToken ct = default)
    {
        if (!_connected) return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        long reqId = NextRequestId();
        var res = await SendRequestAsync(new IpcFirmwareVersionsRequest(reqId), reqId, ct).ConfigureAwait(false);
        return res is IpcFirmwareVersionsResponse fr
            ? fr.Versions
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public async ValueTask<OemServiceSnapshot> GetOemServiceAsync(string serviceName, CancellationToken ct = default)
    {
        if (!_connected || string.IsNullOrWhiteSpace(serviceName))
            return new OemServiceSnapshot(serviceName, SystemIntegration.OemServiceState.Unknown, SystemIntegration.OemStartType.Unknown, null, null);
        long reqId = NextRequestId();
        var res = await SendRequestAsync(new IpcOemServiceRequest(reqId, serviceName), reqId, ct).ConfigureAwait(false);
        return res is IpcOemServiceResponse or
            ? or.Service
            : new OemServiceSnapshot(serviceName, SystemIntegration.OemServiceState.Unknown, SystemIntegration.OemStartType.Unknown, null, null);
    }

    public void NotifyUiSurfaceState(UiSurfaceState surfaceState)
    {
        _lastSurfaceState = surfaceState;
        if (_connected)
            _ = SendFireAndForgetAsync(new IpcUiSurfaceStateNotice(surfaceState));
    }

    public async Task RequestServerShutdownAsync(string reason = "Exit", CancellationToken ct = default)
    {
        if (!_connected) return;
        await SendFrameCoreAsync(new IpcShutdownRequest(reason), ct).ConfigureAwait(false);
    }

    private async Task ConnectionLoopAsync(CancellationToken ct)
    {
        int[] backoffs = [100, 250, 500, 1000, 2000];
        int attempt = 0;
        bool triedLaunch = false;
        bool loggedTimeout = false;
        long tightPollDeadlineTick = 0;

        int NextDelayMs(int idx)
        {
            int baseMs = backoffs[Math.Min(idx, backoffs.Length - 1)];
            int jitter = Random.Shared.Next(-baseMs / 5, baseMs / 5 + 1);
            return Math.Max(50, baseMs + jitter);
        }

        while (!ct.IsCancellationRequested)
        {
            NamedPipeClientStream? client = null;
            try
            {
                bool inTightLaunchWindow = Environment.TickCount64 < tightPollDeadlineTick;
                int connectTimeoutMs = (!triedLaunch && attempt == 0) ? 30 : (inTightLaunchWindow ? 60 : 250);
                client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    await client.ConnectAsync(connectTimeoutMs, ct).ConfigureAwait(false);
                }
                catch (TimeoutException tex)
                {
                    LastError = "ConnectTimeout: " + tex.Message;
                    if (!loggedTimeout)
                    {
                        loggedTimeout = true;
                        Log.Write($"NamedPipeBackend: waiting for hardware service pipe '{_pipeName}' ({tex.Message})");
                    }
                    client.Dispose();
                    client = null;

                    if (!triedLaunch && _ensureServerRunning is not null)
                    {
                        triedLaunch = true;
                        try { await _ensureServerRunning(ct).ConfigureAwait(false); }
                        catch (Exception ex) { Log.Ex("NamedPipeBackend.EnsureServer", ex); }
                        tightPollDeadlineTick = Environment.TickCount64 + 2500;
                        await Task.Delay(35, ct).ConfigureAwait(false);
                        continue;
                    }

                    if (Environment.TickCount64 < tightPollDeadlineTick)
                    {
                        await Task.Delay(40, ct).ConfigureAwait(false);
                        continue;
                    }

                    int delayMs = NextDelayMs(attempt);
                    attempt++;
                    await Task.Delay(delayMs, ct).ConfigureAwait(false);
                    continue;
                }

                attempt = 0;
                triedLaunch = false;
                loggedTimeout = false;
                tightPollDeadlineTick = 0;
                _pipe = client;
                _connected = true;

                await SendFrameCoreAsync(
                    new IpcHelloRequest(IpcConstants.ProtocolVersion, GetClientVersion()),
                    ct).ConfigureAwait(false);

                await ReadLoopAsync(client, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                LastError = ex.GetType().Name + ": " + ex.Message;
                Log.Ex("NamedPipeBackend.Connect", ex);
            }
            finally
            {
                _connected = false;
                _pipe = null;
                client?.Dispose();
                CancelAllPending();
            }

            if (!ct.IsCancellationRequested)
            {
                int delayMs = NextDelayMs(attempt);
                attempt++;
                try { await Task.Delay(delayMs, ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    private async Task ReadLoopAsync(NamedPipeClientStream pipe, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && pipe.IsConnected)
        {
            var msg = await IpcFrameCodec.ReadFrameAsync(pipe, ct).ConfigureAwait(false);
            if (msg is null)
                break;

            switch (msg)
            {
                case IpcWelcomeResponse welcome:
                    if (welcome.ProtocolVersion != IpcConstants.ProtocolVersion)
                    {
                        Log.Write($"NamedPipeBackend: protocol version mismatch (server={welcome.ProtocolVersion}, client={IpcConstants.ProtocolVersion}); disconnecting.");
                        LastError = $"ProtocolVersionMismatch: server={welcome.ProtocolVersion} client={IpcConstants.ProtocolVersion}";
                        return;
                    }
                    var remappedWelcome = CommitClientSnapshot(welcome.InitialSnapshot);
                    Volatile.Write(ref _latestTelemetry, new TelemetryBox(welcome.LatestTelemetry));
                    EventReceived?.Invoke(new SnapshotChangedEvent(
                        Interlocked.Increment(ref _nextSeqId),
                        remappedWelcome,
                        SnapshotChangeFlags.All));
                    SyncTelemetrySubscription(force: true);
                    SyncAmbientLuxSubscription(force: true);
                    _ = SendFireAndForgetAsync(new IpcUiSurfaceStateNotice(_lastSurfaceState));
                    break;

                case IpcCommandResponse cmdRes:
                    CompletePending(cmdRes.RequestId, cmdRes);
                    break;

                case IpcTelemetryReadResponse readRes:
                    CompletePending(readRes.RequestId, readRes);
                    break;

                case IpcBatteryHealthResponse batRes:
                    CompletePending(batRes.RequestId, batRes);
                    break;

                case IpcThermalDomainsResponse thermRes:
                    CompletePending(thermRes.RequestId, thermRes);
                    break;

                case IpcFirmwareVersionsResponse fwRes:
                    CompletePending(fwRes.RequestId, fwRes);
                    break;

                case IpcOemServiceResponse oemRes:
                    CompletePending(oemRes.RequestId, oemRes);
                    break;

                case IpcPongResponse pongRes:
                    CompletePending(pongRes.RequestId, pongRes);
                    break;

                case IpcEventPush evtPush:
                    if (evtPush.Event is SnapshotChangedEvent sce)
                    {
                        var remapped = CommitClientSnapshot(sce.Snapshot);
                        EventReceived?.Invoke(new SnapshotChangedEvent(
                            Interlocked.Increment(ref _nextSeqId),
                            remapped,
                            sce.ChangedDomains));
                    }
                    else
                    {
                        EventReceived?.Invoke(evtPush.Event);
                    }
                    break;

                case IpcTelemetryTickPush telTick:
                    Volatile.Write(ref _latestTelemetry, new TelemetryBox(telTick.Sample));
                    Action<TelemetrySample>[] telTargets;
                    lock (_telLock)
                        telTargets = [.. _telSubs.Values.Select(v => v.Callback)];
                    foreach (var cb in telTargets)
                    {
                        try { cb(telTick.Sample); } catch { /* ignore */ }
                    }
                    break;

                case IpcAmbientLuxPush luxPush:
                    _lastLux = luxPush.Lux;
                    Action<float>[] luxTargets;
                    lock (_luxLock)
                        luxTargets = [.. _luxSubs.Values];
                    foreach (var cb in luxTargets)
                    {
                        try { cb(luxPush.Lux); } catch { /* ignore */ }
                    }
                    break;
            }
        }
    }

    private async Task<IpcMessage?> SendRequestAsync(IpcMessage request, long reqId, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<IpcMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[reqId] = tcs;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        timeoutCts.CancelAfter(_commandTimeout);

        try
        {
            bool sent = await SendFrameCoreAsync(request, timeoutCts.Token).ConfigureAwait(false);
            if (!sent)
                return null;

            using var reg = timeoutCts.Token.Register(() => tcs.TrySetCanceled());
            return await tcs.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            _pending.TryRemove(reqId, out _);
        }
    }

    private BackendSnapshot CommitClientSnapshot(BackendSnapshot serverSnap)
    {
        long nextRev = Interlocked.Increment(ref _clientRevision);
        var remapped = serverSnap with { Revision = nextRev };
        while (true)
        {
            var prev = Volatile.Read(ref _snapshot);
            if (remapped.Revision <= prev.Revision)
                return prev;
            if (Interlocked.CompareExchange(ref _snapshot, remapped, prev) == prev)
                return remapped;
        }
    }

    private async Task SendFireAndForgetAsync(IpcMessage msg)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        try { await SendFrameCoreAsync(msg, _cts.Token).ConfigureAwait(false); }
        catch (ObjectDisposedException) { }
        catch { /* ignore */ }
    }

    private async Task<bool> SendFrameCoreAsync(IpcMessage msg, CancellationToken ct)
    {
        var pipe = _pipe;
        if (pipe is null || !pipe.IsConnected || !_connected)
            return false;

        bool entered = false;
        try
        {
            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
            entered = true;
            pipe = _pipe;
            if (pipe is null || !pipe.IsConnected || !_connected)
                return false;

            await IpcFrameCodec.WriteFrameAsync(pipe, msg, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            return false;
        }
        finally
        {
            if (entered) _writeLock.Release();
        }
    }

    private void SyncTelemetrySubscription(bool force)
    {
        TelemetryFields mask = TelemetryFields.None;
        int intervalMs = int.MaxValue;
        lock (_telLock)
        {
            foreach (var entry in _telSubs.Values)
            {
                mask |= entry.Fields;
                if (entry.IntervalMs < intervalMs)
                    intervalMs = entry.IntervalMs;
            }
            if (mask == TelemetryFields.None)
                intervalMs = 2000;

            if (!force && mask == _lastSentMask && intervalMs == _lastSentIntervalMs)
                return;

            _lastSentMask = mask;
            _lastSentIntervalMs = intervalMs;
        }

        if (_connected)
            _ = SendFireAndForgetAsync(new IpcTelemetrySubscribeRequest(mask, intervalMs));
    }

    private void SyncAmbientLuxSubscription(bool force)
    {
        bool enabled;
        lock (_luxLock)
        {
            enabled = _luxSubs.Count > 0;
            if (!force && enabled == _lastSentLuxEnabled)
                return;
            _lastSentLuxEnabled = enabled;
        }

        if (_connected)
            _ = SendFireAndForgetAsync(new IpcAmbientLuxSubscribeRequest(enabled));
    }

    private void CompletePending(long reqId, IpcMessage response)
    {
        if (_pending.TryRemove(reqId, out var tcs))
            tcs.TrySetResult(response);
    }

    private void CancelAllPending()
    {
        foreach (var kv in _pending)
        {
            if (_pending.TryRemove(kv.Key, out var tcs))
                tcs.TrySetCanceled();
        }
    }

    private long NextRequestId() => Interlocked.Increment(ref _nextRequestId);

    private static string GetClientVersion() =>
        typeof(NamedPipeHardwareBackend).Assembly.GetName().Version?.ToString(3) ?? "0.11.3";

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _brightnessWriter.Dispose();
        _cts.Cancel();
        CancelAllPending();

        if (_connectionLoop is not null)
        {
            try { await _connectionLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { /* ignore */ }
        }

        _pipe?.Dispose();
        _writeLock.Dispose();
        _cts.Dispose();
    }

    public void Dispose()
    {
        try { DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { /* ignore */ }
    }

    private sealed class ActionDisposable(Action onDispose) : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
                onDispose();
        }
    }

    private sealed class NoopDisposable : IDisposable
    {
        public static readonly NoopDisposable Instance = new();
        public void Dispose() { }
    }
}

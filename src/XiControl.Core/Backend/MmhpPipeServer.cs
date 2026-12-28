using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Channels;
using XiControl.Contracts;
using XiControl.Host;

namespace XiControl.Backend;

/// <summary>
/// ACL-protected local Named Pipe server exposing an <see cref="IHardwareBackend"/>
/// from the elevated interactive-session Mi Hardware Service daemon (<c>MiHardwareService.exe</c>).
/// Accepts at most 2 concurrent instances (1 persistent GUI + 1 maintenance/setup connection).
/// </summary>
internal sealed class MmhpPipeServer : IAsyncDisposable, IDisposable
{
    private readonly IHardwareBackend _backend;
    private readonly string _pipeName;
    private readonly SecurityIdentifier? _allowedUserSid;
    private readonly Func<NamedPipeServerStream, bool>? _peerValidator;
    private readonly Action<string>? _onShutdownRequested;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _activeClients = [];
    private readonly object _clientsLock = new();
    private Task? _acceptLoop;
    private int _disposed;

    public string PipeName => _pipeName;
    internal string? LastError { get; private set; }

    public MmhpPipeServer(
        IHardwareBackend backend,
        string? pipeName = null,
        SecurityIdentifier? allowedUserSid = null,
        Func<NamedPipeServerStream, bool>? peerValidator = null,
        Action<string>? onShutdownRequested = null)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _pipeName = string.IsNullOrWhiteSpace(pipeName) ? IpcConstants.GetCurrentUserPipeName() : pipeName;
        _allowedUserSid = allowedUserSid;
        _peerValidator = peerValidator ?? ValidatePeerSameDirectory;
        _onShutdownRequested = onShutdownRequested;
    }

    public void Start()
    {
        if (_acceptLoop is not null || Volatile.Read(ref _disposed) != 0)
            return;

        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
        Log.Write($"MmhpPipeServer: listening on \\\\.\\pipe\\{_pipeName}");
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                var security = IpcConstants.BuildDefaultPipeSecurity(_allowedUserSid);
                pipe = NamedPipeServerStreamAcl.Create(
                    _pipeName,
                    PipeDirection.InOut,
                    maxNumberOfServerInstances: 2,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: 0,
                    outBufferSize: 0,
                    security);

                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);

                if (_peerValidator is not null && !_peerValidator(pipe))
                {
                    Log.Write("MmhpPipeServer: rejected unauthorized peer process");
                    pipe.Dispose();
                    continue;
                }

                var connectedPipe = pipe;
                pipe = null;
                var clientTask = Task.Run(() => HandleClientAsync(connectedPipe, ct), CancellationToken.None);
                lock (_clientsLock)
                {
                    _activeClients.RemoveAll(t => t.IsCompleted);
                    _activeClients.Add(clientTask);
                }
            }
            catch (OperationCanceledException)
            {
                pipe?.Dispose();
                break;
            }
            catch (Exception ex)
            {
                pipe?.Dispose();
                LastError = ex.GetType().Name + ": " + ex.Message;
                Log.Ex("MmhpPipeServer.Accept", ex);
                try { await Task.Delay(150, ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using var pipeScope = pipe;
        using var clientCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        IDisposable? telemetrySub = null;
        IDisposable? luxSub = null;
        var handlerLock = new object();
        var handlers = new List<Task>();

        // Single FIFO outbound queue guarantees snapshot pushes queued during command execution
        // always reach the client BEFORE the corresponding IpcCommandResponse.
        var outbound = Channel.CreateUnbounded<IpcMessage>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });

        var writerTask = Task.Run(async () =>
        {
            try
            {
                await foreach (var msg in outbound.Reader.ReadAllAsync(clientCts.Token).ConfigureAwait(false))
                {
                    if (clientCts.IsCancellationRequested || !pipe.IsConnected)
                        break;
                    await IpcFrameCodec.WriteFrameAsync(pipe, msg, clientCts.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
                try { clientCts.Cancel(); } catch (ObjectDisposedException) { }
            }
        }, CancellationToken.None);

        void EnqueueSend(IpcMessage msg)
        {
            if (!clientCts.IsCancellationRequested && pipe.IsConnected)
                outbound.Writer.TryWrite(msg);
        }

        Task SendAsync(IpcMessage msg)
        {
            EnqueueSend(msg);
            return Task.CompletedTask;
        }

        void SpawnHandler(Func<Task> work)
        {
            Task task = Task.Run(async () =>
            {
                try { await work().ConfigureAwait(false); }
                catch (OperationCanceledException) when (clientCts.IsCancellationRequested) { }
                catch (ObjectDisposedException) when (clientCts.IsCancellationRequested) { }
                catch (Exception ex) { Log.Ex("MmhpPipeServer.Handler", ex); }
            }, CancellationToken.None);

            lock (handlerLock)
            {
                handlers.RemoveAll(t => t.IsCompleted);
                handlers.Add(task);
            }
        }

        void OnBackendEvent(BackendEvent evt) => EnqueueSend(new IpcEventPush(evt));

        _backend.EventReceived += OnBackendEvent;
        try
        {
            while (!clientCts.IsCancellationRequested && pipe.IsConnected)
            {
                IpcMessage? msg;
                try
                {
                    msg = await IpcFrameCodec.ReadFrameAsync(pipe, clientCts.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or EndOfStreamException or OperationCanceledException)
                {
                    break;
                }
                catch (InvalidDataException ex)
                {
                    Log.Ex("MmhpPipeServer.BadFrame", ex);
                    break;
                }

                if (msg is null)
                    break;

                switch (msg)
                {
                    case IpcHelloRequest hello:
                        if (hello.ProtocolVersion != IpcConstants.ProtocolVersion)
                        {
                            Log.Write($"MmhpPipeServer: protocol version mismatch (client={hello.ProtocolVersion}, server={IpcConstants.ProtocolVersion}); closing connection.");
                            return;
                        }
                        await SendAsync(new IpcWelcomeResponse(
                            IpcConstants.ProtocolVersion,
                            GetServerVersion(),
                            _backend.CurrentSnapshot,
                            _backend.LatestTelemetrySample)).ConfigureAwait(false);
                        break;

                    case IpcCommandRequest cmdReq:
                        SpawnHandler(async () =>
                        {
                            HardwareCommandResult result;
                            try
                            {
                                result = await _backend.ExecuteAsync(cmdReq.Command, clientCts.Token).ConfigureAwait(false);
                            }
                            catch (Exception ex)
                            {
                                Log.Ex($"MmhpPipeServer.Command (req={cmdReq.RequestId})", ex);
                                result = HardwareCommandResult.Fail(
                                    HardwareErrorCode.UnexpectedError,
                                    _backend.CurrentSnapshot.Revision,
                                    ex.Message);
                            }
                            await SendAsync(new IpcCommandResponse(cmdReq.RequestId, result)).ConfigureAwait(false);
                        });
                        break;

                    case IpcTelemetrySubscribeRequest subReq:
                        telemetrySub?.Dispose();
                        telemetrySub = null;
                        if (subReq.Fields != TelemetryFields.None)
                        {
                            int intervalMs = Math.Clamp(subReq.IntervalMs, 250, 60_000);
                            telemetrySub = _backend.SubscribeTelemetry(
                                "MmhpPipeClient",
                                subReq.Fields,
                                TimeSpan.FromMilliseconds(intervalMs),
                                sample => _ = SendAsync(new IpcTelemetryTickPush(sample)));
                        }
                        break;

                    case IpcTelemetryReadRequest readReq:
                        SpawnHandler(async () =>
                        {
                            TelemetrySample sample;
                            try
                            {
                                sample = await _backend.ReadTelemetryOnDemandAsync(readReq.Fields, clientCts.Token).ConfigureAwait(false);
                            }
                            catch (Exception ex)
                            {
                                Log.Ex($"MmhpPipeServer.TelemetryRead (req={readReq.RequestId})", ex);
                                sample = TelemetrySample.Empty;
                            }
                            await SendAsync(new IpcTelemetryReadResponse(readReq.RequestId, sample)).ConfigureAwait(false);
                        });
                        break;

                    case IpcAmbientLuxSubscribeRequest luxReq:
                        if (luxReq.Enabled && luxSub is null)
                            luxSub = _backend.SubscribeAmbientLux("MmhpPipeClient", lux => _ = SendAsync(new IpcAmbientLuxPush(lux)));
                        else if (!luxReq.Enabled && luxSub is not null)
                        {
                            luxSub.Dispose();
                            luxSub = null;
                        }
                        break;

                    case IpcBatteryHealthRequest batReq:
                        SpawnHandler(async () =>
                        {
                            BatteryHealthSnapshot report;
                            try
                            {
                                report = await _backend.GetBatteryHealthAsync(batReq.ForceRefresh, clientCts.Token).ConfigureAwait(false);
                            }
                            catch (Exception ex)
                            {
                                Log.Ex($"MmhpPipeServer.BatteryHealth (req={batReq.RequestId})", ex);
                                report = new BatteryHealthSnapshot(null, null, 0, 0);
                            }
                            await SendAsync(new IpcBatteryHealthResponse(batReq.RequestId, report)).ConfigureAwait(false);
                        });
                        break;

                    case IpcThermalDomainsRequest thermReq:
                        SpawnHandler(async () =>
                        {
                            ThermalDomainSnapshot[] domains;
                            try
                            {
                                domains = [.. await _backend.GetThermalDomainsAsync(clientCts.Token).ConfigureAwait(false)];
                            }
                            catch (Exception ex)
                            {
                                Log.Ex($"MmhpPipeServer.ThermalDomains (req={thermReq.RequestId})", ex);
                                domains = [];
                            }
                            await SendAsync(new IpcThermalDomainsResponse(thermReq.RequestId, domains)).ConfigureAwait(false);
                        });
                        break;

                    case IpcFirmwareVersionsRequest fwReq:
                        SpawnHandler(async () =>
                        {
                            Dictionary<string, string> fw;
                            try
                            {
                                var raw = await _backend.ReadFirmwareVersionsAsync(clientCts.Token).ConfigureAwait(false);
                                fw = new Dictionary<string, string>(raw, StringComparer.OrdinalIgnoreCase);
                            }
                            catch (Exception ex)
                            {
                                Log.Ex($"MmhpPipeServer.FirmwareVersions (req={fwReq.RequestId})", ex);
                                fw = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            }
                            await SendAsync(new IpcFirmwareVersionsResponse(fwReq.RequestId, fw)).ConfigureAwait(false);
                        });
                        break;

                    case IpcOemServiceRequest oemReq:
                        SpawnHandler(async () =>
                        {
                            OemServiceSnapshot svc;
                            try
                            {
                                svc = await _backend.GetOemServiceAsync(oemReq.ServiceName, clientCts.Token).ConfigureAwait(false);
                            }
                            catch (Exception ex)
                            {
                                Log.Ex($"MmhpPipeServer.OemService (req={oemReq.RequestId})", ex);
                                svc = new OemServiceSnapshot(oemReq.ServiceName, SystemIntegration.OemServiceState.Unknown, SystemIntegration.OemStartType.Unknown, null, null);
                            }
                            await SendAsync(new IpcOemServiceResponse(oemReq.RequestId, svc)).ConfigureAwait(false);
                        });
                        break;

                    case IpcUiSurfaceStateNotice surface:
                        _backend.NotifyUiSurfaceState(surface.SurfaceState);
                        break;

                    case IpcPingRequest ping:
                        await SendAsync(new IpcPongResponse(ping.RequestId)).ConfigureAwait(false);
                        break;

                    case IpcShutdownRequest shut:
                        Log.Write($"MmhpPipeServer: received Shutdown request ({shut.Reason})");
                        _onShutdownRequested?.Invoke(shut.Reason);
                        return;
                }
            }
        }
        finally
        {
            _backend.EventReceived -= OnBackendEvent;
            telemetrySub?.Dispose();
            luxSub?.Dispose();
            outbound.Writer.TryComplete();
            try { clientCts.Cancel(); } catch (ObjectDisposedException) { }

            Task[] pending;
            lock (handlerLock)
                pending = [.. handlers];
            if (pending.Length > 0)
            {
                try { await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
                catch { /* best-effort drain before disposing pipe/cts */ }
            }
            try { await writerTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
            catch { /* ignore */ }
        }
    }

    private static string GetServerVersion() =>
        typeof(MmhpPipeServer).Assembly.GetName().Version?.ToString(3) ?? "0.11.2";

    /// <summary>
    /// Verifies that the connecting pipe client executable resides in the same installation directory
    /// as the MMHP server binary.
    /// </summary>
    private static bool ValidatePeerSameDirectory(NamedPipeServerStream pipe)
    {
        try
        {
            string? selfPath = Environment.ProcessPath;
            string? selfDir = Path.GetDirectoryName(selfPath);
            if (string.IsNullOrWhiteSpace(selfDir))
                return false;

            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint clientPid) || clientPid == 0)
                return false;

            nint hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, inheritHandle: false, clientPid);
            if (hProc == 0)
                return false;

            try
            {
                var sb = new StringBuilder(1024);
                int len = sb.Capacity;
                if (!QueryFullProcessImageNameW(hProc, 0, sb, ref len))
                    return false;

                string? clientDir = Path.GetDirectoryName(sb.ToString(0, len));
                return string.Equals(
                    clientDir?.TrimEnd(Path.DirectorySeparatorChar),
                    selfDir.TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                CloseHandle(hProc);
            }
        }
        catch (Exception ex)
        {
            Log.Ex("MmhpPipeServer.ValidatePeer", ex);
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _cts.Cancel();
        if (_acceptLoop is not null)
        {
            try { await _acceptLoop.ConfigureAwait(false); } catch { /* ignore */ }
        }

        Task[] clients;
        lock (_clientsLock)
            clients = [.. _activeClients];

        if (clients.Length > 0)
        {
            try { await Task.WhenAll(clients).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { /* ignore */ }
        }

        _cts.Dispose();
    }

    public void Dispose()
    {
        try { DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { /* ignore */ }
    }

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint clientProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(nint process, int flags, StringBuilder exeName, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint handle);
}

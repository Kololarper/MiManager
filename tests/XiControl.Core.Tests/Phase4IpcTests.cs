using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Win32;
using XiControl.Backend;
using XiControl.Contracts;
using XiControl.Extensions;
using XiControl.Host;
using XiControl.SystemIntegration;
using XiControl.Ui;
using XiControl.Wmi;
using Xunit;

namespace XiControl.Tests;

public sealed class Phase4IpcTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "XiControl.Core", "XiControl.Core.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root.");
    }

    [Fact]
    public async Task IpcFrameCodec_RoundTripsMessagesWithNaNAndInfinity_AndRejectsInvalidLengths()
    {
        var sample = new TelemetrySample
        {
            SampleTickMs = 999,
            SampledFields = TelemetryFields.BatteryPower | TelemetryFields.Gpu | TelemetryFields.Temp,
            BatteryWatts = float.NegativeInfinity,
            GpuWatts = float.PositiveInfinity,
            TempCelsius = float.NaN,
            CpuPercent = 42.5f,
        };

        var snap = new BackendSnapshot(
            Revision: 12,
            CapabilitiesSnapshot.Empty with { ProductCode = "TM2424", HasMifsInterface = true },
            HardwareStateSnapshot.Empty with { ActivePerfMode = PerfMode.Eco, CurrentAmbientLux = float.NaN },
            HardwareConfigSnapshot.Empty with { ChargeCareEnabled = true, CareLimitPercent = 70 });

        IpcMessage[] messages =
        [
            new IpcHelloRequest(1, "0.4.0"),
            new IpcWelcomeResponse(1, "0.4.0", snap, sample),
            new IpcCommandRequest(7, new SetPerfModeCommand(PerfMode.Turbo)),
            new IpcCommandResponse(7, HardwareCommandResult.Ok(13)),
            new IpcTelemetrySubscribeRequest(TelemetryFields.MonitorAll, 1000),
            new IpcTelemetryTickPush(sample),
            new IpcAmbientLuxSubscribeRequest(true),
            new IpcAmbientLuxPush(float.NaN),
            new IpcUiSurfaceStateNotice(new UiSurfaceState(QuickPanelOpen: true)),
            new IpcEventPush(new OsdRequestedEvent(4, OsdKind.CareOn, "Care", "80%", ChargeBadge.None)),
            new IpcPingRequest(99),
            new IpcPongResponse(99),
            new IpcShutdownRequest("Exit"),
        ];

        using var ms = new MemoryStream();
        foreach (var msg in messages)
            await IpcFrameCodec.WriteFrameAsync(ms, msg);

        ms.Position = 0;
        var decoded = new List<IpcMessage>();
        while (await IpcFrameCodec.ReadFrameAsync(ms) is { } read)
            decoded.Add(read);

        decoded.Should().HaveCount(messages.Length);
        var welcome = decoded.OfType<IpcWelcomeResponse>().Single();
        welcome.InitialSnapshot.Revision.Should().Be(12);
        float.IsNaN(welcome.InitialSnapshot.State.CurrentAmbientLux).Should().BeTrue();
        float.IsNaN(welcome.LatestTelemetry.TempCelsius).Should().BeTrue();
        float.IsPositiveInfinity(welcome.LatestTelemetry.GpuWatts).Should().BeTrue();
        float.IsNegativeInfinity(welcome.LatestTelemetry.BatteryWatts).Should().BeTrue();

        var lux = decoded.OfType<IpcAmbientLuxPush>().Single();
        float.IsNaN(lux.Lux).Should().BeTrue();

        // Zero-length header rejected
        using var zeroStream = new MemoryStream([0, 0, 0, 0]);
        await FluentActions.Awaiting(() => IpcFrameCodec.ReadFrameAsync(zeroStream))
            .Should().ThrowAsync<InvalidDataException>();

        // Oversized (> 256 KiB) header rejected
        byte[] huge = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(huge, IpcConstants.MaxFrameBytes + 1);
        using var hugeStream = new MemoryStream(huge);
        await FluentActions.Awaiting(() => IpcFrameCodec.ReadFrameAsync(hugeStream))
            .Should().ThrowAsync<InvalidDataException>();
    }

    [Fact]
    public void PipeSecurity_GrantsCurrentUserAdminsSystem_AndExcludesEveryoneAndAnonymous()
    {
        var security = IpcConstants.BuildDefaultPipeSecurity();
        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
            .Cast<PipeAccessRule>()
            .ToList();

        var currentSid = WindowsIdentity.GetCurrent().User!;
        var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var everyoneSid = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
        var anonymousSid = new SecurityIdentifier(WellKnownSidType.AnonymousSid, null);

        rules.Should().Contain(r => r.IdentityReference.Equals(currentSid) && r.AccessControlType == AccessControlType.Allow);
        rules.Should().Contain(r => r.IdentityReference.Equals(adminsSid) && r.AccessControlType == AccessControlType.Allow);
        rules.Should().Contain(r => r.IdentityReference.Equals(systemSid) && r.AccessControlType == AccessControlType.Allow);
        rules.Should().NotContain(r => r.IdentityReference.Equals(everyoneSid));
        rules.Should().NotContain(r => r.IdentityReference.Equals(anonymousSid));
    }

    [Fact]
    public async Task NamedPipeIpc_EndToEnd_Handshake_Commands_CoalescedBrightness_Events_SurfaceState_AndShutdown()
    {
        string pipeName = "MiManager.MMHP.Test." + Guid.NewGuid().ToString("N");
        var brightnessWrites = new ConcurrentQueue<int>();
        var firstWriteStarted = new ManualResetEventSlim(false);
        var releaseFirstWrite = new ManualResetEventSlim(false);
        var shutdownReason = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var env = new IsolatedBackendEnv(pct =>
        {
            brightnessWrites.Enqueue(pct);
            if (brightnessWrites.Count == 1)
            {
                firstWriteStarted.Set();
                releaseFirstWrite.Wait(TimeSpan.FromSeconds(5));
            }
        });

        await using var server = new MmhpPipeServer(
            env.Backend,
            pipeName,
            peerValidator: _ => true,
            onShutdownRequested: reason => shutdownReason.TrySetResult(reason));
        server.Start();

        await using var client = new NamedPipeHardwareBackend(pipeName, commandTimeout: TimeSpan.FromSeconds(5));
        var clientEvents = new ConcurrentQueue<BackendEvent>();
        client.EventReceived += clientEvents.Enqueue;

        await client.StartAsync();
        await Task.Delay(350);
        server.LastError.Should().BeNull();
        client.LastError.Should().BeNull();
        await WaitUntilAsync(() => client.IsConnected, TimeSpan.FromSeconds(3));
        await WaitUntilAsync(() => client.CurrentSnapshot.Revision > 0, TimeSpan.FromSeconds(3));

        // 1. Handshake populated snapshot
        client.CurrentSnapshot.Capabilities.HasMifsInterface.Should().BeTrue();

        // 2. Command execution round-trips over pipe and updates revision/snapshot
        var res = await client.ExecuteAsync(new SetPerfModeCommand(PerfMode.Turbo));
        res.Succeeded.Should().BeTrue();
        env.Mifs.SetPerfModeCalls.Should().Contain(PerfMode.Turbo);
        await WaitUntilAsync(() => client.CurrentSnapshot.State.ActivePerfMode == PerfMode.Turbo, TimeSpan.FromSeconds(3));

        // 3. Coalesced brightness burst over pipe
        (await client.ExecuteAsync(new SetUserBrightnessCommand(15))).Succeeded.Should().BeTrue();
        firstWriteStarted.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        for (int pct = 25; pct <= 85; pct += 10)
            (await client.ExecuteAsync(new SetUserBrightnessCommand(pct))).Succeeded.Should().BeTrue();
        releaseFirstWrite.Set();

        await WaitUntilAsync(() => brightnessWrites.LastOrDefault() == 85, TimeSpan.FromSeconds(5));
        await Task.Delay(100);
        brightnessWrites.ToArray()[^1].Should().Be(85);
        brightnessWrites.Count.Should().BeLessThan(8);

        // 4. NotifyUiSurfaceState controls OSD suppression over pipe
        client.NotifyUiSurfaceState(new UiSurfaceState(QuickPanelOpen: false));
        await Task.Delay(80);
        env.Backend.InnerHost.Controller.CareChanged?.Invoke(true);
        await WaitUntilAsync(() => clientEvents.OfType<OsdRequestedEvent>().Any(e => e.Kind == OsdKind.CareOn), TimeSpan.FromSeconds(3));

        while (clientEvents.TryDequeue(out _)) { }
        client.NotifyUiSurfaceState(new UiSurfaceState(QuickPanelOpen: true));
        await Task.Delay(80);
        env.Backend.InnerHost.Controller.CareChanged?.Invoke(false);
        await Task.Delay(120);
        clientEvents.OfType<OsdRequestedEvent>().Should().BeEmpty();

        // 5. Graceful shutdown request
        await client.RequestServerShutdownAsync("TestExit");
        (await shutdownReason.Task.WaitAsync(TimeSpan.FromSeconds(5))).Should().Be("TestExit");
    }

    [Fact]
    public async Task NamedPipeIpc_ReconnectsAutomatically_AndResyncsSnapshotAfterServerRestart()
    {
        string pipeName = "MiManager.MMHP.Reconnect." + Guid.NewGuid().ToString("N");
        using var env1 = new IsolatedBackendEnv();
        var server1 = new MmhpPipeServer(env1.Backend, pipeName, peerValidator: _ => true);
        server1.Start();

        await using var client = new NamedPipeHardwareBackend(pipeName, commandTimeout: TimeSpan.FromSeconds(3));
        await client.StartAsync();
        await Task.Delay(350);
        server1.LastError.Should().BeNull();
        await WaitUntilAsync(() => client.IsConnected, TimeSpan.FromSeconds(3));
        await WaitUntilAsync(() => client.CurrentSnapshot.Revision > 0, TimeSpan.FromSeconds(3));

        (await client.ExecuteAsync(new SetPerfModeCommand(PerfMode.Eco))).Succeeded.Should().BeTrue();
        await WaitUntilAsync(() => client.CurrentSnapshot.State.ActivePerfMode == PerfMode.Eco, TimeSpan.FromSeconds(3));

        // Pump extra revisions on server 1 so server 1's revision is strictly higher than server 2's initial revision
        for (int i = 0; i < 6; i++)
            (await client.ExecuteAsync(new RefreshHardwareStateCommand(false))).Succeeded.Should().BeTrue();
        long revBeforeRestart = client.CurrentSnapshot.Revision;

        // Track DeviceStateStore-style monotonic projection across restart
        long projectedRev = revBeforeRestart;
        PerfMode? projectedMode = client.CurrentSnapshot.State.ActivePerfMode;
        client.EventReceived += evt =>
        {
            if (evt is SnapshotChangedEvent sce && sce.Snapshot.Revision > projectedRev)
            {
                projectedRev = sce.Snapshot.Revision;
                projectedMode = sce.Snapshot.State.ActivePerfMode;
            }
        };

        // Tear down server 1 and verify client detects disconnect
        await server1.DisposeAsync();
        await WaitUntilAsync(() => !client.IsConnected, TimeSpan.FromSeconds(5));

        // Start server 2 (fresh in-memory revision starting at 1) with a different state and verify Welcome resync
        using var env2 = new IsolatedBackendEnv();
        env2.Mifs.SetPerfMode(PerfMode.FullSpeed);
        (await env2.Backend.ExecuteAsync(new RefreshHardwareStateCommand(false))).Succeeded.Should().BeTrue();

        await using var server2 = new MmhpPipeServer(env2.Backend, pipeName, peerValidator: _ => true);
        server2.Start();

        await WaitUntilAsync(
            () => client.IsConnected
                  && client.CurrentSnapshot.State.ActivePerfMode == PerfMode.FullSpeed
                  && projectedMode == PerfMode.FullSpeed
                  && projectedRev > revBeforeRestart,
            TimeSpan.FromSeconds(6));
    }

    [Fact]
    public async Task NamedPipeIpc_ServerHandlerException_ReturnsImmediateFallbackInsteadOfTimingOut()
    {
        string pipeName = "MiManager.MMHP.Fault." + Guid.NewGuid().ToString("N");
        var throwingBackend = new ThrowingHardwareBackend();
        await using var server = new MmhpPipeServer(throwingBackend, pipeName, peerValidator: _ => true);
        server.Start();

        await using var client = new NamedPipeHardwareBackend(pipeName, commandTimeout: TimeSpan.FromSeconds(4));
        await client.StartAsync();
        await WaitUntilAsync(() => client.IsConnected, TimeSpan.FromSeconds(3));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        (await client.ReadTelemetryOnDemandAsync(TelemetryFields.Cpu)).Should().Be(TelemetrySample.Empty);
        (await client.GetBatteryHealthAsync(true)).Should().Be(new BatteryHealthSnapshot(null, null, 0, 0));
        (await client.GetThermalDomainsAsync()).Should().BeEmpty();
        (await client.ReadFirmwareVersionsAsync()).Should().BeEmpty();
        (await client.GetOemServiceAsync("TestSvc")).State.Should().Be(OemServiceState.Unknown);
        sw.Stop();

        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task NamedPipeIpc_DisconnectedBrightnessCommand_ReturnsOperationBusy()
    {
        string pipeName = "MiManager.MMHP.NoSrv." + Guid.NewGuid().ToString("N");
        await using var client = new NamedPipeHardwareBackend(pipeName, commandTimeout: TimeSpan.FromMilliseconds(500));
        var res = await client.ExecuteAsync(new SetUserBrightnessCommand(42));
        res.Succeeded.Should().BeFalse();
        res.ErrorCode.Should().Be(HardwareErrorCode.OperationBusy);
    }

    [Fact]
    public async Task NamedPipeIpc_ProtocolVersionMismatch_DisconnectsCleanly()
    {
        string pipeName = "MiManager.MMHP.Ver." + Guid.NewGuid().ToString("N");
        using var env = new IsolatedBackendEnv();
        await using var server = new MmhpPipeServer(env.Backend, pipeName, peerValidator: _ => true);
        server.Start();

        using var rawClient = new System.IO.Pipes.NamedPipeClientStream(".", pipeName, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
        await rawClient.ConnectAsync(2000);
        await IpcFrameCodec.WriteFrameAsync(rawClient, new IpcHelloRequest(IpcConstants.ProtocolVersion + 99, "0.0.0"), CancellationToken.None);

        var reply = await IpcFrameCodec.ReadFrameAsync(rawClient, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));
        reply.Should().BeNull();
    }

    [Fact]
    public void Phase4ManifestsAndHardwareProject_EnforcePrivilegeAndZeroWinUiBoundaries()
    {
        string root = FindRepoRoot();

        // GUI manifest must be asInvoker (Medium IL)
        var guiManifest = XDocument.Load(Path.Combine(root, "src", "XiControl.WinUI", "app.manifest"));
        guiManifest.Descendants()
            .First(e => e.Name.LocalName == "requestedExecutionLevel")
            .Attribute("level")!.Value.Should().Be("asInvoker");

        // MMHP manifest must be requireAdministrator (High IL)
        var hwManifest = XDocument.Load(Path.Combine(root, "src", "MiManager.Hardware", "app.manifest"));
        hwManifest.Descendants()
            .First(e => e.Name.LocalName == "requestedExecutionLevel")
            .Attribute("level")!.Value.Should().Be("requireAdministrator");

        // MMHP project must have zero WinUI / WindowsAppSDK references
        string hwCsproj = File.ReadAllText(Path.Combine(root, "src", "MiManager.Hardware", "MiManager.Hardware.csproj"));
        hwCsproj.Should().NotContain("WindowsAppSDK");
        hwCsproj.Should().NotContain("UseWinUI");

        // MMHP program must have zero outbound HttpClient usage
        string hwProgram = File.ReadAllText(Path.Combine(root, "src", "MiManager.Hardware", "Program.cs"));
        hwProgram.Should().NotContain("HttpClient");

        // GUI App.xaml.cs must keep --inproc-elevated diagnostic escape hatch via InProcElevatedArg
        string guiProgram = File.ReadAllText(Path.Combine(root, "src", "XiControl.WinUI", "Program.cs"));
        guiProgram.Should().Contain("InProcElevatedArg");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(20);
        }
        condition().Should().BeTrue($"condition was not met within {timeout.TotalSeconds:0.0}s");
    }

    private sealed class IsolatedBackendEnv : IDisposable
    {
        private readonly string _dir;

        public FakeMifsClient Mifs { get; } = new();
        public FakePowerEvents Power { get; } = new();
        public FakeDisplayEvents Display { get; } = new();
        public InProcessHardwareBackend Backend { get; }

        public IsolatedBackendEnv(Action<int>? setUserBrightnessOverride = null)
        {
            _dir = Path.Combine(Path.GetTempPath(), "MiMgr_Phase4_Ipc_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);

            var fork = ForkConfig.LoadFrom(Path.Combine(_dir, "extensions.json"));
            var uiPrefs = new UiPreferencesService(fork);
            var featureStore = new BackendFeatureStore(Path.Combine(_dir, BackendFeatureStore.FileName));
            string journalPath = Path.Combine(_dir, "local", "system-recovery.json");

            Backend = new InProcessHardwareBackend(
                uiPrefs,
                featureStore: featureStore,
                configDir: _dir,
                recoveryJournalPath: journalPath,
                mifsOverride: Mifs,
                powerEventsOverride: Power,
                displayEventsOverride: Display,
                setUserBrightnessOverride: setUserBrightnessOverride ?? (_ => { }),
                getBrightnessOverride: () => 50);
        }

        public void Dispose()
        {
            Backend.Dispose();
            try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class FakeMifsClient : IMifsClient
    {
        private readonly object _lock = new();
        private PerfMode _mode = PerfMode.Balance;
        private int _chargeLimit = 100;
        public List<PerfMode> SetPerfModeCalls { get; } = [];

        public PerfMode? GetPerfMode() { lock (_lock) return _mode; }
        public bool SetPerfMode(PerfMode mode) { lock (_lock) { _mode = mode; SetPerfModeCalls.Add(mode); return true; } }
        public int? GetChargeLimit() { lock (_lock) return _chargeLimit; }
        public bool SetChargeLimit(int percent, bool resetFirst = true) { lock (_lock) { _chargeLimit = percent; return true; } }
        public bool? IsChargeLimitSupported() => true;
        public int GetAdapterWatts() => 100;
        public int? GetBatteryHealth() => 95;
        public void Dispose() { }
    }

    private sealed class FakePowerEvents : IPowerEvents
    {
#pragma warning disable CS0067
        public event Action<PowerModes>? PowerModeChanged;
        public event Action? SessionEnding;
#pragma warning restore CS0067
        public bool IsOnline { get; set; } = true;
        public float BatteryLifePercent { get; set; } = 0.8f;
        public void Dispose() { }
    }

    private sealed class FakeDisplayEvents : IDisplayEvents
    {
#pragma warning disable CS0067
        public event Action? DisplaySettingsChanged;
#pragma warning restore CS0067
    }

    private sealed class ThrowingHardwareBackend : IHardwareBackend
    {
#pragma warning disable CS0067
        public event Action<BackendEvent>? EventReceived;
#pragma warning restore CS0067
        public BackendSnapshot CurrentSnapshot => BackendSnapshot.Empty;
        public TelemetrySample LatestTelemetrySample => TelemetrySample.Empty;
        public Task StartAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask<HardwareCommandResult> ExecuteAsync(HardwareCommand command, CancellationToken ct = default) =>
            throw new InvalidOperationException("Simulated backend fault");
        public IDisposable SubscribeTelemetry(string consumerName, TelemetryFields fields, TimeSpan interval, Action<TelemetrySample> onSample) =>
            new EmptyDisposable();
        public ValueTask<TelemetrySample> ReadTelemetryOnDemandAsync(TelemetryFields fields, CancellationToken ct = default) =>
            throw new InvalidOperationException("Simulated telemetry fault");
        public IDisposable SubscribeAmbientLux(string consumerName, Action<float> onLux) =>
            new EmptyDisposable();
        public ValueTask<BatteryHealthSnapshot> GetBatteryHealthAsync(bool forceRefresh = false, CancellationToken ct = default) =>
            throw new InvalidOperationException("Simulated battery fault");
        public ValueTask<IReadOnlyList<ThermalDomainSnapshot>> GetThermalDomainsAsync(CancellationToken ct = default) =>
            throw new InvalidOperationException("Simulated thermal fault");
        public ValueTask<IReadOnlyDictionary<string, string>> ReadFirmwareVersionsAsync(CancellationToken ct = default) =>
            throw new InvalidOperationException("Simulated firmware fault");
        public ValueTask<OemServiceSnapshot> GetOemServiceAsync(string serviceName, CancellationToken ct = default) =>
            throw new InvalidOperationException("Simulated OEM fault");
        public void NotifyUiSurfaceState(UiSurfaceState state) { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public void Dispose() { }

        private sealed class EmptyDisposable : IDisposable { public void Dispose() { } }
    }
}

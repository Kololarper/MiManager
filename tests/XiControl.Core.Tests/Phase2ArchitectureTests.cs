using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.RegularExpressions;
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

public sealed class Phase2ArchitectureTests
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
        throw new DirectoryNotFoundException("Could not locate repository root containing src/XiControl.Core/XiControl.Core.csproj.");
    }

    private static string StripComments(string source)
    {
        // Remove block comments and single-line comments while preserving string literals naively.
        var withoutBlock = Regex.Replace(source, @"/\*[\s\S]*?\*/", " ");
        return Regex.Replace(withoutBlock, @"//[^\r\n]*", " ");
    }

    [Fact]
    public void CoreProject_DoesNotGrantInternalsVisibleTo_WinUiOrMiManager()
    {
        string csprojPath = Path.Combine(FindRepoRoot(), "src", "XiControl.Core", "XiControl.Core.csproj");
        var doc = XDocument.Load(csprojPath);
        var targets = doc.Descendants()
            .Where(e => e.Name.LocalName == "InternalsVisibleTo")
            .Select(e => e.Attribute("Include")?.Value ?? "")
            .ToList();

        targets.Should().NotBeEmpty();
        targets.Should().NotContain(t => string.Equals(t, "XiControl.WinUI", StringComparison.OrdinalIgnoreCase));
        targets.Should().NotContain(t => string.Equals(t, "MiManager", StringComparison.OrdinalIgnoreCase));
        targets.Should().NotContain(t => string.Equals(t, "XiControl", StringComparison.OrdinalIgnoreCase));
        targets.Should().OnlyContain(t => t.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void WinUiSourceFiles_NeverReferenceForbiddenBackendConfigOrHardwareTypes()
    {
        string winUiDir = Path.Combine(FindRepoRoot(), "src", "XiControl.WinUI");
        var forbiddenTypes = new[]
        {
            "XiControlHost",
            "AppConfig",
            "ForkConfig",
            "MifsClient",
            "IMifsClient",
            "AppController",
            "HidNodeToggle",
            "TouchpadControl",
            "TouchscreenControl",
            "TouchpadHaptics",
            "EnergySaverSync",
            "TouchpadPinchWatcher",
            "SystemStateRecoveryJournal",
            "AtomicConfigStore",
            "UnifiedTelemetryHub",
            "DeviceStateService",
            "BackendFeatureStore",
            "InProcessHardwareBackend",
            "SettingsActions",
        };

        var forbiddenPattern = new Regex(
            @"(?<!\.)\b(" + string.Join("|", forbiddenTypes) + @")\b",
            RegexOptions.Compiled);
        var factoryPattern = new Regex(@"\bHardwareBackendFactory\b", RegexOptions.Compiled);

        var violations = new List<string>();
        var factoryFiles = new List<string>();

        foreach (string file in Directory.EnumerateFiles(winUiDir, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string code = StripComments(File.ReadAllText(file));
            string rel = Path.GetRelativePath(winUiDir, file);

            foreach (Match m in forbiddenPattern.Matches(code))
                violations.Add($"{rel}: forbidden reference '{m.Value}'");

            if (factoryPattern.IsMatch(code))
                factoryFiles.Add(rel);
        }

        violations.Should().BeEmpty();
        factoryFiles.Should().Equal("App.xaml.cs");
    }

    [Fact]
    public void ContractFiles_NeverReferenceMutableHostOrHardwareClasses()
    {
        string contractsDir = Path.Combine(FindRepoRoot(), "src", "XiControl.Core", "Contracts");
        var forbidden = new[]
        {
            "XiControlHost",
            "AppConfig",
            "ForkConfig",
            "AppController",
            "MifsClient",
            "IMifsClient",
            "InProcessHardwareBackend",
            "UnifiedTelemetryHub",
        };

        var pattern = new Regex(
            @"(?<!\.)\b(" + string.Join("|", forbidden) + @")\b",
            RegexOptions.Compiled);

        var violations = new List<string>();
        foreach (string file in Directory.EnumerateFiles(contractsDir, "*.cs", SearchOption.AllDirectories))
        {
            if (string.Equals(Path.GetFileName(file), "HardwareBackendFactory.cs", StringComparison.OrdinalIgnoreCase))
                continue;

            string code = StripComments(File.ReadAllText(file));
            string rel = Path.GetRelativePath(contractsDir, file);

            foreach (Match m in pattern.Matches(code))
                violations.Add($"{rel}: forbidden reference '{m.Value}'");
        }

        violations.Should().BeEmpty();
    }

    [Fact]
    public void ContractJsonContext_RoundTripsSnapshotsCommandsResultsEventsAndTelemetryWithNaN()
    {
        var ctx = ContractJsonContext.Default;

        var sample = new TelemetrySample
        {
            SampleTickMs = 123456,
            SampledFields = TelemetryFields.BatteryPower | TelemetryFields.Cpu | TelemetryFields.Gpu | TelemetryFields.Temp,
            BatteryWatts = float.NegativeInfinity,
            EffectivePowerWatts = 14.5f,
            GpuWatts = float.PositiveInfinity,
            CpuPercent = 37.5f,
            TempPresent = true,
            TempCelsius = float.NaN,
            TempSource = TempSource.Dptf,
        };

        string sampleJson = JsonSerializer.Serialize(sample, ctx.TelemetrySample);
        var sampleBack = JsonSerializer.Deserialize(sampleJson, ctx.TelemetrySample);
        sampleBack.SampleTickMs.Should().Be(123456);
        sampleBack.EffectivePowerWatts.Should().Be(14.5f);
        float.IsNaN(sampleBack.TempCelsius).Should().BeTrue();
        float.IsPositiveInfinity(sampleBack.GpuWatts).Should().BeTrue();
        float.IsNegativeInfinity(sampleBack.BatteryWatts).Should().BeTrue();

        var snap = new BackendSnapshot(
            Revision: 42,
            Capabilities: CapabilitiesSnapshot.Empty with { HasMifsInterface = true, ProductCode = "TM2424" },
            State: HardwareStateSnapshot.Empty with
            {
                ActivePerfMode = PerfMode.Balance,
                CurrentAmbientLux = float.NaN,
                IsAcOnline = true,
                BatteryPercent = 78,
            },
            Config: HardwareConfigSnapshot.Empty with
            {
                ChargeCareEnabled = true,
                CareLimitPercent = 80,
                StartStrategy = StartStrategy.Profiles,
                OsdPosition = OsdPosition.Bottom,
                BrightnessCurveAc = [new BrightnessCurvePointDto(10f, 35), new BrightnessCurvePointDto(500f, 90)],
            });

        string snapJson = JsonSerializer.Serialize(snap, ctx.BackendSnapshot);
        var snapBack = JsonSerializer.Deserialize(snapJson, ctx.BackendSnapshot);
        snapBack.Should().NotBeNull();
        snapBack!.Revision.Should().Be(42);
        snapBack.Capabilities.ProductCode.Should().Be("TM2424");
        snapBack.State.ActivePerfMode.Should().Be(PerfMode.Balance);
        float.IsNaN(snapBack.State.CurrentAmbientLux).Should().BeTrue();
        snapBack.Config.StartStrategy.Should().Be(StartStrategy.Profiles);
        snapBack.Config.BrightnessCurveAc.Should().HaveCount(2);

        HardwareCommand[] commands =
        [
            new SetPerfModeCommand(PerfMode.Turbo),
            new SetUserBrightnessCommand(65),
            new SetStartStrategyCommand(StartStrategy.Restore),
            new SetOsdPreferencesCommand(Position: OsdPosition.TopRight, DurationMs: 2200, TransparencyPercent: 30),
        ];

        foreach (var cmd in commands)
        {
            string json = JsonSerializer.Serialize(cmd, ctx.HardwareCommand);
            var back = JsonSerializer.Deserialize(json, ctx.HardwareCommand);
            back.Should().Be(cmd);
        }

        var result = HardwareCommandResult.Fail(HardwareErrorCode.FirmwareRejected, 99, "rejected");
        string resJson = JsonSerializer.Serialize(result, ctx.HardwareCommandResult);
        var resBack = JsonSerializer.Deserialize(resJson, ctx.HardwareCommandResult);
        resBack.Should().Be(result);

        BackendEvent[] events =
        [
            new SnapshotChangedEvent(7, snap, SnapshotChangeFlags.State | SnapshotChangeFlags.Config),
            new OsdRequestedEvent(8, OsdKind.CareOn, "Battery Care", "80%", ChargeBadge.Slow),
            new TrayIconChangedEvent(9, PerfMode.Eco, LightTaskbar: true),
            new ShellActionRequestedEvent(10, ShellActionKind.OpenSettingsRoute, Route: "settings.tab.power"),
        ];

        foreach (var evt in events)
        {
            string json = JsonSerializer.Serialize(evt, ctx.BackendEvent);
            var back = JsonSerializer.Deserialize(json, ctx.BackendEvent);
            back.Should().NotBeNull();
            back!.SequenceId.Should().Be(evt.SequenceId);
            back.GetType().Should().Be(evt.GetType());
        }
    }

    [Fact]
    public async Task InProcessHardwareBackend_ExecutesCommandsInFifoOrder_AndPublishesMonotonicSnapshotRevisions()
    {
        using var env = new IsolatedBackendEnv();

        var seenRevisions = new ConcurrentQueue<long>();
        env.Backend.EventReceived += evt =>
        {
            if (evt is SnapshotChangedEvent sce)
                seenRevisions.Enqueue(sce.Snapshot.Revision);
        };

        long initialRev = env.Backend.CurrentSnapshot.Revision;

        var modeSequence = new[] { PerfMode.Eco, PerfMode.Quiet, PerfMode.Balance, PerfMode.Turbo };
        var tasks = modeSequence.Select(m => env.Backend.ExecuteAsync(new SetPerfModeCommand(m)).AsTask()).ToArray();
        var results = await Task.WhenAll(tasks);

        results.Should().OnlyContain(r => r.Succeeded);
        env.Mifs.SetPerfModeCalls.Should().Equal(modeSequence);
        env.Backend.CurrentSnapshot.State.ActivePerfMode.Should().Be(PerfMode.Turbo);
        env.Backend.CurrentSnapshot.Revision.Should().BeGreaterThan(initialRev);

        var revList = seenRevisions.ToArray();
        revList.Should().NotBeEmpty();
        for (int i = 1; i < revList.Length; i++)
            revList[i].Should().BeGreaterThan(revList[i - 1]);
    }

    [Fact]
    public async Task InProcessHardwareBackend_CoalescesBrightnessBursts_WithoutMarkingBrightnessOwn()
    {
        var writes = new ConcurrentQueue<int>();
        var firstWriteStarted = new ManualResetEventSlim(false);
        var releaseFirstWrite = new ManualResetEventSlim(false);

        using var env = new IsolatedBackendEnv(setUserBrightnessOverride: pct =>
        {
            writes.Enqueue(pct);
            if (writes.Count == 1)
            {
                firstWriteStarted.Set();
                releaseFirstWrite.Wait(TimeSpan.FromSeconds(5));
            }
        });

        // Confirm default production path uses Brightness.SetAsUser (not an own/ALS write marker).
        string backendSrc = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "XiControl.Core", "Backend", "InProcessHardwareBackend.cs"));
        backendSrc.Should().Contain("Brightness.SetAsUser");
        backendSrc.Should().NotContain("MarkOwn");
        backendSrc.Should().NotContain("SetOwn");

        // Trigger first write and hold writer busy so subsequent burst coalesces to the latest value.
        (await env.Backend.ExecuteAsync(new SetUserBrightnessCommand(10))).Succeeded.Should().BeTrue();
        firstWriteStarted.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();

        for (int pct = 20; pct <= 80; pct += 10)
            (await env.Backend.ExecuteAsync(new SetUserBrightnessCommand(pct))).Succeeded.Should().BeTrue();

        releaseFirstWrite.Set();

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline && env.Backend.CurrentSnapshot.State.ScreenBrightnessPercent != 80)
            await Task.Delay(15);

        await Task.Delay(100);

        var recorded = writes.ToArray();
        recorded.Should().NotBeEmpty();
        recorded[^1].Should().Be(80);
        recorded.Length.Should().BeLessThan(8);
        env.Backend.CurrentSnapshot.State.ScreenBrightnessPercent.Should().Be(80);
    }

    [Fact]
    public void BackendFeatureStore_ImportsLegacyEnergySaverAndPinchFlagsOnce_FromForkConfig()
    {
        string dir = Path.Combine(Path.GetTempPath(), "MiMgr_Phase2_FeatureStore_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string forkPath = Path.Combine(dir, "extensions.json");
            string backendPath = Path.Combine(dir, BackendFeatureStore.FileName);

            var legacyFork = ForkConfig.LoadFrom(forkPath);
            legacyFork.EnergySaverEcoSync = false;
            legacyFork.FiveFingerPinchScreenshot = false;
            legacyFork.Save();

            var store = new BackendFeatureStore(backendPath);
            store.ImportFromLegacyForkConfigIfNeeded(legacyFork).Should().BeTrue();
            File.Exists(backendPath).Should().BeTrue();
            store.EnergySaverEcoSync.Should().BeFalse();
            store.FiveFingerPinchScreenshot.Should().BeFalse();

            // Mutate legacy ForkConfig afterwards and reload BackendFeatureStore: must NOT overwrite.
            legacyFork.EnergySaverEcoSync = true;
            legacyFork.FiveFingerPinchScreenshot = true;
            legacyFork.Save();

            var reloaded = new BackendFeatureStore(backendPath);
            reloaded.ImportFromLegacyForkConfigIfNeeded(legacyFork).Should().BeFalse();
            reloaded.EnergySaverEcoSync.Should().BeFalse();
            reloaded.FiveFingerPinchScreenshot.Should().BeFalse();
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void InProcessHardwareBackend_NotifyUiSurfaceState_ControlsOsdSuppression()
    {
        using var env = new IsolatedBackendEnv();

        var events = new ConcurrentQueue<BackendEvent>();
        env.Backend.EventReceived += events.Enqueue;

        // With Quick Panel closed, CareChanged should emit an OsdRequestedEvent.
        env.Backend.NotifyUiSurfaceState(new UiSurfaceState(QuickPanelOpen: false));
        env.Backend.InnerHost.Controller.CareChanged?.Invoke(true);

        events.OfType<OsdRequestedEvent>().Should().ContainSingle(e => e.Kind == OsdKind.CareOn);

        // Drain and mark Quick Panel open: CareChanged must suppress OSD and emit SnapshotChangedEvent instead.
        while (events.TryDequeue(out _)) { }
        env.Backend.NotifyUiSurfaceState(new UiSurfaceState(QuickPanelOpen: true));
        env.Backend.InnerHost.Controller.CareChanged?.Invoke(false);

        events.OfType<OsdRequestedEvent>().Should().BeEmpty();
        events.OfType<SnapshotChangedEvent>().Should().NotBeEmpty();
    }

    [Fact]
    public void UiPreferencesService_SerializesAllGuiPreferenceMutations_AndCachesLanguage()
    {
        string dir = Path.Combine(Path.GetTempPath(), "MiMgr_Phase2_UiPrefs_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string forkPath = Path.Combine(dir, "extensions.json");
            var prefs = new UiPreferencesService(ForkConfig.LoadFrom(forkPath));

            int changedCount = 0;
            UiPreferencesSnapshot? last = null;
            prefs.Changed += snap =>
            {
                Interlocked.Increment(ref changedCount);
                last = snap;
            };

            prefs.SetAppTheme("dark");
            prefs.SetQuickPanelModules(["perf", "care", "brightness"]);
            prefs.SetHomeCards(["hero", "power"]);
            prefs.SetQuickShareTileVisible(false);
            prefs.SetQuickShareProvider("samsung");
            prefs.SetMonitorPosition(120, 240);
            prefs.SetMonitorView("compact");
            prefs.SetMonitorCompactMetric("cpu");
            prefs.SetCachedLanguage("fr");

            changedCount.Should().Be(9);
            last.Should().NotBeNull();
            last!.AppTheme.Should().Be("dark");
            last.QuickPanelModules!.Value.Should().Equal("perf", "care", "brightness");
            last.HomeCards!.Value.Should().Equal("hero", "power");
            last.QuickShareTileVisible.Should().BeFalse();
            last.QuickShareProvider.Should().Be("samsung");
            last.MonitorPosition.Should().Be((120, 240));
            last.MonitorView.Should().Be("power");
            last.MonitorCompactMetric.Should().Be("cpu");
            last.CachedLanguage.Should().Be("fr");

            // ReadCachedLanguageOrDefault reads the cached value directly from extensions.json without loading full config.
            UiPreferencesService.ReadCachedLanguageOrDefault(dir).Should().Be("fr");

            // Verify persisted reload matches snapshot.
            var reloaded = new UiPreferencesService(ForkConfig.LoadFrom(forkPath)).Current;
            reloaded.AppTheme.Should().Be("dark");
            reloaded.CachedLanguage.Should().Be("fr");
            reloaded.MonitorPosition.Should().Be((120, 240));
            reloaded.MonitorView.Should().Be("power");
            reloaded.QuickShareProvider.Should().Be("samsung");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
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
            _dir = Path.Combine(Path.GetTempPath(), "MiMgr_Phase2_Backend_" + Guid.NewGuid().ToString("N"));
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

        public bool SetPerfMode(PerfMode mode)
        {
            lock (_lock)
            {
                _mode = mode;
                SetPerfModeCalls.Add(mode);
                return true;
            }
        }

        public int? GetChargeLimit() { lock (_lock) return _chargeLimit; }

        public bool SetChargeLimit(int percent, bool resetFirst = true)
        {
            lock (_lock) { _chargeLimit = percent; return true; }
        }

        public bool? IsChargeLimitSupported() => true;
        public int GetAdapterWatts() => 100;
        public int? GetBatteryHealth() => 95;
        public void Dispose() { }
    }

    private sealed class FakePowerEvents : IPowerEvents
    {
        public event Action<PowerModes>? PowerModeChanged;
        public event Action? SessionEnding;
        public bool IsOnline { get; set; } = true;
        public float BatteryLifePercent { get; set; } = 0.8f;

        public void RaisePowerMode(PowerModes mode) => PowerModeChanged?.Invoke(mode);
        public void RaiseSessionEnding() => SessionEnding?.Invoke();
        public void Dispose() { }
    }

    private sealed class FakeDisplayEvents : IDisplayEvents
    {
        public event Action? DisplaySettingsChanged;
        public void RaiseDisplayChanged() => DisplaySettingsChanged?.Invoke();
    }
}

using FluentAssertions;
using Microsoft.Win32;
using XiControl.Config;
using XiControl.Extensions;
using XiControl.Host;
using XiControl.SystemIntegration;
using Xunit;

namespace XiControl.Tests;

public sealed class Phase1ArchitectureTests
{
    [Fact]
    public void AtomicConfigStore_SavesAtomically_AndQuarantinesCorruptJsonBeforeResetting()
    {
        string dir = Path.Combine(Path.GetTempPath(), "MiMgr_Phase1_Atomic_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var journal = new SystemStateRecoveryJournal(Path.Combine(dir, "local", "system-recovery.json"));
            var store = new AtomicConfigStore(dir, journal);

            var cfg = store.Load();
            cfg.ChargeCare = true;
            cfg.CareLimitPercent = 70;
            cfg.Save();

            File.Exists(store.FilePath).Should().BeTrue();
            Directory.GetFiles(dir, "*.tmp").Should().BeEmpty();

            var reloaded = store.Load();
            reloaded.ChargeCare.Should().BeTrue();
            reloaded.CareLimitPercent.Should().Be(70);

            // Write corrupt JSON and verify quarantine preserves exact broken payload
            const string brokenPayload = "{ \"ChargeCare\": true, \"CareLimitPercent\": ";
            File.WriteAllText(store.FilePath, brokenPayload);

            var recovered = store.Load();
            recovered.ChargeCare.Should().BeFalse();
            store.LastQuarantinedFilePath.Should().NotBeNullOrWhiteSpace();
            File.Exists(store.LastQuarantinedFilePath!).Should().BeTrue();
            File.ReadAllText(store.LastQuarantinedFilePath!).Should().Be(brokenPayload);
            Path.GetFileName(store.LastQuarantinedFilePath!).Should().StartWith("config.corrupt.");

            // Subsequent save writes a fresh valid config.json while keeping quarantine intact
            recovered.Save();
            File.Exists(store.FilePath).Should().BeTrue();
            File.Exists(store.LastQuarantinedFilePath!).Should().BeTrue();
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void ForkConfig_QuarantinesCorruptJson_WithoutQuarantiningWhitespaceEmptyFile()
    {
        string dir = Path.Combine(Path.GetTempPath(), "MiMgr_Phase1_ForkQuarantine_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string emptyPath = Path.Combine(dir, "empty.json");
            File.WriteAllText(emptyPath, "  \r\n ");
            var fromEmpty = ForkConfig.LoadFrom(emptyPath);
            fromEmpty.LastQuarantinedFilePath.Should().BeNull();
            Directory.GetFiles(dir, "empty.corrupt.*.json").Should().BeEmpty();

            string corruptPath = Path.Combine(dir, "extensions.json");
            const string broken = "{ \"AppTheme\": \"dark\", [BROKEN]";
            File.WriteAllText(corruptPath, broken);

            var fromCorrupt = ForkConfig.LoadFrom(corruptPath);
            fromCorrupt.AppTheme.Should().Be("system");
            fromCorrupt.LastQuarantinedFilePath.Should().NotBeNullOrWhiteSpace();
            File.Exists(fromCorrupt.LastQuarantinedFilePath!).Should().BeTrue();
            File.ReadAllText(fromCorrupt.LastQuarantinedFilePath!).Should().Be(broken);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void SystemStateRecoveryJournal_MigratesLegacyEnergySaverFile_TracksAllDomains_AndHydratesResetConfig()
    {
        string dir = Path.Combine(Path.GetTempPath(), "MiMgr_Phase1_Recovery_" + Guid.NewGuid().ToString("N"));
        string roamingDir = Path.Combine(dir, "Roaming");
        string localDir = Path.Combine(dir, "Local");
        Directory.CreateDirectory(roamingDir);
        Directory.CreateDirectory(localDir);

        string legacyEsPath = Path.Combine(localDir, "energy-saver-recovery.json");
        string journalPath = Path.Combine(localDir, "system-recovery.json");

        try
        {
            // 1. Seed legacy 0.3.1 energy-saver-recovery.json
            var esScheme = Guid.NewGuid();
            new FileEnergySaverRecoveryStore(legacyEsPath).Save(new EnergySaverRecoveryState
            {
                SchemeGuid = esScheme,
                OriginalDcThreshold = 25,
                OriginalAcThreshold = 0,
                ForcedActive = true,
            });

            // 2. Initializing SystemStateRecoveryJournal migrates legacy file automatically
            var journal = new SystemStateRecoveryJournal(journalPath, legacyEsPath);
            File.Exists(legacyEsPath).Should().BeFalse();
            File.Exists(journalPath).Should().BeTrue();

            var migratedEs = journal.LoadEnergySaver();
            migratedEs.Should().NotBeNull();
            migratedEs!.SchemeGuid.Should().Be(esScheme);
            migratedEs.OriginalDcThreshold.Should().Be(25);
            migratedEs.ForcedActive.Should().BeTrue();

            // 3. Mutate all tracked OS/hardware domains via AppConfig + AtomicConfigStore
            var store = new AtomicConfigStore(roamingDir, journal);
            var cfg = store.Load();
            var lidScheme = Guid.NewGuid();
            cfg.Awake = true;
            cfg.AwakeSavedLidAc = 1; // Sleep
            cfg.AwakeSavedLidScheme = lidScheme;
            cfg.TouchpadDeviceId = @"ACPI\VEN_ELAN&DEV_06FA\1";
            cfg.TouchpadPersistOff = true;
            cfg.TouchscreenDeviceId = @"HID\VID_04F3&PID_2F2A\2";
            cfg.TouchscreenSoftOff = true;
            cfg.TouchpadDeadZone = true;
            cfg.TouchpadEdgeSliders = true;
            cfg.OemServiceStartTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["MiDeviceService"] = "DelayedAuto",
            };
            cfg.Save();
            journal.RecordOemServiceTransition("MiDeviceService", enabled: false, cfg.OemServiceStartTypes);

            var snap = journal.LoadSnapshot();
            snap.AwakeLid.Should().NotBeNull();
            snap.AwakeLid!.OriginalLidAc.Should().Be(1);
            snap.AwakeLid.SchemeGuid.Should().Be(lidScheme);
            snap.Touchpad!.PersistOff.Should().BeTrue();
            snap.Touchscreen!.SoftOff.Should().BeTrue();
            snap.SuperCurtains!.BottomDeadZoneActive.Should().BeTrue();
            snap.SuperCurtains.EdgeCurtainsActive.Should().BeTrue();
            snap.OemServices!.DisabledByUs.Should().Contain("MiDeviceService");
            snap.OemServices.OriginalStartTypes["MiDeviceService"].Should().Be("DelayedAuto");

            // 4. Simulate abnormal kill + deletion of config.json (e.g. crash + manual config wipe)
            File.Delete(store.FilePath);
            var freshCfg = new AtomicConfigStore(roamingDir).Load(); // fresh defaults before hydration
            freshCfg.AwakeSavedLidAc.Should().BeNull();
            freshCfg.TouchpadPersistOff.Should().BeFalse();
            freshCfg.TouchpadDeadZone.Should().BeFalse();
            freshCfg.TouchpadEdgeSliders.Should().BeFalse();

            bool cleanedBottom = false, cleanedEdges = false;
            bool hydrated = journal.HydrateConfigForStartupRecovery(
                freshCfg,
                cleanOrphanedSuperCurtains: (b, e) => { cleanedBottom = b; cleanedEdges = e; return true; });

            hydrated.Should().BeTrue();
            freshCfg.AwakeSavedLidAc.Should().Be(1);
            freshCfg.AwakeSavedLidScheme.Should().Be(lidScheme);
            freshCfg.TouchpadDeviceId.Should().Be(@"ACPI\VEN_ELAN&DEV_06FA\1");
            freshCfg.TouchpadPersistOff.Should().BeTrue();
            freshCfg.TouchscreenDeviceId.Should().Be(@"HID\VID_04F3&PID_2F2A\2");
            freshCfg.TouchscreenSoftOff.Should().BeTrue();
            freshCfg.OemServiceStartTypes.Should().ContainKey("MiDeviceService").WhoseValue.Should().Be("DelayedAuto");
            cleanedBottom.Should().BeTrue();
            cleanedEdges.Should().BeTrue();

            // 5. Once all domains return to clean state, system-recovery.json deletes itself cleanly
            journal.Clear(); // EnergySaver restored
            freshCfg.AwakeSavedLidAc = null;
            freshCfg.AwakeSavedLidScheme = null;
            freshCfg.TouchpadPersistOff = false;
            freshCfg.TouchscreenSoftOff = false;
            freshCfg.OemServiceStartTypes = null;
            journal.RecordOemServiceTransition("MiDeviceService", enabled: true, configuredStartTypes: null);
            journal.SaveSnapshot(journal.LoadSnapshot() with { OemServices = null });
            journal.SyncFromAppConfig(freshCfg);

            File.Exists(journalPath).Should().BeFalse();
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void UnifiedTelemetryHub_GatesByFieldMask_CoalescesSubscribers_WarmsUpDeltas_AndSuspendsToZeroHz()
    {
        long nowMs = 10_000;
        var sensors = new FakeSensorBackend();
        var powerEvents = new ControllablePowerEvents();

        using var hub = new UnifiedTelemetryHub(
            sensors,
            powerEvents,
            clock: () => nowMs,
            autoScheduleTimer: false,
            listenSystemSessionSwitch: false);

        // 0. Initially 0 subscribers -> 0 Hz
        hub.IsPolling.Should().BeFalse();
        hub.SubscriberCount.Should().Be(0);
        hub.ActiveFieldsMask.Should().Be(TelemetryFields.None);
        hub.RunDueTick();
        sensors.TotalSensorCalls.Should().Be(0);

        // 1. Subscribe TrayMetricIcon (Power only, 5000 ms) -> queries ONLY BatteryPower, 0 GPU/NPU/Temp/Adapter calls
        var traySamples = new List<TelemetrySnapshot>();
        var traySub = hub.Subscribe(
            "TrayMetric",
            TelemetryFields.BatteryPower | TelemetryFields.PowerCpuFallback,
            intervalMs: 5000,
            s => traySamples.Add(s));

        hub.IsPolling.Should().BeTrue();
        hub.ActiveFieldsMask.Should().Be(TelemetryFields.BatteryPower | TelemetryFields.PowerCpuFallback);

        hub.RunDueTick();
        traySamples.Should().HaveCount(1);
        traySamples[0].EffectivePowerWatts.Should().Be(-14.5f);
        traySamples[0].PowerFromCpuPackage.Should().BeFalse();
        sensors.PowerReads.Should().Be(1);
        sensors.CpuPkgReads.Should().Be(0);
        sensors.GpuReads.Should().Be(0);
        sensors.NpuReads.Should().Be(0);
        sensors.TempReads.Should().Be(0);
        sensors.AdapterReads.Should().Be(0);

        // 2. Add MonitorWindow (MonitorAll, 1000 ms) at t=11_000 -> primes delta sensors, schedules 250 ms warm-up
        nowMs = 11_000;
        var monitorSamples = new List<TelemetrySnapshot>();
        var monitorSub = hub.Subscribe(
            "Monitor",
            TelemetryFields.MonitorAll,
            intervalMs: 1000,
            s => monitorSamples.Add(s));

        hub.RunDueTick();
        monitorSamples.Should().HaveCount(1);
        float.IsNaN(monitorSamples[0].CpuPercent).Should().BeTrue("first delta read primes baseline");
        traySamples.Should().HaveCount(1, "TrayMetric is not due until t=15_000");

        // At +250 ms warm-up tick, Monitor gets primed live CPU/GPU/NPU percentages immediately!
        nowMs = 11_250;
        hub.RunDueTick();
        monitorSamples.Should().HaveCount(2);
        monitorSamples[1].CpuPercent.Should().Be(28f);
        monitorSamples[1].GpuPercent.Should().Be(19f);
        monitorSamples[1].NpuPercent.Should().Be(7f);

        // On-demand ReadLiveTelemetry within 1200 ms reuses fresh cached snapshot with 0 extra sensor calls!
        int beforeCalls = sensors.TotalSensorCalls;
        nowMs = 11_600;
        var cached = hub.ReadOnDemand(TelemetryFields.QuickPanelStats);
        cached.CpuPercent.Should().Be(28f);
        sensors.TotalSensorCalls.Should().Be(beforeCalls);

        // 3. Session lock -> immediately drops to 0 Hz and ignores ticks while locked
        hub.SetSessionLocked(true);
        hub.IsPolling.Should().BeFalse();
        hub.ActiveFieldsMask.Should().Be(TelemetryFields.None);
        nowMs = 20_000;
        hub.RunDueTick();
        sensors.TotalSensorCalls.Should().Be(beforeCalls);

        // Unlock -> queues baseline reset consumed safely on next sample tick under _sampleLock
        int resetsBeforeUnlock = sensors.ResetCalls;
        hub.SetSessionLocked(false);
        hub.IsPolling.Should().BeTrue();
        sensors.ResetCalls.Should().Be(resetsBeforeUnlock);
        hub.RunDueTick();
        sensors.ResetCalls.Should().BeGreaterThan(resetsBeforeUnlock);

        // 4. System suspend -> drops to 0 Hz; Resume -> wakes cleanly
        powerEvents.Raise(PowerModes.Suspend);
        hub.IsPolling.Should().BeFalse();
        powerEvents.Raise(PowerModes.Resume);
        hub.IsPolling.Should().BeTrue();

        // 5. Unsubscribing all consumers returns hub to 0 Hz
        monitorSub.Dispose();
        hub.SubscriberCount.Should().Be(1);
        traySub.Dispose();
        hub.SubscriberCount.Should().Be(0);
        hub.IsPolling.Should().BeFalse();
    }

    [Fact]
    public void UnifiedTelemetryHub_CpuPackagePowerFallback_ActivatesOnlyWhenBatteryRateUnknownOrUnavailable()
    {
        long nowMs = 1_000;
        var sensors = new FakeSensorBackend
        {
            NextBatteryPower = (float.NaN, Alive: true, RateUnknown: false), // AC idle (Rate == 0)
            NextCpuPkgWatts = -8.2f,
        };

        using var hub = new UnifiedTelemetryHub(sensors, clock: () => nowMs, autoScheduleTimer: false);
        var acIdle = hub.ReadOnDemand(TelemetryFields.BatteryPower | TelemetryFields.PowerCpuFallback);
        float.IsNaN(acIdle.EffectivePowerWatts).Should().BeTrue("AC idle zero current must remain NaN ('—'), not CPU RAPL");
        acIdle.PowerFromCpuPackage.Should().BeFalse();

        // Advance past cache window and simulate firmware reporting BATTERY_UNKNOWN_RATE
        nowMs = 5_000;
        sensors.NextBatteryPower = (float.NaN, Alive: true, RateUnknown: true);
        var fallback = hub.ReadOnDemand(TelemetryFields.BatteryPower | TelemetryFields.PowerCpuFallback);
        fallback.EffectivePowerWatts.Should().Be(-8.2f);
        fallback.PowerFromCpuPackage.Should().BeTrue();
    }

    [Fact]
    public async Task UpdateService_DecouplesMiManagerSelfUpdatesFromUpstreamXiControlInfo()
    {
        string dir = Path.Combine(Path.GetTempPath(), "MiMgr_Phase1_Updates_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var appCfg = new AtomicConfigStore(dir).Load();
            var forkCfg = ForkConfig.LoadFrom(Path.Combine(dir, "extensions.json"));

            int miFeedCalls = 0;
            int upstreamCalls = 0;
            var foundToasts = new List<ReleaseInfo>();

            var svc = new UpdateService(
                appCfg,
                forkCfg,
                fetchReleaseByUrl: _ =>
                {
                    miFeedCalls++;
                    return Task.FromResult<ReleaseInfo?>(new ReleaseInfo(new Version(0, 4, 0), "v0.4.0", "https://example.invalid/mimanager/v0.4.0"));
                },
                fetchUpstreamRelease: () =>
                {
                    upstreamCalls++;
                    return Task.FromResult<ReleaseInfo?>(new ReleaseInfo(new Version(0, 11, 2), "v0.11.2", "https://github.com/Oksion/XiControl/releases/tag/v0.11.2"));
                },
                getCurrentMiManagerVersion: () => new Version(0, 3, 2, 0),
                utcNow: () => new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc));

            svc.MiManagerUpdateFound += r => foundToasts.Add(r);

            // 1. Default state (no MiManagerReleasesApiUrl yet): startup and manual checks make 0 network calls,
            // emit 0 false toasts, and never falsely report UpToDate!
            svc.IsMiManagerFeedConfigured.Should().BeFalse();
            await svc.CheckMiManagerUpdatesAsync(force: false);
            miFeedCalls.Should().Be(0);
            upstreamCalls.Should().Be(0);
            foundToasts.Should().BeEmpty();
            svc.MiManagerStatus.Should().Be(UpdateStatus.NotChecked);

            await svc.CheckMiManagerUpdatesAsync(force: true);
            svc.MiManagerStatus.Should().Be(UpdateStatus.NotChecked);
            upstreamCalls.Should().Be(0);

            // 2. Explicit upstream check on Home card loads v0.11.2 strictly as reference info, never firing Mi Manager update toast
            await svc.CheckUpstreamReleaseAsync();
            upstreamCalls.Should().Be(1);
            svc.UpstreamStatus.Should().Be(UpstreamReleaseStatus.Loaded);
            svc.UpstreamRelease!.Tag.Should().Be("v0.11.2");
            svc.MiManagerStatus.Should().Be(UpdateStatus.NotChecked);
            foundToasts.Should().BeEmpty();

            // 3. Configuring a dedicated Mi Manager release endpoint detects genuine Mi Manager v0.4.0 once per version
            forkCfg.MiManagerReleasesApiUrl = "https://api.github.com/repos/example/MiManager/releases/latest";
            svc.IsMiManagerFeedConfigured.Should().BeTrue();
            await svc.CheckMiManagerUpdatesAsync(force: false);
            miFeedCalls.Should().Be(1);
            svc.MiManagerStatus.Should().Be(UpdateStatus.Available);
            svc.MiManagerRelease!.Tag.Should().Be("v0.4.0");
            foundToasts.Should().ContainSingle().Which.Tag.Should().Be("v0.4.0");

            svc.MarkMiManagerReleaseNotified(svc.MiManagerRelease);
            await svc.CheckMiManagerUpdatesAsync(force: true);
            foundToasts.Should().ContainSingle("already-notified version must not re-fire toast");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void UiPreferencesService_ImportsLegacyMonitorSettingsOnce_ClearsAppConfig_AndPersistsInExtensionsJson()
    {
        string dir = Path.Combine(Path.GetTempPath(), "MiMgr_Phase1_UiPrefs_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var appStore = new AtomicConfigStore(dir);
            var appCfg = appStore.Load();
            appCfg.MonitorX = 1420;
            appCfg.MonitorY = 680;
            appCfg.MonitorView = "mini";
            appCfg.MonitorCompactMetric = "temp";
            appCfg.Save();

            string extPath = Path.Combine(dir, "extensions.json");
            var forkCfg = ForkConfig.LoadFrom(extPath);
            var uiPrefs = new UiPreferencesService(forkCfg);

            bool imported = uiPrefs.ImportLegacyMonitorPreferences(appCfg);
            imported.Should().BeTrue();
            uiPrefs.MonitorPosition.Should().Be((1420, 680));
            uiPrefs.MonitorView.Should().Be("mini");
            uiPrefs.MonitorCompactMetric.Should().Be("temp");

            // Legacy AppConfig fields are scrubbed so config.json no longer carries stale UI coordinates
            var reloadedAppCfg = appStore.Load();
            reloadedAppCfg.MonitorX.Should().BeNull();
            reloadedAppCfg.MonitorY.Should().BeNull();
            reloadedAppCfg.MonitorView.Should().BeNull();
            reloadedAppCfg.MonitorCompactMetric.Should().BeNull();

            // Subsequent Monitor mutations write only to extensions.json
            uiPrefs.SetMonitorPosition(320, 240);
            uiPrefs.SetMonitorView("power");
            uiPrefs.SetMonitorCompactMetric("gpu");

            var reloadedForkCfg = ForkConfig.LoadFrom(extPath);
            reloadedForkCfg.MonitorX.Should().Be(320);
            reloadedForkCfg.MonitorY.Should().Be(240);
            reloadedForkCfg.MonitorView.Should().Be("power");
            reloadedForkCfg.MonitorCompactMetric.Should().Be("gpu");
            reloadedForkCfg.MonitorPreferencesMigrated.Should().BeTrue();

            // ResetUserPreferences resets Monitor layout while keeping MonitorPreferencesMigrated = true
            reloadedForkCfg.ResetUserPreferences(preserveMigrationState: true, save: true);
            reloadedForkCfg.MonitorX.Should().BeNull();
            reloadedForkCfg.MonitorY.Should().BeNull();
            reloadedForkCfg.MonitorView.Should().BeNull();
            reloadedForkCfg.MonitorCompactMetric.Should().BeNull();
            reloadedForkCfg.MonitorPreferencesMigrated.Should().BeTrue();
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class ControllablePowerEvents : IPowerEvents
    {
        public bool IsOnline { get; set; } = true;
        public float BatteryLifePercent { get; set; } = 0.75f;
        public event Action<PowerModes>? PowerModeChanged;
        public event Action? SessionEnding;

        public void Raise(PowerModes mode) => PowerModeChanged?.Invoke(mode);
        public void RaiseSessionEnding() => SessionEnding?.Invoke();
        public void Dispose() { }
    }

    private sealed class FakeSensorBackend : ITelemetrySensorBackend
    {
        private bool _cpuPrimed;
        private bool _gpuPrimed;
        private bool _npuPrimed;

        public (float Watts, bool Alive, bool RateUnknown) NextBatteryPower { get; set; } = (-14.5f, true, false);
        public float NextCpuPkgWatts { get; set; } = -9.0f;

        public int PowerReads { get; private set; }
        public int CpuPkgReads { get; private set; }
        public int AdapterReads { get; private set; }
        public int CpuReads { get; private set; }
        public int GpuReads { get; private set; }
        public int NpuReads { get; private set; }
        public int RamReads { get; private set; }
        public int TempReads { get; private set; }
        public int ResetCalls { get; private set; }
        public bool Disposed { get; private set; }

        public int TotalSensorCalls =>
            PowerReads + CpuPkgReads + AdapterReads + CpuReads + GpuReads + NpuReads + RamReads + TempReads;

        public bool IsNpuPresent => true;

        public void ResetDeltaBaselines()
        {
            ResetCalls++;
            _cpuPrimed = false;
            _gpuPrimed = false;
            _npuPrimed = false;
        }

        public (float BatteryWatts, bool Alive, bool RateUnknown) ReadBatteryPower()
        {
            PowerReads++;
            return NextBatteryPower;
        }

        public float ReadCpuPackagePower()
        {
            CpuPkgReads++;
            return NextCpuPkgWatts;
        }

        public int ReadAdapterWatts()
        {
            AdapterReads++;
            return 100;
        }

        public bool TryReadCpu(out float percent)
        {
            CpuReads++;
            if (!_cpuPrimed)
            {
                _cpuPrimed = true;
                percent = float.NaN;
                return false;
            }
            percent = 28f;
            return true;
        }

        public (bool Available, bool HasSample, float LoadPct, float Watts, float Mhz) ReadGpu()
        {
            GpuReads++;
            if (!_gpuPrimed)
            {
                _gpuPrimed = true;
                return (true, false, float.NaN, float.NaN, 1200f);
            }
            return (true, true, 19f, 4.2f, 1650f);
        }

        public bool TryReadNpu(out float percent)
        {
            NpuReads++;
            if (!_npuPrimed)
            {
                _npuPrimed = true;
                percent = float.NaN;
                return false;
            }
            percent = 7f;
            return true;
        }

        public (bool Ok, float Percent, float UsedGb, float TotalGb) ReadRam()
        {
            RamReads++;
            return (true, 54f, 17.3f, 32.0f);
        }

        public (float Celsius, bool Present, TempSource Source) ReadTemp()
        {
            TempReads++;
            return (51f, true, TempSource.Dptf);
        }

        public void Dispose() => Disposed = true;
    }

    // ---- Phase 1.1 Audit Regression Tests ----

    [Fact]
    public void StartupSequence_AtomicConfigStoreLoadWithSharedJournal_NeverWipesRecoveryBeforeHydration()
    {
        string dir = Path.Combine(Path.GetTempPath(), "MiMgr_Phase11_Startup_" + Guid.NewGuid().ToString("N"));
        string roamingDir = Path.Combine(dir, "Roaming");
        string localDir = Path.Combine(dir, "Local");
        Directory.CreateDirectory(roamingDir);
        Directory.CreateDirectory(localDir);
        string journalPath = Path.Combine(localDir, "system-recovery.json");

        try
        {
            var journal = new SystemStateRecoveryJournal(journalPath);
            var initialStore = new AtomicConfigStore(roamingDir, journal);
            var initialCfg = initialStore.Load();
            var lidScheme = Guid.NewGuid();
            initialCfg.Awake = true;
            initialCfg.AwakeSavedLidAc = 2;
            initialCfg.AwakeSavedLidScheme = lidScheme;
            initialCfg.TouchpadDeviceId = @"ACPI\ELAN\1";
            initialCfg.TouchpadPersistOff = true;
            initialCfg.TouchscreenDeviceId = @"HID\ELAN\2";
            initialCfg.TouchscreenSoftOff = true;
            initialCfg.TouchpadDeadZone = true;
            initialCfg.TouchpadEdgeSliders = true;
            initialCfg.OemServiceStartTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["MiDeviceService"] = "Auto",
            };
            initialCfg.Save();
            journal.RecordOemServiceTransition("MiDeviceService", enabled: false, initialCfg.OemServiceStartTypes);

            // Scenario A: config.json deleted — reproduce exact XiControlHost.Create() sequence with SAME journal instance
            File.Delete(initialStore.FilePath);
            var restartJournalA = new SystemStateRecoveryJournal(journalPath);
            var restartStoreA = new AtomicConfigStore(roamingDir, restartJournalA, deferJournalSync: true);
            var loadedA = restartStoreA.Load();

            // Recovery journal MUST still contain all domains right after Load()
            File.Exists(journalPath).Should().BeTrue();
            var midSnapA = restartJournalA.LoadSnapshot();
            midSnapA.AwakeLid.Should().NotBeNull();
            midSnapA.Touchpad.Should().NotBeNull();
            midSnapA.Touchscreen.Should().NotBeNull();
            midSnapA.SuperCurtains.Should().NotBeNull();
            midSnapA.OemServices.Should().NotBeNull();

            bool cleanedBottom = false, cleanedEdges = false, restarted = false;
            bool hydratedA = restartJournalA.HydrateConfigForStartupRecovery(
                loadedA,
                cleanOrphanedSuperCurtains: (b, e) => { cleanedBottom = b; cleanedEdges = e; return true; },
                onSuperCurtainsCleaned: () => restarted = true);
            restartStoreA.ArmJournalSync(loadedA);

            hydratedA.Should().BeTrue();
            loadedA.AwakeSavedLidAc.Should().Be(2);
            loadedA.AwakeSavedLidScheme.Should().Be(lidScheme);
            loadedA.TouchpadPersistOff.Should().BeTrue();
            loadedA.TouchscreenSoftOff.Should().BeTrue();
            loadedA.OemServiceStartTypes.Should().ContainKey("MiDeviceService");
            cleanedBottom.Should().BeTrue();
            cleanedEdges.Should().BeTrue();
            restarted.Should().BeTrue();

            // Scenario B: corrupt config.json with deferJournalSync: false must STILL never wipe journal during Load()
            File.WriteAllText(restartStoreA.FilePath, "{ broken json");
            var restartJournalB = new SystemStateRecoveryJournal(journalPath);
            var restartStoreB = new AtomicConfigStore(roamingDir, restartJournalB, deferJournalSync: false);
            var loadedB = restartStoreB.Load();

            restartStoreB.LastQuarantinedFilePath.Should().NotBeNull();
            restartJournalB.LoadSnapshot().AwakeLid.Should().NotBeNull();
            restartJournalB.HydrateConfigForStartupRecovery(loadedB).Should().BeTrue();
            loadedB.AwakeSavedLidAc.Should().Be(2);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void ConfigLoaders_DoNotQuarantineValidFiles_OnTransientIoLock()
    {
        string dir = Path.Combine(Path.GetTempPath(), "MiMgr_Phase11_IoLock_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string cfgPath = Path.Combine(dir, "config.json");
        string extPath = Path.Combine(dir, "extensions.json");
        string recPath = Path.Combine(dir, "system-recovery.json");

        const string validCfg = """{ "ChargeCare": true, "CareLimitPercent": 70 }""";
        const string validExt = """{ "AppTheme": "dark" }""";
        const string validRec = """{ "SchemaVersion": 1, "AwakeLid": { "OriginalLidAc": 1 } }""";

        try
        {
            File.WriteAllText(cfgPath, validCfg);
            File.WriteAllText(extPath, validExt);
            File.WriteAllText(recPath, validRec);

            // Hold exclusive locks to simulate transient AV/indexer sharing violation
            using (var lockCfg = new FileStream(cfgPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (var lockExt = new FileStream(extPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (var lockRec = new FileStream(recPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var store = new AtomicConfigStore(dir);
                _ = store.Load();
                store.LastQuarantinedFilePath.Should().BeNull();

                var ext = ForkConfig.LoadFrom(extPath);
                ext.LastQuarantinedFilePath.Should().BeNull();

                var journal = new SystemStateRecoveryJournal(recPath);
                _ = journal.LoadSnapshot();
            }

            Directory.GetFiles(dir, "*.corrupt.*").Should().BeEmpty();
            File.ReadAllText(cfgPath).Should().Be(validCfg);
            File.ReadAllText(extPath).Should().Be(validExt);
            File.ReadAllText(recPath).Should().Be(validRec);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void SystemStateRecoveryJournal_LegacyMigration_PreservesLegacyFileWhenJournalWriteFails()
    {
        string dir = Path.Combine(Path.GetTempPath(), "MiMgr_Phase11_LegacyFail_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string legacyPath = Path.Combine(dir, "energy-saver-recovery.json");
        string journalPath = Path.Combine(dir, "system-recovery.json");

        try
        {
            var scheme = Guid.NewGuid();
            new FileEnergySaverRecoveryStore(legacyPath).Save(new EnergySaverRecoveryState
            {
                SchemeGuid = scheme,
                OriginalDcThreshold = 30,
                OriginalAcThreshold = 0,
                ForcedActive = true,
            });

            // Simulate write failure during migration -> legacy file MUST stay intact
            var failing = new SystemStateRecoveryJournal(
                journalPath,
                legacyPath,
                writeTextOverride: (_, _) => throw new IOException("simulated disk full"));
            File.Exists(legacyPath).Should().BeTrue();
            File.Exists(journalPath).Should().BeFalse();

            // Retry with healthy writer -> migrates cleanly and removes legacy file
            var healthy = new SystemStateRecoveryJournal(journalPath, legacyPath);
            File.Exists(legacyPath).Should().BeFalse();
            File.Exists(journalPath).Should().BeTrue();
            healthy.LoadEnergySaver()!.SchemeGuid.Should().Be(scheme);
            healthy.LoadEnergySaver()!.OriginalDcThreshold.Should().Be(30);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void SystemStateRecoveryJournal_SuperCurtains_NotClearedWhenRegistryCleanupFails_AndInvokesRestartOnSuccess()
    {
        string dir = Path.Combine(Path.GetTempPath(), "MiMgr_Phase11_Curtains_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string journalPath = Path.Combine(dir, "system-recovery.json");

        try
        {
            var journal = new SystemStateRecoveryJournal(journalPath);
            journal.SaveSnapshot(new SystemRecoverySnapshot
            {
                SuperCurtains = new SuperCurtainRecoveryState
                {
                    BottomDeadZoneActive = true,
                    EdgeCurtainsActive = true,
                },
            });

            var freshCfg = new AppConfig();
            bool restartCalled = false;

            // Cleanup returns false -> flags MUST remain set, restart callback NOT called
            journal.HydrateConfigForStartupRecovery(
                freshCfg,
                cleanOrphanedSuperCurtains: (_, _) => false,
                onSuperCurtainsCleaned: () => restartCalled = true);

            restartCalled.Should().BeFalse();
            journal.LoadSnapshot().SuperCurtains.Should().NotBeNull();
            journal.LoadSnapshot().SuperCurtains!.BottomDeadZoneActive.Should().BeTrue();
            journal.LoadSnapshot().SuperCurtains!.EdgeCurtainsActive.Should().BeTrue();

            // Cleanup returns true -> flags cleared, restart callback invoked
            journal.HydrateConfigForStartupRecovery(
                freshCfg,
                cleanOrphanedSuperCurtains: (_, _) => true,
                onSuperCurtainsCleaned: () => restartCalled = true);

            restartCalled.Should().BeTrue();
            journal.LoadSnapshot().SuperCurtains.Should().BeNull();
            File.Exists(journalPath).Should().BeFalse();
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task UnifiedTelemetryHub_ConcurrentReadOnDemandAndSessionLockToggle_NeverOverlapSensorCalls()
    {
        var sensors = new ThreadCheckingSensorBackend();
        using var hub = new UnifiedTelemetryHub(sensors, autoScheduleTimer: false, listenSystemSessionSwitch: false);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var readerTask = Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
                _ = hub.ReadOnDemand(TelemetryFields.MonitorAll);
        });
        var toggleTask = Task.Run(() =>
        {
            var subs = new List<IDisposable>();
            bool locked = false;
            while (!cts.IsCancellationRequested)
            {
                locked = !locked;
                hub.SetSessionLocked(locked);
                var sub = hub.Subscribe("stress", TelemetryFields.QuickPanelStats, 250, _ => { });
                subs.Add(sub);
                if (subs.Count > 2)
                {
                    subs[0].Dispose();
                    subs.RemoveAt(0);
                }
                hub.RunDueTick();
            }
            foreach (var s in subs) s.Dispose();
        });

        await Task.WhenAll(readerTask, toggleTask);
        sensors.MaxConcurrent.Should().Be(1);
    }

    [Fact]
    public async Task UpdateService_TransientFailure_DoesNotSuppressRetryFor24Hours()
    {
        string dir = Path.Combine(Path.GetTempPath(), "MiMgr_Phase11_UpdateRetry_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var appCfg = new AtomicConfigStore(dir).Load();
            var forkCfg = ForkConfig.LoadFrom(Path.Combine(dir, "extensions.json"));
            forkCfg.MiManagerReleasesApiUrl = "https://api.github.com/repos/example/MiManager/releases/latest";

            int calls = 0;
            var now = new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
            var svc = new UpdateService(
                appCfg,
                forkCfg,
                fetchReleaseByUrl: _ =>
                {
                    calls++;
                    if (calls == 1)
                        return Task.FromResult<ReleaseInfo?>(null); // transient offline failure
                    return Task.FromResult<ReleaseInfo?>(new ReleaseInfo(new Version(0, 4, 1), "v0.4.1", "https://example.invalid/v0.4.1"));
                },
                getCurrentMiManagerVersion: () => new Version(0, 3, 2, 0),
                utcNow: () => now);

            await svc.CheckMiManagerUpdatesAsync(force: false);
            calls.Should().Be(1);
            svc.MiManagerStatus.Should().Be(UpdateStatus.Failed);
            forkCfg.LastMiManagerUpdateCheckUtc.Should().BeNull();

            // Immediately retry 1 minute later with force: false -> MUST retry instead of waiting 24 hours
            now = now.AddMinutes(1);
            await svc.CheckMiManagerUpdatesAsync(force: false);
            calls.Should().Be(2);
            svc.MiManagerStatus.Should().Be(UpdateStatus.Available);
            forkCfg.LastMiManagerUpdateCheckUtc.Should().Be(now);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void SystemStateRecoveryJournal_OutOfOrderConfigSyncSequence_NeverOverwritesNewerSnapshot()
    {
        string dir = Path.Combine(Path.GetTempPath(), "MiMgr_Phase11_OutOfOrder_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var journal = new SystemStateRecoveryJournal(Path.Combine(dir, "system-recovery.json"));
            var schemeA = Guid.NewGuid();
            var schemeB = Guid.NewGuid();

            long seq1 = journal.AllocateConfigSyncSequence();
            long seq2 = journal.AllocateConfigSyncSequence();

            var olderFields = AppConfigRecoveryFields.From(new AppConfig
            {
                AwakeSavedLidAc = 1,
                AwakeSavedLidScheme = schemeA,
                TouchpadPersistOff = true,
                TouchpadDeadZone = true,
            });
            var newerFields = AppConfigRecoveryFields.From(new AppConfig
            {
                AwakeSavedLidAc = 2,
                AwakeSavedLidScheme = schemeB,
                TouchpadPersistOff = false,
                TouchpadDeadZone = false,
            });

            // Newer save reaches journal first; older save arrives late and MUST be ignored
            journal.SyncFromAppConfigSnapshot(newerFields, seq2);
            journal.SyncFromAppConfigSnapshot(olderFields, seq1);

            var snap = journal.LoadSnapshot();
            snap.AwakeLid.Should().NotBeNull();
            snap.AwakeLid!.OriginalLidAc.Should().Be(2);
            snap.AwakeLid.SchemeGuid.Should().Be(schemeB);
            snap.Touchpad.Should().BeNull();
            snap.SuperCurtains.Should().BeNull();
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task AtomicConfigStore_ConcurrentSaves_KeepRecoveryJournalConsistent()
    {
        string dir = Path.Combine(Path.GetTempPath(), "MiMgr_Phase11_ConcurrentSave_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string journalPath = Path.Combine(dir, "system-recovery.json");
            var journal = new SystemStateRecoveryJournal(
                journalPath,
                legacyEnergySaverPath: null,
                writeTextOverride: (path, text) =>
                {
                    // Yield briefly to widen the window for out-of-order overlapping saves
                    Thread.Yield();
                    JsonFileSafety.AtomicWriteText(path, text);
                });
            var store = new AtomicConfigStore(dir, journal);
            var scheme = Guid.NewGuid();

            var tasks = Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
            {
                for (int i = 0; i < 20; i++)
                {
                    bool active = ((i + worker) % 2) == 0;
                    var localCfg = new AppConfig
                    {
                        AwakeSavedLidAc = active ? (worker + 1) : null,
                        AwakeSavedLidScheme = active ? scheme : null,
                        TouchpadPersistOff = active,
                        TouchpadDeadZone = active,
                    };
                    store.Save(localCfg);
                }
            })).ToArray();

            await Task.WhenAll(tasks);

            // Both config.json and system-recovery.json must remain valid JSON with zero leftover .tmp files
            Directory.GetFiles(dir, "*.tmp").Should().BeEmpty();
            var finalCfg = store.Load();
            finalCfg.Should().NotBeNull();
            store.LastQuarantinedFilePath.Should().BeNull();

            // Final recovery journal MUST match the final committed config.json state
            var finalJournal = journal.LoadSnapshot();
            if (finalCfg.AwakeSavedLidAc is int expectedLid)
            {
                finalJournal.AwakeLid.Should().NotBeNull();
                finalJournal.AwakeLid!.OriginalLidAc.Should().Be(expectedLid);
                finalJournal.AwakeLid.SchemeGuid.Should().Be(finalCfg.AwakeSavedLidScheme);
            }
            else
            {
                finalJournal.AwakeLid.Should().BeNull();
            }

            (finalJournal.Touchpad?.PersistOff ?? false).Should().Be(finalCfg.TouchpadPersistOff);
            (finalJournal.SuperCurtains?.BottomDeadZoneActive ?? false).Should().Be(finalCfg.TouchpadDeadZone);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task UpdateService_ConcurrentChecksAndReads_ExposeConsistentReleaseAndStatusPairs()
    {
        string dir = Path.Combine(Path.GetTempPath(), "MiMgr_Phase11_UpdateConcurrency_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var appCfg = new AtomicConfigStore(dir).Load();
            var forkCfg = ForkConfig.LoadFrom(Path.Combine(dir, "extensions.json"));
            forkCfg.MiManagerReleasesApiUrl = "https://api.github.com/repos/example/MiManager/releases/latest";

            int miCalls = 0;
            int upCalls = 0;
            var svc = new UpdateService(
                appCfg,
                forkCfg,
                fetchReleaseByUrl: async _ =>
                {
                    await Task.Yield();
                    int n = Interlocked.Increment(ref miCalls);
                    return (n % 3 == 0)
                        ? null
                        : new ReleaseInfo(new Version(0, 4, n), $"v0.4.{n}", $"https://example.invalid/mi/{n}");
                },
                fetchUpstreamRelease: async () =>
                {
                    await Task.Yield();
                    int n = Interlocked.Increment(ref upCalls);
                    return (n % 3 == 0)
                        ? null
                        : new ReleaseInfo(new Version(0, 12, n), $"v0.12.{n}", $"https://example.invalid/up/{n}");
                },
                getCurrentMiManagerVersion: () => new Version(0, 3, 2, 0));

            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(600));

            var writerTask = Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested)
                {
                    await svc.CheckMiManagerUpdatesAsync(force: true);
                    await svc.CheckUpstreamReleaseAsync();
                }
            });

            var readerTask = Task.Run(() =>
            {
                while (!cts.IsCancellationRequested)
                {
                    var mi = svc.GetMiManagerState();
                    if (mi.Status is UpdateStatus.Available or UpdateStatus.UpToDate or UpdateStatus.DevBuild)
                        mi.Release.Should().NotBeNull();

                    var up = svc.GetUpstreamState();
                    if (up.Status == UpstreamReleaseStatus.Loaded)
                        up.Release.Should().NotBeNull();
                }
            });

            await Task.WhenAll(writerTask, readerTask);

            // Final check guarantees deterministic loaded state
            var finalMi = svc.GetMiManagerState();
            if (finalMi.Status is UpdateStatus.Available or UpdateStatus.UpToDate or UpdateStatus.DevBuild)
                finalMi.Release.Should().NotBeNull();
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class ThreadCheckingSensorBackend : ITelemetrySensorBackend
    {
        private int _active;
        public int MaxConcurrent;

        public bool IsNpuPresent => true;

        private void Enter()
        {
            int cur = Interlocked.Increment(ref _active);
            int prev;
            while (cur > (prev = Volatile.Read(ref MaxConcurrent)))
            {
                if (Interlocked.CompareExchange(ref MaxConcurrent, cur, prev) == prev)
                    break;
            }
            Thread.SpinWait(50);
        }

        private void Exit() => Interlocked.Decrement(ref _active);

        public void ResetDeltaBaselines() { Enter(); Exit(); }
        public (float BatteryWatts, bool Alive, bool RateUnknown) ReadBatteryPower() { Enter(); Exit(); return (-12f, true, false); }
        public float ReadCpuPackagePower() { Enter(); Exit(); return -8f; }
        public int ReadAdapterWatts() { Enter(); Exit(); return 65; }
        public bool TryReadCpu(out float percent) { Enter(); Exit(); percent = 20f; return true; }
        public (bool Available, bool HasSample, float LoadPct, float Watts, float Mhz) ReadGpu() { Enter(); Exit(); return (true, true, 10f, 3f, 900f); }
        public bool TryReadNpu(out float percent) { Enter(); Exit(); percent = 5f; return true; }
        public (bool Ok, float Percent, float UsedGb, float TotalGb) ReadRam() { Enter(); Exit(); return (true, 45f, 14f, 32f); }
        public (float Celsius, bool Present, TempSource Source) ReadTemp() { Enter(); Exit(); return (50f, true, TempSource.Dptf); }
        public void Dispose() { }
    }
}

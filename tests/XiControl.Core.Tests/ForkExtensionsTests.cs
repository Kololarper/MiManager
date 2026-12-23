using FluentAssertions;
using XiControl.Config;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.SystemIntegration;
using XiControl.Wmi;
using Xunit;

namespace XiControl.Tests;

public sealed class ForkExtensionsTests
{
    [Fact]
    public void AllFiveLanguagesAreDiscoveredByLoc()
    {
        var cultures = Loc.Available.Select(l => l.Culture).ToList();
        cultures.Should().Contain(["en", "ru", "zh", "es", "fr"]);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("fr")]
    [InlineData("ru")]
    [InlineData("zh")]
    public void ForkCustomActionsHaveLocalizedLabelsInEveryLanguage(string culture)
    {
        string prev = Loc.Current;
        try
        {
            Loc.Current = culture;
            foreach (var opt in CustomActionRunner.CustomOptions)
            {
                string label = ForkLoc.T(opt.LabelKey);
                label.Should().NotBeNullOrWhiteSpace();
                label.Should().NotBe(opt.LabelKey);
            }
        }
        finally
        {
            Loc.Current = prev;
        }
    }

    [Fact]
    public void WindowsQuickSettingsAndNotificationActionsAreRegistered()
    {
        var ids = CustomActionRunner.CustomOptions.Select(o => o.Id).ToList();
        ids.Should().Contain(["ext:winquick", "ext:winnotif"]);
    }

    [Fact]
    public void StandardActionsPassThroughCustomActionRunnerUntouched()
    {
        var runner = new CustomActionRunner();
        runner.TryRun("screenshot", null).Should().BeFalse();
        runner.TryRun("none", null).Should().BeFalse();
        runner.TryRun(null, null).Should().BeFalse();
    }

    [Fact]
    public void FiveFingerPinchDetectorTriggersOnContractionAndRespectsReset()
    {
        var detector = new FiveFingerPinchDetector();

        // Five fingers spread out comfortably (~0.30 radial spread)
        TouchContact[] spreadOut =
        [
            new(1, 0.20, 0.20),
            new(2, 0.80, 0.20),
            new(3, 0.20, 0.80),
            new(4, 0.80, 0.80),
            new(5, 0.50, 0.50),
        ];
        detector.Update(spreadOut, 1000).Should().BeFalse();

        // Contracting partway should not trigger early
        TouchContact[] partial =
        [
            new(1, 0.25, 0.25),
            new(2, 0.75, 0.25),
            new(3, 0.25, 0.75),
            new(4, 0.75, 0.75),
            new(5, 0.50, 0.50),
        ];
        detector.Update(partial, 1050).Should().BeFalse();

        // Tightly pinched together (~0.07 spread < 0.76 * initial) with Pressure=0 triggers once
        TouchContact[] pinched =
        [
            new(1, 0.45, 0.45, 0),
            new(2, 0.55, 0.45, 0),
            new(3, 0.45, 0.55, 0),
            new(4, 0.55, 0.55, 0),
            new(5, 0.50, 0.50, 0),
        ];
        detector.Update(pinched, 1100).Should().BeTrue();

        // Holding pinched does not double-fire
        detector.Update(pinched, 1200).Should().BeFalse();

        // Lifting fingers resets detector so a later pinch can fire again
        detector.Update(Array.Empty<TouchContact>(), 1300).Should().BeFalse();
        detector.Update(spreadOut, 2100).Should().BeFalse();
        detector.Update(pinched, 2200).Should().BeTrue();
    }

    [Fact]
    public void FiveFingerPinchDetectorSupportsSplitPacketsAndLightTouchMerge()
    {
        var detector = new FiveFingerPinchDetector();

        // Hybrid PTP firmware sending 5 contacts across two back-to-back packets (3 + 2, zero pressure)
        TouchContact[] pktA = [new(1, 0.20, 0.22, 0), new(2, 0.80, 0.22, 0), new(3, 0.50, 0.50, 0)];
        TouchContact[] pktB = [new(4, 0.20, 0.78, 0), new(5, 0.80, 0.78, 0)];

        detector.Update(pktA, 1000).Should().BeFalse();
        detector.Update(pktB, 1006).Should().BeFalse();

        // During light unclicked pinch, 2 fingertips touch so active count drops 5 -> 4
        TouchContact[] mergedPinch =
        [
            new(1, 0.46, 0.46, 0),
            new(2, 0.54, 0.46, 0),
            new(3, 0.50, 0.50, 0),
            new(4, 0.48, 0.54, 0),
        ];
        detector.Update(mergedPinch, 1080).Should().BeTrue();
    }

    [Fact]
    public void LegacyDataMigrationCopiesWithoutOverwritingExisting()
    {
        string root = Path.Combine(Path.GetTempPath(), "MiManagerTests_" + Guid.NewGuid().ToString("N"));
        string legacy = Path.Combine(root, "XiControl");
        string target = Path.Combine(root, "Mi Manager");
        try
        {
            Directory.CreateDirectory(legacy);
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(legacy, "config.json"), """{"Language":"es"}""");
            File.WriteAllText(Path.Combine(legacy, "extensions.json"), """{"AppTheme":"dark"}""");
            File.WriteAllText(Path.Combine(target, "extensions.json"), """{"AppTheme":"light"}""");

            AppPaths.MigrateLegacyData(legacy, target);

            File.ReadAllText(Path.Combine(target, "config.json")).Should().Contain("es");
            File.ReadAllText(Path.Combine(target, "extensions.json")).Should().Contain("light");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void EnergySaverSyncSynchronizesBidirectionallyBetweenEcoAndOs()
    {
        var forkCfg = new ForkConfig { EnergySaverEcoSync = true };
        var mifs = new FakeMifsClient { Mode = PerfMode.Balance };
        var power = new FakePowerEvents();
        bool osSaver = false;
        int osWrites = 0;
        long now = 10_000;
        var modeHistory = new List<PerfMode>();
        var events = new List<bool>();

        using var sync = new EnergySaverSync(
            forkCfg,
            m =>
            {
                mifs.Mode = m;
                modeHistory.Add(m);
            },
            mifs,
            power,
            readOsSaver: () => osSaver,
            writeOsSaver: on => { osSaver = on; osWrites++; },
            isThreshold100: () => osSaver,
            postUi: a => a(),
            runBg: a => a(),
            nowTick: () => now);

        sync.EnergySaverChanged += events.Add;

        // 1. Eco ON in Mi Manager -> OS Energy Saver ON
        mifs.Mode = PerfMode.Eco;
        sync.OnPerfModeChanged(PerfMode.Eco);
        osSaver.Should().BeTrue();
        osWrites.Should().Be(1);

        // 2. Eco OFF (e.g. Balance) in Mi Manager -> OS Energy Saver OFF
        now += 2500;
        mifs.Mode = PerfMode.Balance;
        sync.OnPerfModeChanged(PerfMode.Balance);
        osSaver.Should().BeFalse();
        osWrites.Should().Be(2);

        // 3. External OS Energy Saver ON -> Mi Manager Eco ON
        now += 2500;
        osSaver = true;
        sync.SimulateOsEnergySaverChange(true);
        mifs.Mode.Should().Be(PerfMode.Eco);
        modeHistory.Should().Contain(PerfMode.Eco);
        events.Should().Contain(true);

        // 4. External OS Energy Saver OFF -> switches Mi Manager to Automatic
        now += 2500;
        osSaver = false;
        sync.SimulateOsEnergySaverChange(false);
        mifs.Mode.Should().Be(PerfMode.Auto);
        modeHistory[^1].Should().Be(PerfMode.Auto);
        events.Should().Contain(false);
    }

    [Fact]
    public void EnergySaverSyncDoesNotCrossModifyWhenDisabled()
    {
        var forkCfg = new ForkConfig { EnergySaverEcoSync = false };
        var mifs = new FakeMifsClient { Mode = PerfMode.Balance };
        var power = new FakePowerEvents();
        bool osSaver = false;
        int osWrites = 0;
        int modeSets = 0;
        var events = new List<bool>();

        using var sync = new EnergySaverSync(
            forkCfg,
            m => { mifs.Mode = m; modeSets++; },
            mifs,
            power,
            readOsSaver: () => osSaver,
            writeOsSaver: on => { osSaver = on; osWrites++; },
            isThreshold100: () => false,
            postUi: a => a(),
            runBg: a => a());

        sync.EnergySaverChanged += events.Add;

        // Eco ON must NOT change Windows Energy Saver
        mifs.Mode = PerfMode.Eco;
        sync.OnPerfModeChanged(PerfMode.Eco);
        osSaver.Should().BeFalse();
        osWrites.Should().Be(0);

        // External Windows Energy Saver ON must NOT change Mi Manager mode, but MUST notify UI
        osSaver = true;
        sync.SimulateOsEnergySaverChange(true);
        mifs.Mode.Should().Be(PerfMode.Eco);
        modeSets.Should().Be(0);
        events.Should().Equal([true]);

        // Switching Eco OFF must NOT change Windows Energy Saver
        mifs.Mode = PerfMode.Turbo;
        sync.OnPerfModeChanged(PerfMode.Turbo);
        osWrites.Should().Be(0);
    }

    [Fact]
    public void EnergySaverSyncAntiLoopGuardPreventsBounceWithinSuppressWindow()
    {
        var forkCfg = new ForkConfig { EnergySaverEcoSync = true };
        var mifs = new FakeMifsClient { Mode = PerfMode.Balance };
        var power = new FakePowerEvents();
        bool osSaver = false;
        int osWrites = 0;
        int modeSets = 0;
        long now = 10_000;

        EnergySaverSync? sync = null;
        sync = new EnergySaverSync(
            forkCfg,
            m =>
            {
                mifs.Mode = m;
                modeSets++;
                // Feedback attempt immediately back from controller
                sync?.OnPerfModeChanged(m);
            },
            mifs,
            power,
            readOsSaver: () => osSaver,
            writeOsSaver: on =>
            {
                osSaver = on;
                osWrites++;
                // Feedback attempt immediately back from OS notification
                sync?.SimulateOsEnergySaverChange(on);
            },
            isThreshold100: () => osSaver,
            postUi: a => a(),
            runBg: a => a(),
            nowTick: () => now);

        using (sync)
        {
            // Trigger from Mi Manager -> should write OS once, OS callback suppressed (0 modeSets)
            mifs.Mode = PerfMode.Eco;
            sync.OnPerfModeChanged(PerfMode.Eco);
            osWrites.Should().Be(1);
            modeSets.Should().Be(0);

            // Outside suppress window: Trigger from OS OFF -> should set mode once, controller callback suppressed (still 1 osWrite)
            now += 2500;
            osSaver = false;
            sync.SimulateOsEnergySaverChange(false);
            modeSets.Should().Be(1);
            osWrites.Should().Be(1);
        }
    }

    [Fact]
    public void ForkConfigRoundTripsCustomQuickModulesAndHomeCards()
    {
        string root = Path.Combine(Path.GetTempPath(), "MiManagerCfg_" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(root, "extensions.json");
        try
        {
            var cfg = new ForkConfig
            {
                EnergySaverEcoSync = false,
                QuickPanelModules = ["volume_slider", "charge_care", "perf_modes"],
                HomeCards = ["power_controls", "recommendations"],
                QuickShareTileVisible = false,
                QuickShareProvider = "samsung",
            };
            cfg.SaveTo(file);

            var loaded = ForkConfig.LoadFrom(file);
            loaded.EnergySaverEcoSync.Should().BeFalse();
            loaded.QuickPanelModules.Should().Equal(["volume_slider", "charge_care", "perf_modes"]);
            loaded.HomeCards.Should().Equal(["power_controls", "recommendations"]);
            loaded.QuickShareTileVisible.Should().BeFalse();
            loaded.QuickShareProvider.Should().Be("samsung");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void QuickShareHelperDetectsGoogleSamsungVersionsAndPreference()
    {
        var both = QuickShareHelper.DetectFrom(
            [(@"C:\Program Files\Google\NearbyShare\nearby_share.exe", "1.0.2757.0")],
            ["SAMSUNGELECTRONICSCO.LTD.QuickShare_2.2.15.0_x64__wyx1vj98g3asy"],
            p => p.StartsWith(@"C:\Program Files", StringComparison.OrdinalIgnoreCase),
            _ => "1.0.2757.0");
        both.HasBoth.Should().BeTrue();
        both.Google!.Version.Should().Be("1.0.2757.0");
        both.Samsung!.Version.Should().Be("2.2.15.0");
        both.Samsung.LaunchTarget.Should().Be(@"shell:AppsFolder\SAMSUNGELECTRONICSCO.LTD.QuickShare_wyx1vj98g3asy!App");
        both.ResolveActive("google")!.Provider.Should().Be(QuickShareProvider.GoogleQuickShare);
        both.ResolveActive("samsung")!.Provider.Should().Be(QuickShareProvider.SamsungQuickShare);

        var samsungOnly = QuickShareHelper.DetectFrom(
            [(@"C:\Missing\nearby_share.exe", null)],
            ["Microsoft.WindowsTerminal_8wekyb3d8bbwe", "SAMSUNGELECTRONICSCO.LTD.QuickShare_2.1.0.0_x64__xyz999"],
            _ => false);
        samsungOnly.HasAny.Should().BeTrue();
        samsungOnly.HasBoth.Should().BeFalse();
        samsungOnly.ResolveActive("google")!.Provider.Should().Be(QuickShareProvider.SamsungQuickShare);

        var none = QuickShareHelper.DetectFrom(
            [(@"C:\Missing\nearby_share.exe", null)],
            ["Microsoft.WindowsTerminal_8wekyb3d8bbwe"],
            _ => false);
        none.HasAny.Should().BeFalse();
        none.ResolveActive("google").Should().BeNull();
    }

    [Fact]
    public void EnergySaverSyncReconcilesOnSettingToggleAndResume()
    {
        var forkCfg = new ForkConfig { EnergySaverEcoSync = false };
        var mifs = new FakeMifsClient { Mode = PerfMode.Balance };
        var power = new FakePowerEvents();
        bool osSaver = true;
        int osWrites = 0;

        using var sync = new EnergySaverSync(
            forkCfg,
            m => mifs.Mode = m,
            mifs,
            power,
            readOsSaver: () => osSaver,
            writeOsSaver: on => { osSaver = on; osWrites++; },
            isThreshold100: () => osSaver,
            postUi: a => a(),
            runBg: a => a(),
            nowTick: () => 50_000,
            resumeSettleMs: 0);

        // Disabling when already disabled -> no change
        sync.OnSyncSettingChanged(false);
        mifs.Mode.Should().Be(PerfMode.Balance);
        osWrites.Should().Be(0);

        // Enabling sync when OS Energy Saver is ON -> immediately switches Mi Manager to Eco
        forkCfg.EnergySaverEcoSync = true;
        sync.OnSyncSettingChanged(true);
        mifs.Mode.Should().Be(PerfMode.Eco);

        // On Resume when OS Energy Saver turned OFF during sleep -> switches to Auto
        osSaver = false;
        power.RaisePower(Microsoft.Win32.PowerModes.Resume);
        mifs.Mode.Should().Be(PerfMode.Auto);
    }

    [Fact]
    public void EnergySaverSyncHandlesWin11StandardStatus2AndFailedWriteHonestly()
    {
        var forkCfg = new ForkConfig { EnergySaverEcoSync = true };
        var mifs = new FakeMifsClient { Mode = PerfMode.Auto };
        var power = new FakePowerEvents();
        bool actualOsSaver = false;
        bool rejectWrite = false;
        long now = 20_000;
        var events = new List<bool>();

        using var sync = new EnergySaverSync(
            forkCfg,
            m => mifs.Mode = m,
            mifs,
            power,
            readOsSaver: () => actualOsSaver,
            writeOsSaver: on => { if (!rejectWrite) actualOsSaver = on; },
            isThreshold100: () => actualOsSaver,
            postUi: a => a(),
            runBg: a => a(),
            nowTick: () => now,
            resumeSettleMs: 0);
        sync.EnergySaverChanged += events.Add;

        // Windows 11 24H2 GUID_ENERGY_SAVER_STATUS Standard (1) activates Eco
        actualOsSaver = true;
        sync.SimulateGuidNotify(EnergySaverSync.GuidEnergySaverStatus, 1);
        mifs.Mode.Should().Be(PerfMode.Eco);

        // Transition to HighSavings (2) stays in Eco without spurious toggle
        now += 2500;
        sync.SimulateGuidNotify(EnergySaverSync.GuidEnergySaverStatus, 2);
        mifs.Mode.Should().Be(PerfMode.Eco);

        // Turning OFF via GUID_ENERGY_SAVER_STATUS (0) switches Mi Manager to Auto
        now += 2500;
        actualOsSaver = false;
        sync.SimulateGuidNotify(EnergySaverSync.GuidEnergySaverStatus, 0);
        mifs.Mode.Should().Be(PerfMode.Auto);

        // Rejected OS write reports actual state (false) instead of false positive (true)
        now += 2500;
        rejectWrite = true;
        mifs.Mode = PerfMode.Eco;
        sync.OnPerfModeChanged(PerfMode.Eco);
        events[^1].Should().BeFalse();
    }

    [Fact]
    public void HomeRecommendationsFilterContextuallyAndPersistDismissals()
    {
        string root = Path.Combine(Path.GetTempPath(), "MiManagerRecs_" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(root, "extensions.json");
        try
        {
            long t0 = 1_700_000_000_000L;
            var forkCfg = new ForkConfig();
            var ctx = new RecommendationContext(
                ChargeCare: false,
                CarePercent: 80,
                Online: false,
                BrightnessPercent: 85,
                BrightnessCapEnabled: false,
                EnergySaverEcoSync: false,
                CurrentMode: PerfMode.Turbo,
                AutoStart: true,
                TouchpadFeature: true,
                TouchpadEdgeSliders: false,
                MiButtonUnused: false,
                QuickPanelDefault: true,
                UpdateTag: null,
                UpdateUrl: null);

            var recs = HomeRecommendations.Evaluate(ctx, forkCfg, t0);
            recs.Should().HaveCount(4);
            recs.Select(r => r.Id).Should().OnlyHaveUniqueItems();
            recs.Select(r => r.Id).Should().NotContain(["autostart_enable", "mi_button_setup", "care_limit_ac"]);
            recs.Select(r => r.Id).Should().Contain(["care_enable", "thermal_battery", "brightness_battery", "energy_saver_sync"]);

            // 1-week snooze hides item until 7 days pass, permanent dismissal keeps hidden indefinitely
            HomeRecommendations.DismissForOneWeek(forkCfg, "care_enable", t0, save: false);
            HomeRecommendations.DismissPermanently(forkCfg, "thermal_battery", save: false);
            forkCfg.SaveTo(file);

            var loaded = ForkConfig.LoadFrom(file);
            var afterDismiss = HomeRecommendations.Evaluate(ctx, loaded, t0 + 1000);
            afterDismiss.Select(r => r.Id).Should().NotContain(["care_enable", "thermal_battery"]);
            HomeRecommendations.HasActiveDismissals(loaded, t0 + 1000).Should().BeTrue();

            // After 8 days, 1-week snoozed recommendation returns while permanent stays hidden
            var afterWeek = HomeRecommendations.Evaluate(ctx, loaded, t0 + HomeRecommendations.OneWeekMs + 1000);
            afterWeek.Select(r => r.Id).Should().Contain("care_enable");
            afterWeek.Select(r => r.Id).Should().NotContain("thermal_battery");

            // Resetting dismissals makes permanent recommendation eligible again
            HomeRecommendations.ResetDismissals(loaded, save: false);
            HomeRecommendations.HasActiveDismissals(loaded, t0).Should().BeFalse();
            var afterReset = HomeRecommendations.Evaluate(ctx, loaded, t0 + 1000);
            afterReset.Select(r => r.Id).Should().Contain(["care_enable", "thermal_battery"]);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* ignore */ }
        }
    }
}

using FluentAssertions;
using XiControl.Extensions;
using XiControl.Wmi;
using Xunit;

namespace XiControl.Tests;

public sealed class Reliability031Tests
{
    [Theory]
    [InlineData(1.0, 1.0)]
    [InlineData(1.25, 1.0)]
    [InlineData(1.5, 2.0)]
    [InlineData(1.75, 2.0)]
    [InlineData(2.0, 2.0)]
    [InlineData(2.5, 3.0)]
    public void DisplayGeometry_BorderThicknessDipForScale_MapsToExactPhysicalPixels(
        double dpiScale, double expectedPhysicalPx)
    {
        double borderDip = DisplayGeometry.BorderThicknessDipForScale(dpiScale);
        double physicalPx = borderDip * dpiScale;

        physicalPx.Should().BeApproximately(expectedPhysicalPx, 1e-9);
    }

    [Fact]
    public void ForkConfig_LoadFrom_HandlesMissingEmptyCorruptAndNullFieldsGracefully()
    {
        string root = Path.Combine(Path.GetTempPath(), "MiManager031_Load_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // 1. Missing file -> clean defaults
            var missing = ForkConfig.LoadFrom(Path.Combine(root, "does-not-exist.json"));
            missing.AppTheme.Should().Be("system");
            missing.EnergySaverEcoSync.Should().BeTrue();
            missing.FiveFingerPinchScreenshot.Should().BeTrue();
            missing.QuickShareTileVisible.Should().BeTrue();
            missing.QuickShareProvider.Should().Be("google");
            missing.DismissedRecommendations.Should().NotBeNull();
            missing.CustomShortcuts.Should().NotBeNull();

            // 2. Empty file -> clean defaults
            string emptyFile = Path.Combine(root, "empty.json");
            File.WriteAllText(emptyFile, "   \r\n");
            var empty = ForkConfig.LoadFrom(emptyFile);
            empty.AppTheme.Should().Be("system");
            empty.EnergySaverEcoSync.Should().BeTrue();

            // 3. Corrupt JSON -> clean defaults
            string corruptFile = Path.Combine(root, "corrupt.json");
            File.WriteAllText(corruptFile, "{ \"AppTheme\": \"dark\", ");
            var corrupt = ForkConfig.LoadFrom(corruptFile);
            corrupt.AppTheme.Should().Be("system");
            corrupt.EnergySaverEcoSync.Should().BeTrue();

            // 4. Null collections, invalid enum strings, whitespace entries, mixed-case recommendation keys
            string dirtyFile = Path.Combine(root, "dirty.json");
            File.WriteAllText(dirtyFile, """
                {
                  "AppTheme": "NeonPurple",
                  "QuickShareProvider": "unknown_vendor",
                  "QuickPanelModules": ["", "  "],
                  "HomeCards": ["power_controls", " ", "POWER_CONTROLS"],
                  "DismissedRecommendations": { "Care_Enable": 9223372036854775807 },
                  "CustomShortcuts": null
                }
                """);
            var normalized = ForkConfig.LoadFrom(dirtyFile);
            normalized.AppTheme.Should().Be("system");
            normalized.QuickShareProvider.Should().Be("google");
            normalized.QuickPanelModules.Should().BeNull();
            normalized.HomeCards.Should().Equal(["power_controls"]);
            normalized.CustomShortcuts.Should().NotBeNull();
            normalized.DismissedRecommendations.Should().ContainKey("care_enable");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void ForkConfig_MigrateLegacyEnergySaverThresholds_MovesThresholdsToRecoveryStoreAndClearsExtensionsJson()
    {
        string root = Path.Combine(Path.GetTempPath(), "MiManager031_Migrate_" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(root, "extensions.json");
        try
        {
            var cfg = new ForkConfig
            {
                AppTheme = "dark",
                SavedEnergySaverDcThreshold = 30,
                SavedEnergySaverAcThreshold = 0,
            };
            cfg.SaveTo(file);

            var scheme = Guid.NewGuid();
            var store = new InMemoryRecoveryStore();
            bool migrated = cfg.MigrateLegacyEnergySaverThresholds(
                store,
                getActiveScheme: () => scheme,
                saveIfMigrated: true,
                savePath: file);

            migrated.Should().BeTrue();
            cfg.SavedEnergySaverDcThreshold.Should().BeNull();
            cfg.SavedEnergySaverAcThreshold.Should().BeNull();

            var stored = store.Load();
            stored.Should().NotBeNull();
            stored!.SchemeGuid.Should().Be(scheme);
            stored.OriginalDcThreshold.Should().Be(30);
            stored.OriginalAcThreshold.Should().Be(0);
            stored.ForcedActive.Should().BeFalse();

            string diskJson = File.ReadAllText(file);
            diskJson.Should().NotContain("SavedEnergySaverDcThreshold");
            diskJson.Should().NotContain("SavedEnergySaverAcThreshold");

            // Must NOT overwrite an existing valid recovery store entry!
            var existingScheme = Guid.NewGuid();
            var existingStore = new InMemoryRecoveryStore();
            existingStore.Save(new EnergySaverRecoveryState
            {
                SchemeGuid = existingScheme,
                OriginalDcThreshold = 20,
                OriginalAcThreshold = 0,
                ForcedActive = true,
            });
            var secondCfg = new ForkConfig
            {
                SavedEnergySaverDcThreshold = 45,
                SavedEnergySaverAcThreshold = 10,
            };
            secondCfg.MigrateLegacyEnergySaverThresholds(
                existingStore,
                getActiveScheme: () => Guid.NewGuid(),
                saveIfMigrated: false);

            secondCfg.SavedEnergySaverDcThreshold.Should().BeNull();
            secondCfg.SavedEnergySaverAcThreshold.Should().BeNull();
            existingStore.Load()!.SchemeGuid.Should().Be(existingScheme);
            existingStore.Load()!.OriginalDcThreshold.Should().Be(20);
            existingStore.Load()!.OriginalAcThreshold.Should().Be(0);
            existingStore.Load()!.ForcedActive.Should().BeTrue();
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void ForkConfig_ResetUserPreferences_ResetsUserSettingsAndPreservesIntegralDefaultsAndMigrationFlag()
    {
        var cfg = new ForkConfig
        {
            AppTheme = "dark",
            ModernBottomOsdMigrated = true,
            EnergySaverEcoSync = false,
            FiveFingerPinchScreenshot = false,
            QuickPanelModules = ["volume_slider"],
            HomeCards = ["recommendations"],
            DismissedRecommendations = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { ["care_enable"] = long.MaxValue },
            QuickShareTileVisible = false,
            QuickShareProvider = "samsung",
            CustomShortcuts = new Dictionary<string, string> { ["snap"] = "Ctrl+Alt+S" },
        };

        cfg.ResetUserPreferences(preserveMigrationState: true, save: false);

        cfg.AppTheme.Should().Be("system");
        cfg.ModernBottomOsdMigrated.Should().BeTrue();
        cfg.EnergySaverEcoSync.Should().BeTrue();
        cfg.FiveFingerPinchScreenshot.Should().BeTrue();
        cfg.QuickPanelModules.Should().BeNull();
        cfg.HomeCards.Should().BeNull();
        cfg.DismissedRecommendations.Should().BeEmpty();
        cfg.QuickShareTileVisible.Should().BeTrue();
        cfg.QuickShareProvider.Should().Be("google");
        cfg.CustomShortcuts.Should().BeEmpty();
    }

    [Fact]
    public void FactoryReset_DeletingExtensionsJson_PreservesIntegralDefaultsAndEnergySaverRecovery()
    {
        string root = Path.Combine(Path.GetTempPath(), "MiManager031_Reset_" + Guid.NewGuid().ToString("N"));
        string roamingDir = Path.Combine(root, "Roaming");
        string localDir = Path.Combine(root, "Local");
        Directory.CreateDirectory(roamingDir);
        Directory.CreateDirectory(localDir);

        string extPath = Path.Combine(roamingDir, "extensions.json");
        string recPath = Path.Combine(localDir, "energy-saver-recovery.json");

        try
        {
            var initialCfg = new ForkConfig
            {
                AppTheme = "light",
                EnergySaverEcoSync = false,
                FiveFingerPinchScreenshot = false,
                QuickPanelModules = ["charge_care"],
                HomeCards = ["power_controls"],
                QuickShareTileVisible = false,
                QuickShareProvider = "samsung",
            };
            initialCfg.SaveTo(extPath);

            var recStore = new FileEnergySaverRecoveryStore(recPath);
            recStore.Save(new EnergySaverRecoveryState
            {
                SchemeGuid = Guid.NewGuid(),
                OriginalDcThreshold = 25,
                OriginalAcThreshold = 0,
                ForcedActive = true,
            });

            // Simulate Factory Reset deleting only %APPDATA%\Mi Manager\extensions.json
            File.Delete(extPath);

            File.Exists(recPath).Should().BeTrue();
            var resetCfg = ForkConfig.LoadFrom(extPath);
            resetCfg.AppTheme.Should().Be("system");
            resetCfg.EnergySaverEcoSync.Should().BeTrue();
            resetCfg.FiveFingerPinchScreenshot.Should().BeTrue();
            resetCfg.QuickPanelModules.Should().BeNull();
            resetCfg.HomeCards.Should().BeNull();
            resetCfg.QuickShareTileVisible.Should().BeTrue();
            resetCfg.QuickShareProvider.Should().Be("google");

            // EnergySaverSync on startup recovers forced OS Energy Saver thresholds from LocalAppData
            var mifs = new FakeMifsClient { Mode = PerfMode.Auto };
            var power = new FakePowerEvents();
            bool osSaver = true;

            using var sync = new EnergySaverSync(
                resetCfg,
                m => mifs.Mode = m,
                mifs,
                power,
                readOsSaver: () => osSaver,
                writeOsSaver: on => osSaver = on,
                isThreshold100: () => osSaver,
                postUi: a => a(),
                runBg: a => a(),
                nowTick: () => 50_000,
                resumeSettleMs: 0,
                recoveryStore: recStore,
                delayAsync: (_, _) => Task.CompletedTask);

            sync.RecoverIfNeededOnStartup();

            osSaver.Should().BeFalse();
            resetCfg.SavedEnergySaverDcThreshold.Should().BeNull();
            resetCfg.SavedEnergySaverAcThreshold.Should().BeNull();
            File.Exists(extPath).Should().BeFalse();
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void DisplayGeometry_ComputeBottomAnchoredFrame_MaintainsExactBottomInvariantAcrossSCurve()
    {
        const int anchorBottomY = 1020;
        const int compactH = 400;
        const int editH = 620;

        static double CubicInOut(double t) =>
            t < 0.5 ? 4.0 * t * t * t : 1.0 - Math.Pow(-2.0 * t + 2.0, 3.0) * 0.5;

        // 1. Expand: height rises monotonically, Y drops monotonically, Y + Height == anchorBottomY always
        int prevY = anchorBottomY - compactH;
        int prevH = compactH;
        for (int step = 0; step <= 60; step++)
        {
            double eased = CubicInOut(step / 60.0);
            var (y, h) = DisplayGeometry.ComputeBottomAnchoredFrame(anchorBottomY, compactH, editH, eased);
            (y + h).Should().Be(anchorBottomY);
            h.Should().BeGreaterThanOrEqualTo(prevH);
            y.Should().BeLessThanOrEqualTo(prevY);
            prevY = y;
            prevH = h;
        }
        prevH.Should().Be(editH);
        prevY.Should().Be(anchorBottomY - editH);

        // 2. Contract: height drops monotonically, Y rises monotonically, Y + Height == anchorBottomY always
        for (int step = 0; step <= 60; step++)
        {
            double eased = CubicInOut(step / 60.0);
            var (y, h) = DisplayGeometry.ComputeBottomAnchoredFrame(anchorBottomY, editH, compactH, eased);
            (y + h).Should().Be(anchorBottomY);
            h.Should().BeLessThanOrEqualTo(prevH);
            y.Should().BeGreaterThanOrEqualTo(prevY);
            prevY = y;
            prevH = h;
        }
        prevH.Should().Be(compactH);
        prevY.Should().Be(anchorBottomY - compactH);
    }

    private sealed class InMemoryRecoveryStore : IEnergySaverRecoveryStore
    {
        private EnergySaverRecoveryState? _state;
        public EnergySaverRecoveryState? Load() => _state;
        public void Save(EnergySaverRecoveryState state) => _state = state;
        public void Clear() => _state = null;
    }
}

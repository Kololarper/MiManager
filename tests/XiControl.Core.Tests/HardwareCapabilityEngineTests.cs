using FluentAssertions;
using XiControl.SystemIntegration;
using Xunit;

namespace XiControl.Core.Tests;

public sealed class HardwareCapabilityEngineTests : IDisposable
{
    private readonly string _dir;
    private readonly string _cachePath;

    public HardwareCapabilityEngineTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "MiMgr_CapEngine_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _cachePath = Path.Combine(_dir, HardwareCapabilityEngine.CacheFileName);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public void InitializeAndStart_FirstLaunch_ProbesPersists_AndSecondLaunchReusesCache()
    {
        int probeCalls = 0;
        var now = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

        HardwareCapabilityReport Probe(string fp, DateTimeOffset ts)
        {
            probeCalls++;
            return new HardwareCapabilityReport
            {
                HardwareFingerprint = fp,
                DetectedAtUtc = ts,
                BatteryCare = FeatureSupportState.Supported,
                PerformanceModes = FeatureSupportState.Supported,
                KeyboardBacklight = FeatureSupportState.Unknown,
                NumpadBacklight = FeatureSupportState.Unknown,
                AmbientLightSensor = FeatureSupportState.Supported,
                AutoBrightness = FeatureSupportState.Supported,
                TouchpadGestures = FeatureSupportState.Supported,
                SupportedRefreshRatesHz = [60, 120],
            };
        }

        using (var engine1 = new HardwareCapabilityEngine(() => "TM2424|BIOS1", Probe, _cachePath, TimeSpan.FromHours(6), () => now))
        {
            var r1 = engine1.InitializeAndStart();
            r1.BatteryCare.Should().Be(FeatureSupportState.Supported);
            r1.HardwareFingerprint.Should().Be("TM2424|BIOS1");
            probeCalls.Should().Be(1);
            File.Exists(_cachePath).Should().BeTrue();
        }

        // Second launch 1 hour later with same fingerprint reuses cache without probing
        using (var engine2 = new HardwareCapabilityEngine(() => "TM2424|BIOS1", Probe, _cachePath, TimeSpan.FromHours(6), () => now.AddHours(1)))
        {
            var r2 = engine2.InitializeAndStart();
            r2.BatteryCare.Should().Be(FeatureSupportState.Supported);
            r2.SupportedRefreshRatesHz.Should().Equal([60, 120]);
            probeCalls.Should().Be(1);
        }
    }

    [Fact]
    public void InitializeAndStart_FingerprintChanged_RedetectsAndRaisesChanged()
    {
        int probeCalls = 0;
        string fp = "TM2424|BIOS1";
        var now = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

        HardwareCapabilityReport Probe(string f, DateTimeOffset ts)
        {
            probeCalls++;
            return new HardwareCapabilityReport
            {
                HardwareFingerprint = f,
                DetectedAtUtc = ts,
                BatteryCare = f.EndsWith("BIOS2") ? FeatureSupportState.Supported : FeatureSupportState.Unsupported,
            };
        }

        using (var engine1 = new HardwareCapabilityEngine(() => fp, Probe, _cachePath, TimeSpan.FromHours(6), () => now))
        {
            engine1.InitializeAndStart().BatteryCare.Should().Be(FeatureSupportState.Unsupported);
        }

        fp = "TM2424|BIOS2";
        HardwareCapabilityReport? raised = null;
        using (var engine2 = new HardwareCapabilityEngine(() => fp, Probe, _cachePath, TimeSpan.FromHours(6), () => now.AddMinutes(5)))
        {
            engine2.Changed += r => raised = r;
            var r2 = engine2.InitializeAndStart();
            r2.BatteryCare.Should().Be(FeatureSupportState.Supported);
            raised.Should().NotBeNull();
            raised!.HardwareFingerprint.Should().Be("TM2424|BIOS2");
            probeCalls.Should().Be(2);
        }
    }

    [Fact]
    public void RefreshNow_OnlyRaisesChangedWhenCapabilitiesDiffer()
    {
        var state = FeatureSupportState.Supported;
        int changedCount = 0;
        var now = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

        using var engine = new HardwareCapabilityEngine(
            () => "TM2424|BIOS1",
            (fp, ts) => new HardwareCapabilityReport
            {
                HardwareFingerprint = fp,
                DetectedAtUtc = ts,
                BatteryCare = state,
            },
            _cachePath,
            TimeSpan.FromHours(6),
            () => now);

        engine.Changed += _ => changedCount++;
        engine.InitializeAndStart();
        changedCount.Should().Be(1);

        // Same result -> no duplicate Changed event
        engine.RefreshNow();
        changedCount.Should().Be(1);

        // Capability changed -> raises Changed
        state = FeatureSupportState.Unsupported;
        engine.RefreshNow();
        changedCount.Should().Be(2);
    }

    [Fact]
    public void InitializeAndStart_CorruptCache_RecoversAndReprobes()
    {
        File.WriteAllText(_cachePath, "{ not valid json");
        using var engine = new HardwareCapabilityEngine(
            () => "TM2424|BIOS1",
            (fp, ts) => new HardwareCapabilityReport
            {
                HardwareFingerprint = fp,
                DetectedAtUtc = ts,
                PerformanceModes = FeatureSupportState.Supported,
            },
            _cachePath);

        var report = engine.InitializeAndStart();
        report.PerformanceModes.Should().Be(FeatureSupportState.Supported);
    }

    [Fact]
    public void CapabilitiesSnapshot_DefaultsToUnknown_NeverUnsupported()
    {
        var empty = XiControl.Contracts.CapabilitiesSnapshot.Empty;
        empty.GetFeatureState(r => r.BatteryCare).Should().Be(FeatureSupportState.Unknown);
        empty.GetFeatureState(r => r.KeyboardBacklight).Should().Be(FeatureSupportState.Unknown);
        empty.GetFeatureState(r => r.NumpadBacklight).Should().Be(FeatureSupportState.Unknown);
        empty.GetFeatureState(r => r.TouchpadToggle).Should().Be(FeatureSupportState.Unknown);
    }

    [Fact]
    public void ResolveFeature_AppliesForceEnabledAndForceDisabled_AndMarksOverridden()
    {
        var caps = new XiControl.Contracts.CapabilitiesSnapshot
        {
            FeatureCapabilities = new HardwareCapabilityReport
            {
                BatteryCare = FeatureSupportState.Unsupported,
                TouchpadToggle = FeatureSupportState.Supported,
            },
        };

        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["BatteryCare"] = "ForceEnabled",
            ["TouchpadToggle"] = "ForceDisabled",
        };

        caps.ResolveFeature("BatteryCare", r => r.BatteryCare, overrides)
            .Should().Be((FeatureSupportState.Supported, true));
        caps.ResolveFeature("TouchpadToggle", r => r.TouchpadToggle, overrides)
            .Should().Be((FeatureSupportState.Unsupported, true));

        // Automatic (not in dictionary) uses detected state with IsOverridden = false
        caps.ResolveFeature("BatteryCare", r => r.BatteryCare, null)
            .Should().Be((FeatureSupportState.Unsupported, false));
        caps.ResolveFeature("TouchpadToggle", r => r.TouchpadToggle, null)
            .Should().Be((FeatureSupportState.Supported, false));
    }
}

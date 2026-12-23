using FluentAssertions;
using XiControl.Extensions;
using Xunit;

namespace XiControl.Core.Tests;

public sealed class ConfigurationManagerTests : IDisposable
{
    private readonly string _dir;

    public ConfigurationManagerTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "MiMgr_ConfigMgr_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public void Domains_ClassifiesAllEightDomains_AndProtectsSystemRecovery()
    {
        ConfigurationManager.Domains.Should().HaveCount(8);
        var recovery = ConfigurationManager.Domains.Single(d => d.Domain == ConfigurationDomain.SystemRecovery);
        recovery.IsProtectedFromOrdinaryReset.Should().BeTrue();
        recovery.IsBackendOwned.Should().BeTrue();

        ConfigurationManager.Domains
            .Where(d => d.Domain != ConfigurationDomain.SystemRecovery)
            .Should().AllSatisfy(d => d.IsProtectedFromOrdinaryReset.Should().BeFalse());
    }

    [Fact]
    public void ResetAllSettings_ClearsUserDomainsAndOverrides_AndPreservesSystemRecovery()
    {
        string extPath = Path.Combine(_dir, "extensions.json");
        string recoveryPath = Path.Combine(_dir, "system-recovery.json");
        File.WriteAllText(recoveryPath, "{\"EnergySaver\":{\"ForcedActive\":true}}");

        var fork = ForkConfig.LoadFrom(extPath);
        var uiPrefs = new UiPreferencesService(fork);
        uiPrefs.SetAppTheme("dark");
        uiPrefs.SetQuickPanelModules(["eco", "quiet"]);
        uiPrefs.SetHomeCards(["hero"]);
        uiPrefs.SetShowDeveloperOptionsInSidebar(true);
        uiPrefs.SetDebugModeEnabled(true);
        uiPrefs.SetCapabilityOverride("BatteryCare", "ForceEnabled");
        uiPrefs.DismissRecommendationForOneWeek("rec_test", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        var result = ConfigurationManager.ResetAllSettings(uiPrefs, includeDeveloperOverrides: true);

        result.Succeeded.Should().BeTrue();
        result.PreservedDomains.Should().Contain(ConfigurationDomain.SystemRecovery);

        var after = uiPrefs.Current;
        after.AppTheme.Should().Be("system");
        after.QuickPanelModules.Should().BeNull();
        after.HomeCards.Should().BeNull();
        after.ShowDeveloperOptionsInSidebar.Should().BeFalse();
        after.DebugModeEnabled.Should().BeFalse();
        after.CapabilityOverrides.Should().BeNull();
        after.DismissedRecommendations.Should().BeEmpty();

        // System recovery journal must stay completely untouched
        File.Exists(recoveryPath).Should().BeTrue();
        File.ReadAllText(recoveryPath).Should().Contain("ForcedActive");
    }

    [Fact]
    public void FactoryResetUserData_DeletesCapabilityCache_AndPreservesSystemRecovery()
    {
        string extPath = Path.Combine(_dir, "extensions.json");
        string cachePath = Path.Combine(_dir, "hardware-capabilities.json");
        string recoveryPath = Path.Combine(_dir, "system-recovery.json");
        File.WriteAllText(cachePath, "{\"HardwareFingerprint\":\"TM2424|B1\"}");
        File.WriteAllText(recoveryPath, "{\"AwakeLid\":{\"OriginalLidAc\":1}}");

        var fork = ForkConfig.LoadFrom(extPath);
        var uiPrefs = new UiPreferencesService(fork);
        uiPrefs.SetAppTheme("light");
        uiPrefs.SetCapabilityOverride("TouchpadToggle", "ForceDisabled");

        var result = ConfigurationManager.FactoryResetUserData(uiPrefs, cachePath);

        result.Succeeded.Should().BeTrue();
        result.PreservedDomains.Should().Contain(ConfigurationDomain.SystemRecovery);
        File.Exists(cachePath).Should().BeFalse();
        File.Exists(recoveryPath).Should().BeTrue();
        uiPrefs.Current.AppTheme.Should().Be("system");
        uiPrefs.Current.CapabilityOverrides.Should().BeNull();
    }
}

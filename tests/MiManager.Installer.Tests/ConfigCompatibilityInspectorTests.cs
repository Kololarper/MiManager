using FluentAssertions;
using MiManager.Installer.Core;
using Xunit;

namespace MiManager.Installer.Tests;

public sealed class ConfigCompatibilityInspectorTests : IDisposable
{
    private readonly string _tempDir;
    private readonly PayloadManifest _manifest = new()
    {
        AppVersion = "0.10.0",
        MinUpgradeFromVersion = "0.4.0",
        SupportedConfigSchemaVersion = 1,
    };

    public ConfigCompatibilityInspectorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"MiCfgCompat-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public void Inspect_NoConfigFiles_IsCompatible()
    {
        var report = ConfigCompatibilityInspector.Inspect(_tempDir, null, _manifest);
        report.Status.Should().Be(ConfigCompatibilityStatus.Compatible);
        report.HasConfigFiles.Should().BeFalse();
    }

    [Fact]
    public void Inspect_LegacyPre0100ConfigWithoutMetadata_IsCompatible()
    {
        File.WriteAllText(Path.Combine(_tempDir, "extensions.json"), """
            {
              "AppTheme": "dark",
              "QuickPanelModules": ["charge_care", "perf_modes", "brightness_slider"]
            }
            """);

        var report = ConfigCompatibilityInspector.Inspect(_tempDir, "0.9.1", _manifest);
        report.Status.Should().Be(ConfigCompatibilityStatus.Compatible);
        report.HasConfigFiles.Should().BeTrue();
        report.DetectedOrigin.Should().BeNull();
    }

    [Fact]
    public void Inspect_Official0100Config_IsCompatible()
    {
        File.WriteAllText(Path.Combine(_tempDir, "extensions.json"), """
            {
              "ConfigSchemaVersion": 1,
              "ConfigOrigin": "MiManager",
              "WrittenByVersion": "0.10.0",
              "AppTheme": "system"
            }
            """);

        var report = ConfigCompatibilityInspector.Inspect(_tempDir, "0.10.0", _manifest);
        report.Status.Should().Be(ConfigCompatibilityStatus.Compatible);
        report.DetectedOrigin.Should().Be("MiManager");
        report.DetectedSchemaVersion.Should().Be(1);
    }

    [Fact]
    public void Inspect_TooOldVersion_RequiresCleanInstall()
    {
        File.WriteAllText(Path.Combine(_tempDir, "extensions.json"), """
            {
              "ConfigSchemaVersion": 1,
              "ConfigOrigin": "MiManager",
              "WrittenByVersion": "0.3.2"
            }
            """);

        var report = ConfigCompatibilityInspector.Inspect(_tempDir, "0.3.2", _manifest);
        report.RequiresCleanInstall.Should().BeTrue();
        report.Reason.Should().Contain("0.3.2").And.Contain("0.4.0");
    }

    [Fact]
    public void Inspect_ForeignForkOrigin_RequiresCleanInstall()
    {
        File.WriteAllText(Path.Combine(_tempDir, "extensions.json"), """
            {
              "ConfigSchemaVersion": 1,
              "ConfigOrigin": "SomeOtherFork",
              "WrittenByVersion": "0.10.0"
            }
            """);

        var report = ConfigCompatibilityInspector.Inspect(_tempDir, "0.10.0", _manifest);
        report.RequiresCleanInstall.Should().BeTrue();
        report.Reason.Should().Contain("SomeOtherFork");
    }

    [Fact]
    public void Inspect_NewerUnsupportedSchema_RequiresCleanInstall()
    {
        File.WriteAllText(Path.Combine(_tempDir, "extensions.json"), """
            {
              "ConfigSchemaVersion": 9,
              "ConfigOrigin": "MiManager",
              "WrittenByVersion": "2.0.0"
            }
            """);

        var report = ConfigCompatibilityInspector.Inspect(_tempDir, "2.0.0", _manifest);
        report.RequiresCleanInstall.Should().BeTrue();
        report.Reason.Should().Contain("v9");
    }

    [Fact]
    public void Inspect_CorruptJson_RequiresCleanInstall()
    {
        File.WriteAllText(Path.Combine(_tempDir, "config.json"), "{ invalid json");

        var report = ConfigCompatibilityInspector.Inspect(_tempDir, "0.9.1", _manifest);
        report.RequiresCleanInstall.Should().BeTrue();
        report.Reason.Should().Contain("config.json");
    }

    [Fact]
    public void BackupAndResetConfigs_BacksUpAndDeletesUserConfigs_PreservesRecoveryFiles()
    {
        File.WriteAllText(Path.Combine(_tempDir, "config.json"), "{\"a\":1}");
        File.WriteAllText(Path.Combine(_tempDir, "extensions.json"), "{\"b\":2}");
        File.WriteAllText(Path.Combine(_tempDir, "backend-extensions.json"), "{\"c\":3}");
        File.WriteAllText(Path.Combine(_tempDir, "system-recovery.json"), "{\"keep\":true}");
        File.WriteAllText(Path.Combine(_tempDir, "energy-saver-recovery.json"), "{\"keep\":true}");

        var (backupDir, removed) = ConfigCompatibilityInspector.BackupAndResetConfigs(_tempDir, "0.3.1", new InstallerLogger());

        removed.Should().Be(3);
        backupDir.Should().NotBeNull();
        Directory.Exists(backupDir!).Should().BeTrue();
        File.Exists(Path.Combine(backupDir!, "config.json")).Should().BeTrue();
        File.Exists(Path.Combine(backupDir!, "extensions.json")).Should().BeTrue();
        File.Exists(Path.Combine(backupDir!, "backend-extensions.json")).Should().BeTrue();

        File.Exists(Path.Combine(_tempDir, "config.json")).Should().BeFalse();
        File.Exists(Path.Combine(_tempDir, "extensions.json")).Should().BeFalse();
        File.Exists(Path.Combine(_tempDir, "backend-extensions.json")).Should().BeFalse();

        File.Exists(Path.Combine(_tempDir, "system-recovery.json")).Should().BeTrue();
        File.Exists(Path.Combine(_tempDir, "energy-saver-recovery.json")).Should().BeTrue();
    }
}

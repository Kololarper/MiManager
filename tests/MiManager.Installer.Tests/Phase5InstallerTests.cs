using System.Text.Json;
using FluentAssertions;
using MiManager.Installer.Core;
using Xunit;

namespace MiManager.Installer.Tests;

public sealed class Phase5InstallerTests : IDisposable
{
    private readonly string _root;
    private readonly string _installDir;
    private readonly UserSessionContext _user;

    public Phase5InstallerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "MiMgr_Phase5_" + Guid.NewGuid().ToString("N"));
        _installDir = Path.Combine(_root, "Install");
        Directory.CreateDirectory(_installDir);
        Directory.CreateDirectory(Path.Combine(_root, "LocalAppData", "Mi Manager"));
        Directory.CreateDirectory(Path.Combine(_root, "AppData", "Mi Manager"));
        File.WriteAllText(Path.Combine(_installDir, "MiHardwareService.exe"), "stub");

        _user = new UserSessionContext
        {
            AppDataDir = Path.Combine(_root, "AppData"),
            LocalAppDataDir = Path.Combine(_root, "LocalAppData"),
            StartMenuProgramsDir = Path.Combine(_root, "Programs"),
            UserSid = "S-1-5-21-123456-7890-1001",
            UserName = @"TESTPC\User",
        };
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public void MmhpTaskXml_AlwaysAllowsOnDemand_UsesHighestAvailableAndInteractiveToken_AndTogglesLogonTrigger()
    {
        string exe = Path.Combine(_installDir, "MiHardwareService.exe");

        string xmlOff = WindowsComponentRegistrar.BuildMmhpTaskXml(exe, _user, enableLogonTrigger: false);
        xmlOff.Should().Contain("<LogonType>InteractiveToken</LogonType>");
        xmlOff.Should().Contain("<RunLevel>HighestAvailable</RunLevel>");
        xmlOff.Should().Contain("<AllowStartOnDemand>true</AllowStartOnDemand>");
        xmlOff.Should().Contain("<MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>");
        xmlOff.Should().Contain("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>");
        xmlOff.Should().Contain("<UserId>S-1-5-21-123456-7890-1001</UserId>");
        xmlOff.Should().NotContain("<LogonTrigger>");

        string xmlOn = WindowsComponentRegistrar.BuildMmhpTaskXml(exe, _user, enableLogonTrigger: true);
        xmlOn.Should().Contain("<LogonTrigger>");
        xmlOn.Should().Contain("<Enabled>true</Enabled>");
        xmlOn.Should().Contain("<AllowStartOnDemand>true</AllowStartOnDemand>");
    }

    [Fact]
    public void ComponentRegistrar_RegistersOnDemandTaskWithUserSid_PreservesExistingLogonTriggerOnUpgrade_AndRemovesOnUninstall()
    {
        var runner = new FakeTaskSchedulerRunner();
        var log = new InstallerLogger();
        var registrar = new WindowsComponentRegistrar(log, runner);

        var manifest = new PayloadManifest
        {
            Components =
            [
                new ComponentDescriptor
                {
                    Id = "gui",
                    DisplayName = "Mi Manager Desktop App",
                    Kind = ComponentKind.DesktopGui,
                    RelativeExecutable = "MiManager.exe",
                    RequiresElevation = false,
                    StartupRegistration = StartupRegistrationKind.StartMenuShortcut,
                    StartupTargetName = "Mi Manager.lnk",
                    EnabledByDefault = true,
                },
                new ComponentDescriptor
                {
                    Id = "mmhp",
                    DisplayName = "Mi Hardware Service",
                    Kind = ComponentKind.HardwareScheduledTask,
                    RelativeExecutable = "MiHardwareService.exe",
                    RequiresElevation = true,
                    StartupRegistration = StartupRegistrationKind.ScheduledTask,
                    StartupTargetName = "MiManager_MMHP_{UserSid}",
                    EnabledByDefault = false,
                },
            ],
        };

        // Fresh install: autostart off, on-demand task STILL registered
        registrar.RegisterComponents(_installDir, manifest, _user);
        string expectedTask = "MiManager_MMHP_S-1-5-21-123456-7890-1001";
        runner.CreatedXml.Should().ContainKey(expectedTask);
        runner.CreatedXml[expectedTask].Should().NotContain("<LogonTrigger>");

        // Enable logon trigger via explicit toggle
        registrar.SetMmhpLogonTrigger(_installDir, "MiHardwareService.exe", _user, enableLogonTrigger: true).Should().BeTrue();
        runner.CreatedXml[expectedTask].Should().Contain("<LogonTrigger>");

        // Repair/upgrade preserves existing LogonTrigger
        registrar.RegisterComponents(_installDir, manifest, _user);
        runner.CreatedXml[expectedTask].Should().Contain("<LogonTrigger>");

        // Disabling autostart removes LogonTrigger while keeping the on-demand task registered
        registrar.SetMmhpLogonTrigger(_installDir, "MiHardwareService.exe", _user, enableLogonTrigger: false).Should().BeTrue();
        runner.CreatedXml.Should().ContainKey(expectedTask);
        runner.CreatedXml[expectedTask].Should().NotContain("<LogonTrigger>");
        runner.CreatedXml[expectedTask].Should().Contain("<AllowStartOnDemand>true</AllowStartOnDemand>");

        // Uninstall deletes MiManager_MMHP_<UserSid> and legacy XiControl_<UserSid>
        runner.ExistingTasks.Add("XiControl_" + _user.UserSid);
        var state = new InstallState { Components = manifest.Components };
        registrar.UnregisterAllOwnedComponents(state, _user);
        runner.DeletedTasks.Should().Contain(expectedTask);
        runner.DeletedTasks.Should().Contain("XiControl_" + _user.UserSid);
    }

    [Fact]
    public void ComponentRegistrar_AccessDenied_ThrowsRecoverableInsufficientPermissions()
    {
        var runner = new FakeTaskSchedulerRunner { CreateExitCode = 5 };
        var registrar = new WindowsComponentRegistrar(new InstallerLogger(), runner);
        var manifest = new PayloadManifest
        {
            Components =
            [
                new ComponentDescriptor
                {
                    Id = "mmhp",
                    Kind = ComponentKind.HardwareScheduledTask,
                    RelativeExecutable = "MiHardwareService.exe",
                    StartupRegistration = StartupRegistrationKind.ScheduledTask,
                    StartupTargetName = "MiManager_MMHP_{UserSid}",
                },
            ],
        };

        var act = () => registrar.RegisterComponents(_installDir, manifest, _user);
        act.Should().Throw<InstallerException>()
            .Which.ErrorCode.Should().Be(InstallerErrorCode.InsufficientPermissions);
    }

    [Fact]
    public void RecoveryJournalRestorer_RestoresAllDomains_AndDeletesJournalOnlyWhenAllSucceed()
    {
        string journalPath = Path.Combine(_user.LocalAppDataDir, "Mi Manager", RecoveryJournalRestorer.JournalFileName);
        var scheme = Guid.NewGuid();
        var doc = new RecoveryJournalDocument
        {
            EnergySaver = new RecoveryJournalEnergySaver { SchemeGuid = scheme, OriginalDcThreshold = 30, OriginalAcThreshold = 0 },
            AwakeLid = new RecoveryJournalAwakeLid { SchemeGuid = scheme, OriginalLidAc = 1 },
            Touchpad = new RecoveryJournalHidDevice { DeviceId = @"ACPI\ELAN1200\1", PersistOff = true },
            Touchscreen = new RecoveryJournalHidDevice { DeviceId = @"HID\VID_1234\2", SoftOff = true },
            SuperCurtains = new RecoveryJournalSuperCurtains { BottomDeadZoneActive = true, EdgeCurtainsActive = true },
            OemServices = new RecoveryJournalOemServices
            {
                OriginalStartTypes = new(StringComparer.OrdinalIgnoreCase) { ["MiDeviceService"] = "Auto" },
                DisabledByUs = new(StringComparer.OrdinalIgnoreCase) { "MiDeviceService" },
            },
        };
        File.WriteAllText(journalPath, JsonSerializer.Serialize(doc));

        var ops = new FakeRecoveryOps();
        var restorer = new RecoveryJournalRestorer(ops, new InstallerLogger());

        var report = restorer.RestoreFromJournal(_user);
        report.AllRestored.Should().BeTrue();
        report.Warnings.Should().BeEmpty();
        report.RestoredDomains.Should().Be(6);

        ops.RestoredEnergySaver.Should().NotBeNull();
        ops.RestoredEnergySaver!.Value.Should().Be((scheme, (int?)30, (int?)0));
        ops.RestoredLid.Should().NotBeNull();
        ops.RestoredLid!.Value.Should().Be(((Guid?)scheme, 1));
        ops.EnabledDevices.Should().BeEquivalentTo(@"ACPI\ELAN1200\1", @"HID\VID_1234\2");
        ops.CleanedCurtains.Should().Be((true, true));
        ops.RestoredOemServices.Should().ContainKey("MiDeviceService").WhoseValue.Should().Be("Auto");

        File.Exists(journalPath).Should().BeFalse();
    }

    [Fact]
    public void RecoveryJournalRestorer_PartialFailure_PreservesUnrestoredDomainsAndEmitsWarnings()
    {
        string journalPath = Path.Combine(_user.LocalAppDataDir, "Mi Manager", RecoveryJournalRestorer.JournalFileName);
        var scheme = Guid.NewGuid();
        var doc = new RecoveryJournalDocument
        {
            EnergySaver = new RecoveryJournalEnergySaver { SchemeGuid = scheme, OriginalDcThreshold = 25, OriginalAcThreshold = 0 },
            SuperCurtains = new RecoveryJournalSuperCurtains { BottomDeadZoneActive = true, EdgeCurtainsActive = false },
            OemServices = new RecoveryJournalOemServices
            {
                OriginalStartTypes = new(StringComparer.OrdinalIgnoreCase) { ["MiDeviceService"] = "Manual" },
                DisabledByUs = new(StringComparer.OrdinalIgnoreCase) { "MiDeviceService" },
            },
        };
        File.WriteAllText(journalPath, JsonSerializer.Serialize(doc));

        var ops = new FakeRecoveryOps { FailCurtains = true, FailOemService = true };
        var restorer = new RecoveryJournalRestorer(ops, new InstallerLogger());

        var report = restorer.RestoreFromJournal(_user);
        report.AllRestored.Should().BeFalse();
        report.RestoredDomains.Should().Be(1);
        report.Warnings.Should().NotBeEmpty();

        File.Exists(journalPath).Should().BeTrue();
        var remaining = JsonSerializer.Deserialize<RecoveryJournalDocument>(File.ReadAllText(journalPath))!;
        remaining.EnergySaver.Should().BeNull();
        remaining.SuperCurtains.Should().NotBeNull();
        remaining.SuperCurtains!.BottomDeadZoneActive.Should().BeTrue();
        remaining.OemServices!.DisabledByUs.Should().Contain("MiDeviceService");
    }

    [Fact]
    public void RecoveryJournalRestorer_CorruptOrMissingJournal_HandlesSafelyWithoutCrashingOrDeletingEvidence()
    {
        var ops = new FakeRecoveryOps();
        var restorer = new RecoveryJournalRestorer(ops, new InstallerLogger());

        // Missing journal -> clean no-op
        var missing = restorer.RestoreFromJournal(_user);
        missing.AllRestored.Should().BeTrue();
        missing.RestoredDomains.Should().Be(0);

        // Corrupt journal -> warning + file preserved for inspection
        string journalPath = Path.Combine(_user.LocalAppDataDir, "Mi Manager", RecoveryJournalRestorer.JournalFileName);
        File.WriteAllText(journalPath, "{ invalid json");

        var corrupt = restorer.RestoreFromJournal(_user);
        corrupt.AllRestored.Should().BeFalse();
        corrupt.Warnings.Should().ContainSingle(w => w.Contains("corrupt", StringComparison.OrdinalIgnoreCase));
        File.Exists(journalPath).Should().BeTrue();
    }

    [Fact]
    public void RecoveryJournalRestorer_RestoresLegacyEnergySaverFile_WhenMainJournalMissing()
    {
        string legacyPath = Path.Combine(_user.LocalAppDataDir, "Mi Manager", RecoveryJournalRestorer.LegacyEnergySaverFileName);
        var scheme = Guid.NewGuid();
        var legacy = new RecoveryJournalEnergySaver { SchemeGuid = scheme, OriginalDcThreshold = 20, OriginalAcThreshold = 0 };
        File.WriteAllText(legacyPath, JsonSerializer.Serialize(legacy));

        var ops = new FakeRecoveryOps();
        var restorer = new RecoveryJournalRestorer(ops, new InstallerLogger());

        var report = restorer.RestoreFromJournal(_user);
        report.AllRestored.Should().BeTrue();
        report.RestoredDomains.Should().Be(1);
        ops.RestoredEnergySaver.Should().NotBeNull();
        ops.RestoredEnergySaver!.Value.Should().Be((scheme, (int?)20, (int?)0));
        File.Exists(legacyPath).Should().BeFalse();
    }

    [Fact]
    public void BuildInstallerScript_PublishesBothBinaries_AndDeclaresGuiAsInvokerPlusMmhpScheduledTask()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "tools", "build-installer.ps1")))
            dir = dir.Parent;
        dir.Should().NotBeNull();

        string script = File.ReadAllText(Path.Combine(dir!.FullName, "tools", "build-installer.ps1"));
        script.Should().Contain("XiControl.WinUI.csproj");
        script.Should().Contain("MiManager.Hardware.csproj");
        script.Should().Contain("MiManager_MMHP_{UserSid}");
        script.Should().Contain("MiHardwareService.exe");
        script.Should().Contain("HardwareScheduledTask");
        script.Should().Contain("requiresElevation = $false");
    }

    [Fact]
    public void RecoveryJournalRestorer_PartialFailure_PreservesForcedActiveAndPendingRestore_AndWarnsOnNullJson()
    {
        string localDir = Path.Combine(_user.LocalAppDataDir, "Mi Manager");
        string journalPath = Path.Combine(localDir, RecoveryJournalRestorer.JournalFileName);
        var scheme = Guid.NewGuid();

        string json = $$"""
            {
              "EnergySaver": {
                "SchemeGuid": "{{scheme}}",
                "OriginalDcThreshold": 20,
                "OriginalAcThreshold": 0,
                "ForcedActive": true,
                "PendingRestore": true
              },
              "AwakeLid": {
                "OriginalLidAc": 1
              }
            }
            """;
        File.WriteAllText(journalPath, json);

        // Fail EnergySaver restore so remaining journal is re-serialized with all fields intact
        var ops = new FakeRecoveryOps { FailEnergySaver = true };
        var restorer = new RecoveryJournalRestorer(ops, new InstallerLogger());
        var report = restorer.RestoreFromJournal(_user);

        report.AllRestored.Should().BeFalse();
        File.Exists(journalPath).Should().BeTrue();
        string persisted = File.ReadAllText(journalPath);
        persisted.Should().Contain("\"ForcedActive\": true");
        persisted.Should().Contain("\"PendingRestore\": true");

        // Literal "null" JSON must produce an explicit warning
        File.WriteAllText(journalPath, "null");
        var nullReport = restorer.RestoreFromJournal(_user);
        nullReport.AllRestored.Should().BeFalse();
        nullReport.Warnings.Should().ContainSingle(w => w.Contains("null", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class FakeTaskSchedulerRunner : ITaskSchedulerRunner
    {
        public Dictionary<string, string> CreatedXml { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> ExistingTasks { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> DeletedTasks { get; } = [];
        public int CreateExitCode { get; set; }

        public int Run(string arguments, out string stdOut)
        {
            stdOut = "";
            if (arguments.StartsWith("/create ", StringComparison.OrdinalIgnoreCase))
            {
                if (CreateExitCode != 0) return CreateExitCode;
                string tn = ExtractQuoted(arguments, "/tn");
                string xmlPath = ExtractQuoted(arguments, "/xml");
                CreatedXml[tn] = File.ReadAllText(xmlPath);
                ExistingTasks.Add(tn);
                return 0;
            }
            if (arguments.StartsWith("/query ", StringComparison.OrdinalIgnoreCase))
            {
                string tn = ExtractQuoted(arguments, "/tn");
                if (!ExistingTasks.Contains(tn)) return 1;
                if (arguments.Contains("/xml", StringComparison.OrdinalIgnoreCase) && CreatedXml.TryGetValue(tn, out string? xml))
                    stdOut = xml;
                return 0;
            }
            if (arguments.StartsWith("/delete ", StringComparison.OrdinalIgnoreCase))
            {
                string tn = ExtractQuoted(arguments, "/tn");
                ExistingTasks.Remove(tn);
                CreatedXml.Remove(tn);
                DeletedTasks.Add(tn);
                return 0;
            }
            return 1;
        }

        private static string ExtractQuoted(string args, string flag)
        {
            int idx = args.IndexOf(flag + " \"", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return "";
            int start = idx + flag.Length + 2;
            int end = args.IndexOf('"', start);
            return end > start ? args[start..end] : "";
        }
    }

    private sealed class FakeRecoveryOps : ISystemRecoveryOperations
    {
        public (Guid Scheme, int? Dc, int? Ac)? RestoredEnergySaver { get; private set; }
        public (Guid? Scheme, int Lid)? RestoredLid { get; private set; }
        public List<string> EnabledDevices { get; } = [];
        public (bool Bottom, bool Edges)? CleanedCurtains { get; private set; }
        public Dictionary<string, string?> RestoredOemServices { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool FailEnergySaver { get; set; }
        public bool FailCurtains { get; set; }
        public bool FailOemService { get; set; }

        public bool RestoreEnergySaver(Guid schemeGuid, int? originalDc, int? originalAc)
        {
            if (FailEnergySaver) return false;
            RestoredEnergySaver = (schemeGuid, originalDc, originalAc);
            return true;
        }

        public bool RestoreAwakeLid(Guid? schemeGuid, int originalLidAc)
        {
            RestoredLid = (schemeGuid, originalLidAc);
            return true;
        }

        public bool EnableHidDevice(string deviceId)
        {
            EnabledDevices.Add(deviceId);
            return true;
        }

        public bool CleanSuperCurtains(bool cleanBottom, bool cleanEdges)
        {
            if (FailCurtains) return false;
            CleanedCurtains = (cleanBottom, cleanEdges);
            return true;
        }

        public bool RestoreOemService(string serviceName, string? originalStartType)
        {
            if (FailOemService) return false;
            RestoredOemServices[serviceName] = originalStartType;
            return true;
        }
    }
}

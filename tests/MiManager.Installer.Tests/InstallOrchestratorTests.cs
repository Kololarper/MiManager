using System.ComponentModel;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using MiManager.Installer.Core;
using Xunit;

namespace MiManager.Installer.Tests;

public sealed class InstallOrchestratorTests : IDisposable
{
    private readonly string _root;
    private readonly string _installDir;
    private readonly string _secondInstallDir;
    private readonly string _appDataRoot;
    private readonly string _programsDir;
    private readonly string _fakeSetupExe;
    private readonly UserSessionContext _user;

    public InstallOrchestratorTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"MiMgrInstallerTests-{Guid.NewGuid():N}");
        _installDir = Path.Combine(_root, "Install", "Mi Manager");
        _secondInstallDir = Path.Combine(_root, "InstallAlt", "Mi Manager");
        _appDataRoot = Path.Combine(_root, "AppData");
        _programsDir = Path.Combine(_root, "StartMenu", "Programs");
        _fakeSetupExe = Path.Combine(_root, "MiManager-Setup.exe");

        Directory.CreateDirectory(_appDataRoot);
        Directory.CreateDirectory(_programsDir);
        File.WriteAllText(_fakeSetupExe, "fake-setup-binary");

        _user = new UserSessionContext
        {
            AppDataDir = _appDataRoot,
            LocalAppDataDir = Path.Combine(_root, "LocalAppData"),
            StartMenuProgramsDir = _programsDir,
            UserSid = "S-1-5-21-1001",
            UserName = "TESTPC\\TestUser"
        };
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* ignore */ }
    }

    private (InstallOrchestrator Orchestrator, InstallerLogger Logger, FakePayloadSource Payload, FakeEnv Env,
        FakeDetector Detector, FakeRunner Runner, FakeProcessManager Procs, FakeShortcutManager Shortcuts,
        FakeRegistryManager Registry, FakeComponentRegistrar Components) CreateHarness(int extraPayloadFiles = 3)
    {
        var log = new InstallerLogger();
        var payload = new FakePayloadSource(extraPayloadFiles);
        var env = new FakeEnv();
        var detector = new FakeDetector();
        var runner = new FakeRunner(detector);
        var procs = new FakeProcessManager();
        var shortcuts = new FakeShortcutManager();
        var registry = new FakeRegistryManager();
        var components = new FakeComponentRegistrar();

        var orch = new InstallOrchestrator(
            payload, env, detector, runner, procs, shortcuts, registry, components, log,
            defaultInstallDirectory: Path.Combine(_root, "DefaultInstall"));

        return (orch, log, payload, env, detector, runner, procs, shortcuts, registry, components);
    }

    private void SeedUserConfig(string configContent = "{\"Language\":\"en\"}", string extContent = "{\"AppTheme\":\"dark\"}")
    {
        Directory.CreateDirectory(_user.MiManagerDataDir);
        File.WriteAllText(Path.Combine(_user.MiManagerDataDir, "config.json"), configContent);
        File.WriteAllText(Path.Combine(_user.MiManagerDataDir, "extensions.json"), extContent);
        File.WriteAllText(Path.Combine(_user.MiManagerDataDir, "log.txt"), "existing runtime log");
        File.WriteAllText(Path.Combine(_user.MiManagerDataDir, "unrelated.txt"), "keep me");
    }

    [Fact]
    public async Task FreshInstall_ExtractsPayload_WritesState_CreatesShortcut_AndRegistersApp()
    {
        var h = CreateHarness();
        var stages = new List<string>();
        var progress = new SyncProgress(p => stages.Add(p.Stage));

        var result = await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _installDir,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        }, progress);

        result.Success.Should().BeTrue();
        result.RebootRequired.Should().BeFalse();
        result.InstalledPath.Should().Be(_installDir);

        File.Exists(Path.Combine(_installDir, "MiManager.exe")).Should().BeTrue();
        File.Exists(Path.Combine(_installDir, "App.xbf")).Should().BeTrue();
        File.Exists(Path.Combine(_installDir, InstallOrchestrator.StateFileName)).Should().BeTrue();
        File.Exists(Path.Combine(_installDir, InstallOrchestrator.SetupCopyFileName)).Should().BeTrue();

        h.Shortcuts.CreatedForDirs.Should().ContainSingle().Which.Should().Be(_installDir);
        h.Registry.Entry.Should().NotBeNull();
        h.Registry.Entry!.InstallLocation.Should().Be(_installDir);
        h.Components.RegisteredCount.Should().Be(1);

        var detected = h.Orchestrator.DetectInstallation(null, _user);
        detected.Status.Should().Be(InstallStatus.Installed);
        detected.Version.Should().Be("0.2.5.1");
        stages.Should().Contain(s => s.Contains("Checking installation"));
        stages.Should().Contain(s => s.Contains("Checking dependencies"));
        stages.Should().Contain(s => s.Contains("Installing Mi Manager"));
        stages.Should().Contain(s => s.Contains("Creating shortcuts"));
        h.Logger.GetFullText().Should().Contain("Windows App SDK 2.7.2 runtime is self-contained");
        h.Logger.GetFullText().Should().Contain("Visual C++ Redistributable is not required");
    }

    [Fact]
    public async Task AlreadyInstalled_BlockDuplicate_FailsSafelyWithoutDuplicate()
    {
        var h = CreateHarness();
        (await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _installDir,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        })).Success.Should().BeTrue();

        var second = await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _secondInstallDir,
            AlreadyInstalledMode = AlreadyInstalledMode.BlockDuplicate,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        });

        second.Success.Should().BeFalse();
        second.ErrorCode.Should().Be(InstallerErrorCode.AlreadyInstalled);
        Directory.Exists(_secondInstallDir).Should().BeFalse();
        File.Exists(Path.Combine(_installDir, "MiManager.exe")).Should().BeTrue();
    }

    [Fact]
    public async Task AlreadyInstalled_SameDirUpdate_PreservesUserConfig()
    {
        var h = CreateHarness();
        SeedUserConfig("{\"Custom\":42}", "{\"AppTheme\":\"light\"}");

        await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _installDir,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        });

        var update = await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _installDir,
            AlreadyInstalledMode = AlreadyInstalledMode.InPlaceUpdate,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        });

        update.Success.Should().BeTrue();
        File.ReadAllText(Path.Combine(_user.MiManagerDataDir, "config.json")).Should().Be("{\"Custom\":42}");
        File.ReadAllText(Path.Combine(_user.MiManagerDataDir, "extensions.json")).Should().Be("{\"AppTheme\":\"light\"}");
    }

    [Fact]
    public async Task MissingDependency_InstallsBundledRuntimeSilently_AndReverifies()
    {
        var h = CreateHarness();
        h.Detector.Current = new DependencyReport { DotNet8State = DependencyCheckState.Missing };
        h.Runner.SimulatedExitCode = 0;
        h.Runner.SetSatisfiedAfterInstall = true;

        var stages = new List<string>();
        var res = await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _installDir,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        }, new SyncProgress(p => stages.Add(p.Stage)));

        res.Success.Should().BeTrue();
        res.RebootRequired.Should().BeFalse();
        h.Runner.Invocations.Should().ContainSingle();
        h.Runner.Invocations[0].Arguments.Should().Contain("/install /quiet /norestart");
        stages.Should().Contain("Installing dependencies...");
    }

    [Fact]
    public async Task DependencyInstall_RebootRequired3010_ReportsRebootRequiredInSuccessResult()
    {
        var h = CreateHarness();
        h.Detector.Current = new DependencyReport { DotNet8State = DependencyCheckState.Missing };
        h.Runner.SimulatedExitCode = 3010;
        h.Runner.SetSatisfiedAfterInstall = false;

        var res = await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _installDir,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        });

        res.Success.Should().BeTrue();
        res.RebootRequired.Should().BeTrue();
        res.ErrorCode.Should().Be(InstallerErrorCode.RebootRequired);
        res.Message.Should().Contain("restart");
    }

    [Theory]
    [InlineData(1603, InstallerErrorCode.DependencyInstallFailed)]
    [InlineData(1618, InstallerErrorCode.DependencyInstallFailed)]
    [InlineData(1602, InstallerErrorCode.OperationCancelled)]
    [InlineData(5, InstallerErrorCode.InsufficientPermissions)]
    public async Task FailedDependencyInstall_AbortsSafely_LogsExitCode_AndNeverLeavesBrokenInstall(
        int exitCode,
        InstallerErrorCode expectedCode)
    {
        var h = CreateHarness();
        h.Detector.Current = new DependencyReport { DotNet8State = DependencyCheckState.Missing };
        h.Runner.SimulatedExitCode = exitCode;
        h.Runner.SimulatedLogTail = "Burn Error 0x80070643";
        h.Runner.SetSatisfiedAfterInstall = false;

        var res = await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _installDir,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        });

        res.Success.Should().BeFalse();
        res.ErrorCode.Should().Be(expectedCode);
        res.ExitCode.Should().Be(exitCode);
        File.Exists(Path.Combine(_installDir, "MiManager.exe")).Should().BeFalse();
    }

    [Fact]
    public async Task Repair_RestoresDeletedFiles_AndPreservesUserConfiguration()
    {
        var h = CreateHarness();
        await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _installDir,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        });

        SeedUserConfig("{\"BatteryLimit\":80}", "{\"AppTheme\":\"dark\"}");
        File.Delete(Path.Combine(_installDir, "MiManager.dll"));
        File.WriteAllText(Path.Combine(_installDir, "App.xbf"), "corrupted");

        h.Orchestrator.DetectInstallation(null, _user).Status.Should().Be(InstallStatus.Damaged);

        var repair = await h.Orchestrator.RepairAsync(new RepairOptions
        {
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        });

        repair.Success.Should().BeTrue();
        File.Exists(Path.Combine(_installDir, "MiManager.dll")).Should().BeTrue();
        File.ReadAllText(Path.Combine(_installDir, "App.xbf")).Should().NotBe("corrupted");
        File.ReadAllText(Path.Combine(_user.MiManagerDataDir, "config.json")).Should().Be("{\"BatteryLimit\":80}");
        File.ReadAllText(Path.Combine(_user.MiManagerDataDir, "extensions.json")).Should().Be("{\"AppTheme\":\"dark\"}");
    }

    [Fact]
    public async Task FactoryReset_StopsProcesses_RemovesConfigsOnly_PreservesAppAndLogs_AndWarnsOnLegacy()
    {
        var h = CreateHarness();
        await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _installDir,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        });

        SeedUserConfig("{\"Broken\":true}", "{\"BrokenExt\":true}");
        // Corrupt binary to prove Factory Reset works even when Mi Manager itself cannot launch
        File.Delete(Path.Combine(_installDir, "MiManager.dll"));

        // Seed legacy XiControl config to ensure warning is logged without deleting unrelated data
        Directory.CreateDirectory(_user.LegacyXiControlDataDir);
        File.WriteAllText(Path.Combine(_user.LegacyXiControlDataDir, "config.json"), "{}");

        int stopCallsBefore = h.Procs.StopCalls;
        var reset = await h.Orchestrator.FactoryResetAsync(new FactoryResetOptions { User = _user });

        reset.Success.Should().BeTrue();
        h.Procs.StopCalls.Should().Be(stopCallsBefore + 1);
        File.Exists(Path.Combine(_user.MiManagerDataDir, "config.json")).Should().BeFalse();
        File.Exists(Path.Combine(_user.MiManagerDataDir, "extensions.json")).Should().BeFalse();
        File.Exists(Path.Combine(_user.MiManagerDataDir, "log.txt")).Should().BeTrue();
        File.Exists(Path.Combine(_user.MiManagerDataDir, "unrelated.txt")).Should().BeTrue();
        File.Exists(Path.Combine(_installDir, "MiManager.exe")).Should().BeTrue();
        h.Shortcuts.CreatedForDirs.Should().Contain(_installDir);
        reset.Warnings.Should().ContainSingle(w => w.Contains("XiControl"));
    }

    [Fact]
    public async Task Uninstall_WithoutConfigRemoval_PreservesUserConfigAndUnrelatedFiles()
    {
        var h = CreateHarness();
        await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _installDir,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        });
        SeedUserConfig();
        string unrelated = Path.Combine(_installDir, "my-notes.txt");
        File.WriteAllText(unrelated, "do not delete");

        var res = await h.Orchestrator.UninstallAsync(new UninstallOptions
        {
            RemoveUserConfiguration = false,
            User = _user
        });

        res.Success.Should().BeTrue();
        File.Exists(Path.Combine(_installDir, "MiManager.exe")).Should().BeFalse();
        File.Exists(Path.Combine(_installDir, InstallOrchestrator.StateFileName)).Should().BeFalse();
        File.Exists(unrelated).Should().BeTrue();
        File.Exists(Path.Combine(_user.MiManagerDataDir, "config.json")).Should().BeTrue();
        File.Exists(Path.Combine(_user.MiManagerDataDir, "extensions.json")).Should().BeTrue();
        h.Registry.Entry.Should().BeNull();
        h.Shortcuts.RemoveCalls.Should().Be(1);
        h.Components.UnregisterCalls.Should().Be(1);
    }

    [Fact]
    public async Task Uninstall_WithConfigRemoval_AndReinstall_RoundtripsCleanly()
    {
        var h = CreateHarness();
        await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _installDir,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        });
        SeedUserConfig();

        var uninst = await h.Orchestrator.UninstallAsync(new UninstallOptions
        {
            RemoveUserConfiguration = true,
            User = _user
        });

        uninst.Success.Should().BeTrue();
        Directory.Exists(_installDir).Should().BeFalse();
        File.Exists(Path.Combine(_user.MiManagerDataDir, "config.json")).Should().BeFalse();
        File.Exists(Path.Combine(_user.MiManagerDataDir, "extensions.json")).Should().BeFalse();
        File.Exists(Path.Combine(_user.MiManagerDataDir, "log.txt")).Should().BeFalse();
        File.Exists(Path.Combine(_user.MiManagerDataDir, "unrelated.txt")).Should().BeTrue();
        h.Orchestrator.DetectInstallation(null, _user).Status.Should().Be(InstallStatus.NotInstalled);

        var reinstall = await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _installDir,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        });

        reinstall.Success.Should().BeTrue();
        h.Orchestrator.DetectInstallation(null, _user).Status.Should().Be(InstallStatus.Installed);
    }

    [Fact]
    public async Task InterruptedFreshInstall_CancelsAndRollsBackExtractedFiles()
    {
        var h = CreateHarness(extraPayloadFiles: 25);
        using var cts = new CancellationTokenSource();
        h.Payload.CancelAfterExtractCount = 3;
        h.Payload.OnCancelTrigger = () => cts.Cancel();

        var res = await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _installDir,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        }, ct: cts.Token);

        res.Success.Should().BeFalse();
        res.ErrorCode.Should().Be(InstallerErrorCode.OperationCancelled);
        Directory.Exists(_installDir).Should().BeFalse();
        h.Registry.Entry.Should().BeNull();
    }

    [Fact]
    public async Task InterruptedInPlaceUpdate_RestoresPreviousFilesAndConfigBackups()
    {
        var h = CreateHarness(extraPayloadFiles: 10);
        (await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _installDir,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        })).Success.Should().BeTrue();

        SeedUserConfig("{\"KeepMe\":true}", "{\"AppTheme\":\"dark\"}");
        File.WriteAllText(Path.Combine(_installDir, "MiManager.dll"), "original-dll-v1");

        // Cancel halfway through extracting a clean in-place update
        using var cts = new CancellationTokenSource();
        h.Payload.CancelAfterExtractCount = 4;
        h.Payload.OnCancelTrigger = () => cts.Cancel();

        var update = await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _installDir,
            AlreadyInstalledMode = AlreadyInstalledMode.InPlaceUpdate,
            CleanUserConfig = true,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        }, ct: cts.Token);

        update.Success.Should().BeFalse();
        update.ErrorCode.Should().Be(InstallerErrorCode.OperationCancelled);
        File.ReadAllText(Path.Combine(_installDir, "MiManager.dll")).Should().Be("original-dll-v1");
        File.ReadAllText(Path.Combine(_user.MiManagerDataDir, "config.json")).Should().Be("{\"KeepMe\":true}");
    }

    [Fact]
    public async Task InterruptedMigration_LeavesOriginalInstallIntact_AndRemovesPartialTarget()
    {
        var h = CreateHarness(extraPayloadFiles: 10);
        (await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _installDir,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        })).Success.Should().BeTrue();

        using var cts = new CancellationTokenSource();
        h.Payload.CancelAfterExtractCount = 3;
        h.Payload.OnCancelTrigger = () => cts.Cancel();

        var migrate = await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _secondInstallDir,
            AlreadyInstalledMode = AlreadyInstalledMode.MigrateToTarget,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        }, ct: cts.Token);

        migrate.Success.Should().BeFalse();
        migrate.ErrorCode.Should().Be(InstallerErrorCode.OperationCancelled);
        File.Exists(Path.Combine(_installDir, "MiManager.exe")).Should().BeTrue();
        Directory.Exists(_secondInstallDir).Should().BeFalse();
        h.Registry.Entry!.InstallLocation.Should().Be(_installDir);
    }

    [Fact]
    public async Task InterruptedRepair_RestoresOriginalFiles()
    {
        var h = CreateHarness(extraPayloadFiles: 10);
        (await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _installDir,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        })).Success.Should().BeTrue();

        File.WriteAllText(Path.Combine(_installDir, "App.xbf"), "previous-content");
        using var cts = new CancellationTokenSource();
        h.Payload.CancelAfterExtractCount = 6;
        h.Payload.OnCancelTrigger = () => cts.Cancel();

        var repair = await h.Orchestrator.RepairAsync(new RepairOptions
        {
            TargetDirectory = _installDir,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        }, ct: cts.Token);

        repair.Success.Should().BeFalse();
        repair.ErrorCode.Should().Be(InstallerErrorCode.OperationCancelled);
        File.ReadAllText(Path.Combine(_installDir, "App.xbf")).Should().Be("previous-content");
    }

    [Fact]
    public async Task InsufficientPermissions_ReturnsRecoverablePermissionError_AndPreservesConfig()
    {
        var h = CreateHarness();
        SeedUserConfig("{\"Safe\":true}", "{\"Safe\":true}");
        h.Env.CanWrite = false;

        var res = await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _installDir,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        });

        res.Success.Should().BeFalse();
        res.ErrorCode.Should().Be(InstallerErrorCode.InsufficientPermissions);
        res.IsRecoverable.Should().BeTrue();
        res.ExitCode.Should().Be(5);
        File.ReadAllText(Path.Combine(_user.MiManagerDataDir, "config.json")).Should().Be("{\"Safe\":true}");

        // Also verify Win32Exception(5) when stopping an elevated MiManager process
        h.Env.CanWrite = true;
        h.Procs.ThrowAccessDeniedOnStop = true;
        var res2 = await h.Orchestrator.FactoryResetAsync(new FactoryResetOptions { User = _user });
        res2.Success.Should().BeFalse();
        res2.ErrorCode.Should().Be(InstallerErrorCode.InsufficientPermissions);
        File.ReadAllText(Path.Combine(_user.MiManagerDataDir, "config.json")).Should().Be("{\"Safe\":true}");
    }

    [Fact]
    public async Task FutureArchitecture03x_RegistersGuiAndMmhpComponents_AndCleansUpBoth()
    {
        var h = CreateHarness();
        h.Payload.Manifest.Components.Add(new ComponentDescriptor
        {
            Id = "mmhp",
            DisplayName = "Mi Hardware Service",
            Kind = ComponentKind.HardwareScheduledTask,
            RelativeExecutable = "MiHardwareService.exe",
            RequiresElevation = true,
            StartupRegistration = StartupRegistrationKind.ScheduledTask,
            StartupTargetName = "MiManager_MMHP"
        });

        var res = await h.Orchestrator.InstallAsync(new InstallOptions
        {
            TargetDirectory = _installDir,
            SetupExecutablePath = _fakeSetupExe,
            User = _user
        });

        res.Success.Should().BeTrue();
        h.Components.RegisteredIds.Should().BeEquivalentTo(["gui", "mmhp"]);

        var state = h.Orchestrator.DetectInstallation(null, _user).State!;
        state.Components.Should().HaveCount(2);

        await h.Orchestrator.UninstallAsync(new UninstallOptions { User = _user });
        h.Components.LastUnregisteredState!.Components.Select(c => c.Id).Should().Contain("mmhp");
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative\\path")]
    [InlineData("C:\\")]
    public void PathValidator_RejectsInvalidOrRootPaths(string invalidPath)
    {
        var pv = new PathValidator();
        Action act = () => pv.NormalizeAndValidateInstallPath(invalidPath);
        act.Should().Throw<InstallerException>()
            .Which.ErrorCode.Should().Be(InstallerErrorCode.InvalidInstallDirectory);
    }

    [Fact]
    public void PathValidator_RejectsTempAndSystemDirectories()
    {
        var pv = new PathValidator();
        Action actTemp = () => pv.NormalizeAndValidateInstallPath(Path.Combine(Path.GetTempPath(), "Mi Manager"));
        actTemp.Should().Throw<InstallerException>()
            .Which.ErrorCode.Should().Be(InstallerErrorCode.InvalidInstallDirectory);

        Action actSys = () => pv.NormalizeAndValidateInstallPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "Mi Manager"));
        actSys.Should().Throw<InstallerException>()
            .Which.ErrorCode.Should().Be(InstallerErrorCode.InvalidInstallDirectory);
    }

    // ── Deterministic Test Doubles ─────────────────────────────────────────────

    private sealed class SyncProgress(Action<InstallerProgress> cb) : IProgress<InstallerProgress>
    {
        public void Report(InstallerProgress value) => cb(value);
    }

    private sealed class FakeEnv : IEnvironmentValidator
    {
        private readonly PathValidator _inner = new();
        public bool CanWrite { get; set; } = true;
        public bool FailDiskSpace { get; set; }

        public string NormalizeAndValidateInstallPath(string rawPath) =>
            Path.GetFullPath(rawPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        public void EnsureDiskSpace(string targetDirectory, long requiredBytes)
        {
            if (FailDiskSpace)
                throw new InstallerException(InstallerErrorCode.InsufficientDiskSpace, "Low disk space", "Not enough space.");
            _inner.EnsureDiskSpace(targetDirectory, requiredBytes);
        }

        public bool CanWriteToDirectory(string targetDirectory) => CanWrite;
        public bool RequiresElevationForDirectory(string targetDirectory) => !CanWrite;
        public InstallScope DetermineScope(string targetDirectory) => _inner.DetermineScope(targetDirectory);
    }

    private sealed class FakeDetector : IDependencyDetector
    {
        public DependencyReport Current { get; set; } = new()
        {
            DotNet8State = DependencyCheckState.Satisfied,
            DotNet8Version = "8.0.15"
        };

        public DependencyReport Inspect(Version minDotNetVersion) => Current;
    }

    private sealed class FakeRunner : IDependencyRunner
    {
        private readonly FakeDetector _detector;
        public FakeRunner(FakeDetector detector) => _detector = detector;

        public int SimulatedExitCode { get; set; }
        public string? SimulatedLogTail { get; set; }
        public bool SetSatisfiedAfterInstall { get; set; } = true;
        public List<(string Path, string Arguments)> Invocations { get; } = new();

        public Task<(int ExitCode, string? InstallerLogTail)> RunSilentInstallerAsync(
            string installerPath, string arguments, string logPath, CancellationToken ct)
        {
            Invocations.Add((installerPath, arguments));
            if (SimulatedExitCode == 0 && SetSatisfiedAfterInstall)
            {
                _detector.Current = new DependencyReport
                {
                    DotNet8State = DependencyCheckState.Satisfied,
                    DotNet8Version = "8.0.15"
                };
            }
            return Task.FromResult((SimulatedExitCode, SimulatedLogTail));
        }
    }

    private sealed class FakeProcessManager : IProcessManager
    {
        public bool ThrowAccessDeniedOnStop { get; set; }
        public int StopCalls { get; private set; }
        public IReadOnlyList<string> GetRunningAppProcesses() => Array.Empty<string>();

        public Task StopRunningAppProcessesAsync(CancellationToken ct)
        {
            StopCalls++;
            if (ThrowAccessDeniedOnStop)
            {
                throw new InstallerException(
                    InstallerErrorCode.InsufficientPermissions,
                    "Administrator permission required",
                    "Access denied stopping process.",
                    5,
                    isRecoverable: true,
                    innerException: new Win32Exception(5));
            }
            return Task.CompletedTask;
        }
    }

    private sealed class FakeShortcutManager : IShortcutManager
    {
        public List<string> CreatedForDirs { get; } = new();
        public int RemoveCalls { get; private set; }

        public void CreateOrUpdateAppShortcuts(string installDirectory, PayloadManifest manifest, UserSessionContext user) =>
            CreatedForDirs.Add(installDirectory);

        public void RemoveAppShortcuts(UserSessionContext user) => RemoveCalls++;
    }

    private sealed class FakeRegistryManager : IRegistryManager
    {
        public UninstallRegistryEntry? Entry { get; private set; }

        public UninstallRegistryEntry? TryReadUninstallEntry(UserSessionContext user) => Entry;

        public void WriteUninstallEntry(InstallScope scope, string installDirectory, PayloadManifest manifest,
            string setupExePathInInstallDir, long estimatedSizeBytes, UserSessionContext user) =>
            Entry = new UninstallRegistryEntry(installDirectory, manifest.AppVersion, scope);

        public void RemoveUninstallEntries(UserSessionContext user) => Entry = null;
    }

    private sealed class FakeComponentRegistrar : IComponentRegistrar
    {
        public int RegisteredCount { get; private set; }
        public List<string> RegisteredIds { get; } = new();
        public int UnregisterCalls { get; private set; }
        public InstallState? LastUnregisteredState { get; private set; }

        public void RegisterComponents(string installDirectory, PayloadManifest manifest, UserSessionContext user)
        {
            RegisteredCount++;
            RegisteredIds.AddRange(manifest.Components.Select(c => c.Id));
        }

        public void UnregisterAllOwnedComponents(InstallState? state, UserSessionContext user)
        {
            UnregisterCalls++;
            LastUnregisteredState = state;
        }
    }

    private sealed class FakePayloadSource : IPayloadSource
    {
        private readonly byte[] _zipBytes;
        private readonly byte[] _fakeDotNetBytes;

        public int? CancelAfterExtractCount { get; set; }
        public Action? OnCancelTrigger { get; set; }
        public PayloadManifest Manifest { get; }

        public FakePayloadSource(int extraFiles)
        {
            _fakeDotNetBytes = Encoding.UTF8.GetBytes("fake-dotnet-runtime-installer");
            string rtHash = Convert.ToHexString(SHA256.HashData(_fakeDotNetBytes)).ToLowerInvariant();

            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                AddEntry(zip, "MiManager.exe", "exe-content");
                AddEntry(zip, "MiManager.dll", "dll-content");
                AddEntry(zip, "MiManager.pri", "pri-content");
                AddEntry(zip, "MiHardwareService.exe", "mmhp-content");
                AddEntry(zip, "XiControl.Core.dll", "core-content");
                AddEntry(zip, "App.xbf", "xbf-content");
                for (int i = 0; i < extraFiles; i++)
                    AddEntry(zip, $"Assets/extra_{i}.dat", $"extra-{i}");
            }
            _zipBytes = ms.ToArray();
            string zipHash = Convert.ToHexString(SHA256.HashData(_zipBytes)).ToLowerInvariant();

            Manifest = new PayloadManifest
            {
                AppVersion = "0.2.5.1",
                PayloadSha256 = zipHash,
                PayloadUncompressedBytes = 1024 * 1024,
                DotnetRuntimeFileName = "dotnet-runtime-8-win-x64.exe",
                DotnetRuntimeSha256 = rtHash,
                DotnetRuntimeMinVersion = "8.0.0",
                Components =
                [
                    new ComponentDescriptor
                    {
                        Id = "gui",
                        DisplayName = "Mi Manager Desktop App",
                        Kind = ComponentKind.DesktopGui,
                        RelativeExecutable = "MiManager.exe",
                        LaunchArguments = "--show",
                        StartupRegistration = StartupRegistrationKind.StartMenuShortcut,
                        StartupTargetName = "Mi Manager.lnk"
                    }
                ]
            };
        }

        public PayloadManifest LoadManifest() => Manifest;

        public IReadOnlyList<string> ListAppPayloadEntries(PayloadManifest manifest)
        {
            using var ms = new MemoryStream(_zipBytes);
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
            return zip.Entries.Select(e => e.FullName).ToArray();
        }

        public Task ExtractDotNetInstallerAsync(PayloadManifest manifest, string destinationPath, CancellationToken ct)
        {
            File.WriteAllBytes(destinationPath, _fakeDotNetBytes);
            return Task.CompletedTask;
        }

        public async Task<IReadOnlyList<string>> ExtractAppPayloadAsync(
            PayloadManifest manifest, string targetDirectory, IProgress<InstallerProgress>? progress, CancellationToken ct,
            IList<string>? incrementalTracker = null)
        {
            if (CancelAfterExtractCount is int maxCount)
            {
                Directory.CreateDirectory(targetDirectory);
                var extracted = new List<string>();
                using var ms = new MemoryStream(_zipBytes);
                using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
                int i = 0;
                foreach (var entry in zip.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    string dst = Path.Combine(targetDirectory, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                    using (var es = entry.Open())
                    using (var fs = File.Create(dst))
                        await es.CopyToAsync(fs, ct);
                    extracted.Add(entry.FullName);
                    incrementalTracker?.Add(entry.FullName);
                    i++;
                    if (i >= maxCount)
                    {
                        OnCancelTrigger?.Invoke();
                        ct.ThrowIfCancellationRequested();
                    }
                }
                return extracted;
            }

            using var fullMs = new MemoryStream(_zipBytes);
            return await EmbeddedPayloadSource.ExtractZipArchiveAsync(fullMs, targetDirectory, progress, ct, incrementalTracker);
        }

        private static void AddEntry(ZipArchive zip, string name, string content)
        {
            var e = zip.CreateEntry(name);
            using var s = e.Open();
            byte[] b = Encoding.UTF8.GetBytes(content);
            s.Write(b, 0, b.Length);
        }
    }
}

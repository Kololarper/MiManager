using System.Text.Json;

namespace MiManager.Installer.Core;

public sealed class InstallOrchestrator
{
    public const string StateFileName = "install-state.json";
    public const string SetupCopyFileName = "MiManager-Setup.exe";

    private static readonly string[] CriticalAppFiles =
    [
        "MiManager.exe",
        "MiManager.dll",
        "MiManager.pri",
        "MiHardwareService.exe",
        "XiControl.Core.dll",
        "App.xbf"
    ];

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly IPayloadSource _payload;
    private readonly IEnvironmentValidator _env;
    private readonly IDependencyDetector _depDetector;
    private readonly IDependencyRunner _depRunner;
    private readonly IProcessManager _procs;
    private readonly IShortcutManager _shortcuts;
    private readonly IRegistryManager _registry;
    private readonly IComponentRegistrar _components;
    private readonly IRecoveryJournalRestorer _recoveryRestorer;
    private readonly IInstallerLogger _log;
    private readonly DependencyManager _deps;

    public InstallOrchestrator(
        IPayloadSource payload,
        IEnvironmentValidator env,
        IDependencyDetector depDetector,
        IDependencyRunner depRunner,
        IProcessManager procs,
        IShortcutManager shortcuts,
        IRegistryManager registry,
        IComponentRegistrar components,
        IInstallerLogger log,
        IRecoveryJournalRestorer? recoveryRestorer = null)
    {
        _payload = payload;
        _env = env;
        _depDetector = depDetector;
        _depRunner = depRunner;
        _procs = procs;
        _shortcuts = shortcuts;
        _registry = registry;
        _components = components;
        _log = log;
        _recoveryRestorer = recoveryRestorer ?? new RecoveryJournalRestorer(new WindowsSystemRecoveryOperations(log), log);
        _deps = new DependencyManager(_depDetector, _depRunner, _payload, _log);
    }

    public static InstallOrchestrator CreateDefault(System.Reflection.Assembly resourceAssembly, IInstallerLogger log)
    {
        var payload = new EmbeddedPayloadSource(resourceAssembly, log);
        var env = new PathValidator();
        var detector = new SystemDependencyDetector();
        var runner = new ProcessDependencyRunner();
        var procs = new SystemProcessManager(log);
        var shortcuts = new ComShortcutManager(log);
        var registry = new WindowsRegistryManager(log);
        var components = new WindowsComponentRegistrar(log);
        return new InstallOrchestrator(payload, env, detector, runner, procs, shortcuts, registry, components, log);
    }

    public DetectedInstallation DetectInstallation(string? preferredDirectory, UserSessionContext user)
    {
        var reg = _registry.TryReadUninstallEntry(user);
        string? candidateDir = null;

        if (!string.IsNullOrWhiteSpace(preferredDirectory) &&
            HasAnyInstallFootprint(preferredDirectory))
        {
            candidateDir = preferredDirectory;
        }
        else if (reg is not null)
        {
            candidateDir = reg.InstallLocation;
        }
        else if (HasAnyInstallFootprint(PathValidator.DefaultInstallDirectory))
        {
            candidateDir = PathValidator.DefaultInstallDirectory;
        }
        else if (!string.IsNullOrWhiteSpace(user.LocalAppDataDir) &&
                 HasAnyInstallFootprint(PathValidator.DefaultPerUserInstallDirectory(user)))
        {
            candidateDir = PathValidator.DefaultPerUserInstallDirectory(user);
        }

        bool hasUserConfig = HasAnyUserConfig(candidateDir, user);

        if (candidateDir is null)
        {
            return new DetectedInstallation
            {
                Status = InstallStatus.NotInstalled,
                HasUserConfig = hasUserConfig
            };
        }

        InstallState? state = TryReadState(candidateDir);
        string exePath = Path.Combine(candidateDir, "MiManager.exe");
        bool hasExe = File.Exists(exePath);
        var missing = CriticalAppFiles
            .Where(f => !File.Exists(Path.Combine(candidateDir, f)))
            .ToArray();

        string? version = state?.Version;
        if (string.IsNullOrWhiteSpace(version) && hasExe)
        {
            try
            {
                version = System.Diagnostics.FileVersionInfo.GetVersionInfo(exePath).ProductVersion;
            }
            catch { /* ignore */ }
        }
        if (string.IsNullOrWhiteSpace(version))
            version = reg?.Version;

        InstallScope scope = state?.InstallScope
            ?? reg?.Scope
            ?? _env.DetermineScope(candidateDir);

        InstallStatus status = missing.Length == 0
            ? InstallStatus.Installed
            : (hasExe || state is not null || reg is not null ? InstallStatus.Damaged : InstallStatus.NotInstalled);

        return new DetectedInstallation
        {
            Status = status,
            InstallDirectory = candidateDir,
            Version = version,
            Scope = scope,
            HasExecutable = hasExe,
            HasStateFile = state is not null,
            HasRegistryEntry = reg is not null,
            MissingCriticalFiles = missing,
            State = state,
            HasUserConfig = hasUserConfig
        };
    }

    public bool NeedsElevation(
        InstallerOperation operation,
        string? targetDirectory,
        UserSessionContext user,
        bool isAlreadyElevated)
    {
        if (isAlreadyElevated) return false;

        var detected = DetectInstallation(targetDirectory, user);
        string effectiveDir = !string.IsNullOrWhiteSpace(targetDirectory)
            ? targetDirectory
            : detected.InstallDirectory ?? PathValidator.DefaultInstallDirectory;

        bool hasRunningProcs = _procs.GetRunningAppProcesses().Count > 0;

        switch (operation)
        {
            case InstallerOperation.FactoryReset:
                if (hasRunningProcs) return true;
                if (!string.IsNullOrWhiteSpace(detected.InstallDirectory) &&
                    IsPortableConfigPresent(detected.InstallDirectory) &&
                    !_env.CanWriteToDirectory(detected.InstallDirectory))
                {
                    return true;
                }
                return false;

            case InstallerOperation.Uninstall:
                if (hasRunningProcs) return true;
                if (detected.Scope == InstallScope.PerMachine) return true;
                if (!_env.CanWriteToDirectory(effectiveDir)) return true;
                return false;

            case InstallerOperation.Repair:
            case InstallerOperation.Install:
                var manifest = _payload.LoadManifest();
                var minVer = Version.TryParse(manifest.DotnetRuntimeMinVersion, out var v) ? v : new Version(8, 0, 0);
                var depReport = _depDetector.Inspect(minVer);
                if (depReport.NeedsDotNetInstall) return true;
                if (hasRunningProcs) return true;
                if (_env.RequiresElevationForDirectory(effectiveDir)) return true;
                if (operation == InstallerOperation.Install &&
                    !string.IsNullOrWhiteSpace(detected.InstallDirectory) &&
                    !string.Equals(
                        NormalizeSafe(detected.InstallDirectory),
                        NormalizeSafe(effectiveDir),
                        StringComparison.OrdinalIgnoreCase) &&
                    _env.RequiresElevationForDirectory(detected.InstallDirectory))
                {
                    return true;
                }
                return false;

            default:
                return false;
        }
    }

    public ConfigCompatibilityReport CheckConfigCompatibility(string? targetDirectory, UserSessionContext user)
    {
        var manifest = _payload.LoadManifest();
        var detected = DetectInstallation(targetDirectory, user);
        string? installDir = !string.IsNullOrWhiteSpace(targetDirectory)
            ? targetDirectory
            : detected.InstallDirectory;

        var appDataReport = ConfigCompatibilityInspector.Inspect(user.MiManagerDataDir, detected.Version, manifest);
        if (appDataReport.RequiresCleanInstall)
            return appDataReport;

        if (!string.IsNullOrWhiteSpace(installDir) && IsPortableConfigPresent(installDir))
        {
            var portableReport = ConfigCompatibilityInspector.Inspect(installDir, detected.Version, manifest);
            if (portableReport.RequiresCleanInstall)
                return portableReport;
        }

        return appDataReport;
    }

    public async Task<InstallerResult> InstallAsync(
        InstallOptions options,
        IProgress<InstallerProgress>? progress = null,
        CancellationToken ct = default)
    {
        bool rebootRequired = false;
        bool isFreshInstall = false;
        var warnings = new List<string>();
        string? targetDir = null;
        var newlyCreatedDirs = new List<string>();
        var partialExtractedFiles = new List<string>();
        IReadOnlyList<string>? extractedFiles = partialExtractedFiles;
        var preExistingFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new InstallerProgress("Checking installation...", "Validating target directory and existing state...", 5));
            targetDir = _env.NormalizeAndValidateInstallPath(options.TargetDirectory);
            _log.Info($"Starting Install to '{targetDir}'.");

            var manifest = _payload.LoadManifest();
            var existing = DetectInstallation(targetDir, options.User);
            isFreshInstall = existing.Status == InstallStatus.NotInstalled;

            if (existing.Status != InstallStatus.NotInstalled && !string.IsNullOrWhiteSpace(existing.InstallDirectory))
            {
                bool sameDir = string.Equals(
                    NormalizeSafe(existing.InstallDirectory),
                    NormalizeSafe(targetDir),
                    StringComparison.OrdinalIgnoreCase);

                _log.Info($"Detected existing installation ({existing.Status}, v{existing.Version ?? "unknown"}) at '{existing.InstallDirectory}'.");

                if (options.AlreadyInstalledMode == AlreadyInstalledMode.BlockDuplicate)
                {
                    throw new InstallerException(
                        InstallerErrorCode.AlreadyInstalled,
                        "Mi Manager is already installed",
                        $"Mi Manager is already installed at '{existing.InstallDirectory}'. Use Repair or Uninstall first, or update in place.",
                        isRecoverable: true);
                }

                if (!sameDir)
                {
                    if (options.AlreadyInstalledMode == AlreadyInstalledMode.MigrateToTarget)
                    {
                        _log.Info($"Migrating existing installation from '{existing.InstallDirectory}' to '{targetDir}' (user configuration will be preserved).");
                        await _procs.StopRunningAppProcessesAsync(ShutdownReason.Update, options.User, ct).ConfigureAwait(false);
                        RemoveTrackedFilesFromDirectory(existing.InstallDirectory, existing.State, manifest, keepSetupSelf: false);
                        _registry.RemoveUninstallEntries(options.User);
                    }
                    else
                    {
                        throw new InstallerException(
                            InstallerErrorCode.AlreadyInstalled,
                            "Mi Manager is already installed in another folder",
                            $"Mi Manager is already installed at '{existing.InstallDirectory}'. Avoided creating a duplicate installation at '{targetDir}'.",
                            isRecoverable: true);
                    }
                }
            }

            // Disk space check
            progress?.Report(new InstallerProgress("Checking dependencies...", "Checking disk space and required runtimes...", 10));
            long requiredBytes = manifest.PayloadUncompressedBytes + 16L * 1024 * 1024;
            if (!isFreshInstall && Directory.Exists(targetDir))
            {
                // Existing files will largely be overwritten; require half or full safety margin cleanly
                _env.EnsureDiskSpace(targetDir, manifest.PayloadUncompressedBytes);
            }
            else
            {
                _env.EnsureDiskSpace(targetDir, requiredBytes);
            }

            // Permission check
            if (!_env.CanWriteToDirectory(targetDir))
            {
                throw new InstallerException(
                    InstallerErrorCode.InsufficientPermissions,
                    "Administrator permission required",
                    $"Cannot write to '{targetDir}' without administrator privileges.",
                    5,
                    isRecoverable: true);
            }

            // Dependencies
            rebootRequired = await _deps.EnsureDependenciesInstalledAsync(manifest, progress, ct).ConfigureAwait(false);

            // Stop running instances
            progress?.Report(new InstallerProgress("Stopping running instances...", "Checking for running Mi Manager processes...", 35));
            await _procs.StopRunningAppProcessesAsync(ShutdownReason.Update, options.User, ct).ConfigureAwait(false);

            // If user accepted clean install due to incompatible/corrupt/old config, back up and clear user config files
            // while keeping system-recovery.json and energy-saver-recovery.json protected.
            if (options.CleanUserConfig)
            {
                progress?.Report(new InstallerProgress("Backing up old settings...", "Preparing clean default configuration...", 38));
                var (appBackup, appRemoved) = ConfigCompatibilityInspector.BackupAndResetConfigs(
                    options.User.MiManagerDataDir, existing.Version, _log);
                if (appRemoved > 0 && appBackup is not null)
                    warnings.Add($"Previous settings were incompatible and backed up to '{appBackup}'. Fresh defaults will be created on next launch.");

                if (IsPortableConfigPresent(targetDir))
                {
                    var (portBackup, portRemoved) = ConfigCompatibilityInspector.BackupAndResetConfigs(
                        targetDir, existing.Version, _log);
                    if (portRemoved > 0 && portBackup is not null)
                        warnings.Add($"Previous portable settings were backed up to '{portBackup}'.");
                }
            }

            // Track directory creation and existing files for clean rollback if fresh install aborts
            RecordDirectoryBaseline(targetDir, newlyCreatedDirs, preExistingFiles);

            // Extract payload
            progress?.Report(new InstallerProgress("Installing Mi Manager...", $"Extracting Mi Manager {manifest.AppVersion}...", 40));
            extractedFiles = await _payload.ExtractAppPayloadAsync(manifest, targetDir, progress, ct, partialExtractedFiles).ConfigureAwait(false);
            _log.Info($"Extracted {extractedFiles.Count} files to '{targetDir}'.");

            // Copy setup executable into install dir for offline Repair/Uninstall from Apps & Features
            string localSetupPath = Path.Combine(targetDir, SetupCopyFileName);
            CopySelfToInstallDir(options.SetupExecutablePath, localSetupPath);

            var tracked = new List<string>(extractedFiles);
            if (File.Exists(localSetupPath) && !tracked.Contains(SetupCopyFileName, StringComparer.OrdinalIgnoreCase))
                tracked.Add(SetupCopyFileName);

            // In-place upgrade: clean up obsolete tracked files from previous version (e.g., legacy MiManager.Hardware.exe)
            if (existing is not null
                && string.Equals(existing.InstallDirectory, targetDir, StringComparison.OrdinalIgnoreCase)
                && existing.State?.TrackedFiles is { Count: > 0 } prevTracked)
            {
                var currentSet = new HashSet<string>(tracked, StringComparer.OrdinalIgnoreCase);
                foreach (string oldRel in prevTracked)
                {
                    if (currentSet.Contains(oldRel)) continue;
                    string fullOld = Path.GetFullPath(Path.Combine(targetDir, oldRel));
                    if (!fullOld.StartsWith(Path.GetFullPath(targetDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        continue;
                    try
                    {
                        if (File.Exists(fullOld))
                        {
                            File.Delete(fullOld);
                            _log.Info($"Removed obsolete file from previous version: '{oldRel}'.");
                        }
                    }
                    catch (Exception ex)
                    {
                        _log.Warn($"Could not remove obsolete file '{oldRel}': {ex.Message}");
                    }
                }
            }

            InstallScope scope = _env.DetermineScope(targetDir);
            var state = new InstallState
            {
                ManifestVersion = manifest.ManifestVersion,
                ProductName = manifest.ProductName,
                Version = manifest.AppVersion,
                InstallScope = scope,
                InstallDirectory = targetDir,
                InstalledAtUtc = DateTimeOffset.UtcNow,
                Components = manifest.Components,
                TrackedFiles = tracked
            };
            WriteState(targetDir, state);

            // Shortcuts & registrations
            progress?.Report(new InstallerProgress("Creating shortcuts...", "Registering shortcuts and Windows Apps & Features entry...", 90));
            _components.RegisterComponents(targetDir, manifest, options.User);
            _shortcuts.CreateOrUpdateAppShortcuts(targetDir, manifest, options.User);
            _registry.WriteUninstallEntry(
                scope,
                targetDir,
                manifest,
                localSetupPath,
                manifest.PayloadUncompressedBytes,
                options.User);

            progress?.Report(new InstallerProgress("Finishing installation...", "Mi Manager installation complete.", 100));

            string msg = rebootRequired
                ? $"Mi Manager {manifest.AppVersion} was installed to '{targetDir}'. A system restart is required to complete .NET 8 Runtime setup."
                : $"Mi Manager {manifest.AppVersion} was installed successfully to '{targetDir}'.";
            _log.Info(msg);

            return InstallerResult.Succeeded(
                rebootRequired ? "Installation complete (restart required)" : "Mi Manager installed",
                msg,
                installedPath: targetDir,
                rebootRequired: rebootRequired,
                warnings: warnings);
        }
        catch (Exception ex)
        {
            _log.Error("Installation did not complete.", ex);

            if (isFreshInstall && targetDir is not null)
            {
                CleanupPartialFreshInstall(targetDir, extractedFiles, preExistingFiles, newlyCreatedDirs);
            }
            else if (!isFreshInstall)
            {
                _log.Info("User configuration in AppData was preserved despite failed update.");
            }

            return InstallerResult.FromException(ex);
        }
    }

    public async Task<InstallerResult> RepairAsync(
        RepairOptions options,
        IProgress<InstallerProgress>? progress = null,
        CancellationToken ct = default)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new InstallerProgress("Checking installation...", "Locating existing Mi Manager installation...", 5));

            var detected = DetectInstallation(options.TargetDirectory, options.User);
            string? targetDir = !string.IsNullOrWhiteSpace(options.TargetDirectory)
                ? _env.NormalizeAndValidateInstallPath(options.TargetDirectory)
                : detected.InstallDirectory;

            if (string.IsNullOrWhiteSpace(targetDir) ||
                (detected.Status == InstallStatus.NotInstalled && !Directory.Exists(targetDir)))
            {
                throw new InstallerException(
                    InstallerErrorCode.NotInstalled,
                    "Mi Manager is not installed",
                    "No existing Mi Manager installation was found to repair. Use Install instead.",
                    isRecoverable: true);
            }

            _log.Info($"Starting Repair on '{targetDir}' (user configuration will be preserved).");

            var manifest = _payload.LoadManifest();
            _env.EnsureDiskSpace(targetDir, manifest.PayloadUncompressedBytes);

            if (!_env.CanWriteToDirectory(targetDir))
            {
                throw new InstallerException(
                    InstallerErrorCode.InsufficientPermissions,
                    "Administrator permission required",
                    $"Cannot repair '{targetDir}' without administrator privileges.",
                    5,
                    isRecoverable: true);
            }

            progress?.Report(new InstallerProgress("Checking dependencies...", "Verifying required runtimes...", 12));
            bool rebootRequired = await _deps.EnsureDependenciesInstalledAsync(manifest, progress, ct).ConfigureAwait(false);

            progress?.Report(new InstallerProgress("Stopping running instances...", "Stopping Mi Manager before restoring files...", 35));
            await _procs.StopRunningAppProcessesAsync(ShutdownReason.Repair, options.User, ct).ConfigureAwait(false);

            progress?.Report(new InstallerProgress("Installing Mi Manager...", "Restoring Mi Manager application files...", 45));
            var extracted = await _payload.ExtractAppPayloadAsync(manifest, targetDir, progress, ct).ConfigureAwait(false);

            string localSetupPath = Path.Combine(targetDir, SetupCopyFileName);
            CopySelfToInstallDir(options.SetupExecutablePath, localSetupPath);

            var tracked = new List<string>(extracted);
            if (File.Exists(localSetupPath) && !tracked.Contains(SetupCopyFileName, StringComparer.OrdinalIgnoreCase))
                tracked.Add(SetupCopyFileName);

            InstallScope scope = detected.Scope;
            var state = new InstallState
            {
                ManifestVersion = manifest.ManifestVersion,
                ProductName = manifest.ProductName,
                Version = manifest.AppVersion,
                InstallScope = scope,
                InstallDirectory = targetDir,
                InstalledAtUtc = DateTimeOffset.UtcNow,
                Components = manifest.Components,
                TrackedFiles = tracked
            };
            WriteState(targetDir, state);

            progress?.Report(new InstallerProgress("Creating shortcuts...", "Repairing shortcuts and registrations...", 90));
            _components.RegisterComponents(targetDir, manifest, options.User);
            _shortcuts.CreateOrUpdateAppShortcuts(targetDir, manifest, options.User);
            _registry.WriteUninstallEntry(scope, targetDir, manifest, localSetupPath, manifest.PayloadUncompressedBytes, options.User);

            progress?.Report(new InstallerProgress("Finishing repair...", "Mi Manager repair complete.", 100));
            string msg = rebootRequired
                ? $"Mi Manager {manifest.AppVersion} files at '{targetDir}' were repaired while preserving your settings. A restart is required to finish .NET 8 Runtime setup."
                : $"Mi Manager {manifest.AppVersion} at '{targetDir}' was repaired. Your configuration and personal settings were preserved.";
            _log.Info(msg);

            return InstallerResult.Succeeded(
                rebootRequired ? "Repair complete (restart required)" : "Mi Manager repaired",
                msg,
                installedPath: targetDir,
                rebootRequired: rebootRequired);
        }
        catch (Exception ex)
        {
            _log.Error("Repair failed. Existing user configuration was preserved.", ex);
            return InstallerResult.FromException(ex);
        }
    }

    public async Task<InstallerResult> FactoryResetAsync(
        FactoryResetOptions options,
        IProgress<InstallerProgress>? progress = null,
        CancellationToken ct = default)
    {
        var warnings = new List<string>();
        try
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new InstallerProgress("Checking installation...", "Locating Mi Manager configuration...", 10));

            var detected = DetectInstallation(options.InstallDirectory, options.User);
            string? installDir = !string.IsNullOrWhiteSpace(options.InstallDirectory)
                ? options.InstallDirectory
                : detected.InstallDirectory;

            if (detected.Status == InstallStatus.NotInstalled && !HasAnyUserConfig(installDir, options.User))
            {
                throw new InstallerException(
                    InstallerErrorCode.NotInstalled,
                    "No installation or configuration found",
                    "Mi Manager does not appear to be installed and no user configuration files exist.",
                    isRecoverable: false);
            }

            _log.Info("Starting Factory Reset (application files, dependencies, and shortcuts will be preserved).");

            // Stop all running Mi Manager processes first so nothing writes config back out during reset
            progress?.Report(new InstallerProgress("Stopping running instances...", "Ensuring Mi Manager is closed before resetting settings...", 35));
            await _procs.StopRunningAppProcessesAsync(ShutdownReason.FactoryReset, options.User, ct).ConfigureAwait(false);

            // Restore any persisted OS/hardware mutations recorded in system-recovery.json
            progress?.Report(new InstallerProgress("Restoring system settings...", "Restoring Windows power and hardware settings...", 55));
            var recoveryReport = _recoveryRestorer.RestoreFromJournal(options.User);
            if (recoveryReport.Warnings.Count > 0)
                warnings.AddRange(recoveryReport.Warnings);

            progress?.Report(new InstallerProgress("Resetting configuration...", "Removing Mi Manager configuration files...", 70));
            int removedCount = 0;

            string appDataDir = options.User.MiManagerDataDir;
            removedCount += DeleteConfigFilesInDirectory(appDataDir);

            // Also handle portable config files beside executable if present
            if (!string.IsNullOrWhiteSpace(installDir) && IsPortableConfigPresent(installDir))
                removedCount += DeleteConfigFilesInDirectory(installDir);

            // Check legacy XiControl folder without touching unrelated user data, and warn if config.json exists there
            string legacyConfig = Path.Combine(options.User.LegacyXiControlDataDir, "config.json");
            if (File.Exists(legacyConfig))
            {
                string warn = $"Legacy configuration detected at '{legacyConfig}'. Mi Manager may re-import it automatically on next launch unless removed manually.";
                _log.Warn(warn);
                warnings.Add(warn);
            }

            progress?.Report(new InstallerProgress("Finishing Factory Reset...", "Configuration reset complete.", 100));
            string msg = removedCount > 0
                ? $"Removed {removedCount} user configuration file(s). Mi Manager will create fresh default settings on its next launch. Installed binaries, shortcuts, and dependencies were preserved."
                : "No user configuration files were present (already at defaults). Installed binaries, shortcuts, and dependencies were preserved.";
            _log.Info(msg);

            return InstallerResult.Succeeded("Factory Reset complete", msg, installedPath: installDir, warnings: warnings);
        }
        catch (Exception ex)
        {
            _log.Error("Factory Reset failed.", ex);
            return InstallerResult.FromException(ex);
        }
    }

    public async Task<InstallerResult> UninstallAsync(
        UninstallOptions options,
        IProgress<InstallerProgress>? progress = null,
        CancellationToken ct = default)
    {
        var warnings = new List<string>();
        try
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new InstallerProgress("Checking installation...", "Inspecting installed Mi Manager files and registrations...", 10));

            var detected = DetectInstallation(options.InstallDirectory, options.User);
            string? installDir = !string.IsNullOrWhiteSpace(options.InstallDirectory)
                ? _env.NormalizeAndValidateInstallPath(options.InstallDirectory)
                : detected.InstallDirectory;

            if (string.IsNullOrWhiteSpace(installDir))
            {
                throw new InstallerException(
                    InstallerErrorCode.NotInstalled,
                    "Mi Manager is not installed",
                    "No Mi Manager installation directory was found to uninstall.",
                    isRecoverable: false);
            }

            _log.Info($"Starting Uninstall from '{installDir}' (RemoveUserConfiguration={options.RemoveUserConfiguration}).");

            // 1. Stop running processes gracefully before removing files
            progress?.Report(new InstallerProgress("Stopping running instances...", "Closing running Mi Manager processes...", 25));
            await _procs.StopRunningAppProcessesAsync(ShutdownReason.Uninstall, options.User, ct).ConfigureAwait(false);

            // 2. Restore any persisted OS/hardware mutations independently of MMHP shutdown
            progress?.Report(new InstallerProgress("Restoring system settings...", "Restoring Windows power and hardware settings...", 35));
            var recoveryReport = _recoveryRestorer.RestoreFromJournal(options.User);
            if (recoveryReport.Warnings.Count > 0)
                warnings.AddRange(recoveryReport.Warnings);

            // 3. Remove owned scheduled tasks / services
            progress?.Report(new InstallerProgress("Removing components...", "Removing background tasks and registrations...", 40));
            _components.UnregisterAllOwnedComponents(detected.State, options.User);

            // 3. Remove shortcuts and registry entries
            _shortcuts.RemoveAppShortcuts(options.User);
            _registry.RemoveUninstallEntries(options.User);

            // 4. Remove ONLY tracked application files (preserving any unrelated user files)
            progress?.Report(new InstallerProgress("Uninstalling Mi Manager...", "Removing Mi Manager application files...", 65));
            var manifest = _payload.LoadManifest();
            RemoveTrackedFilesFromDirectory(installDir, detected.State, manifest, keepSetupSelf: options.DeferSelfDeletion);

            // 5. Optionally remove user configuration
            if (options.RemoveUserConfiguration)
            {
                progress?.Report(new InstallerProgress("Removing configuration...", "Removing Mi Manager user configuration...", 85));
                RemoveUserDataDirectory(options.User.MiManagerDataDir);
                if (IsPortableConfigPresent(installDir))
                    DeleteConfigFilesInDirectory(installDir);
                TryDeleteEmptyDirectory(installDir);
            }
            else
            {
                _log.Info($"Preserved user configuration in '{options.User.MiManagerDataDir}'.");
            }

            progress?.Report(new InstallerProgress("Finishing uninstallation...", "Mi Manager has been uninstalled.", 100));
            string msg = options.RemoveUserConfiguration
                ? $"Mi Manager and its user configuration were removed from '{installDir}'. Shared runtimes such as .NET 8 were preserved."
                : $"Mi Manager was uninstalled from '{installDir}'. Your user configuration and shared runtimes were preserved.";
            _log.Info(msg);

            return InstallerResult.Succeeded("Mi Manager uninstalled", msg, installedPath: installDir, warnings: warnings);
        }
        catch (Exception ex)
        {
            _log.Error("Uninstallation failed.", ex);
            return InstallerResult.FromException(ex);
        }
    }

    private void RemoveTrackedFilesFromDirectory(
        string installDir,
        InstallState? state,
        PayloadManifest manifest,
        bool keepSetupSelf)
    {
        if (!Directory.Exists(installDir)) return;

        var filesToRemove = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (state?.TrackedFiles is { Count: > 0 })
        {
            foreach (string f in state.TrackedFiles) filesToRemove.Add(f);
        }
        else
        {
            foreach (string f in CriticalAppFiles) filesToRemove.Add(f);
            filesToRemove.Add(SetupCopyFileName);
            try
            {
                foreach (string entry in _payload.ListAppPayloadEntries(manifest))
                    filesToRemove.Add(entry);
            }
            catch { /* best effort */ }
        }

        filesToRemove.Add(StateFileName);

        string normalizedRoot = Path.GetFullPath(installDir).TrimEnd('\\') + Path.DirectorySeparatorChar;
        string currentExe = Environment.ProcessPath ?? "";
        int deleted = 0;

        foreach (string rel in filesToRemove)
        {
            string full = Path.GetFullPath(Path.Combine(installDir, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase)) continue;
            if (keepSetupSelf && string.Equals(Path.GetFileName(full), SetupCopyFileName, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrEmpty(currentExe) && string.Equals(full, Path.GetFullPath(currentExe), StringComparison.OrdinalIgnoreCase)) continue;

            if (File.Exists(full))
            {
                try
                {
                    File.Delete(full);
                    deleted++;
                }
                catch (UnauthorizedAccessException ex)
                {
                    throw new InstallerException(
                        InstallerErrorCode.InsufficientPermissions,
                        "Administrator permission required",
                        $"Permission denied deleting '{full}'.",
                        5,
                        isRecoverable: true,
                        innerException: ex);
                }
                catch (IOException ex)
                {
                    throw new InstallerException(
                        InstallerErrorCode.FileOperationFailed,
                        "Locked file encountered",
                        $"Could not delete '{full}': {ex.Message}",
                        ex.HResult,
                        isRecoverable: true,
                        innerException: ex);
                }
            }
        }

        _log.Info($"Removed {deleted} tracked application file(s) from '{installDir}'.");

        // Clean empty subdirectories bottom-up
        try
        {
            foreach (string sub in Directory.GetDirectories(installDir, "*", SearchOption.AllDirectories)
                         .OrderByDescending(d => d.Length))
            {
                TryDeleteEmptyDirectory(sub);
            }
            if (!keepSetupSelf)
                TryDeleteEmptyDirectory(installDir);
        }
        catch { /* best effort */ }
    }

    private int DeleteConfigFilesInDirectory(string dir)
    {
        int removed = 0;
        if (!Directory.Exists(dir)) return 0;

        foreach (string name in new[] { "config.json", "extensions.json", "backend-extensions.json" })
        {
            string path = Path.Combine(dir, name);
            if (!File.Exists(path)) continue;
            try
            {
                File.Delete(path);
                _log.Info($"Deleted user configuration file '{path}'.");
                removed++;
            }
            catch (Exception ex)
            {
                throw new InstallerException(
                    InstallerErrorCode.FileOperationFailed,
                    "Failed to remove configuration file",
                    $"Could not delete '{path}': {ex.Message}",
                    ex.HResult,
                    isRecoverable: true,
                    innerException: ex);
            }
        }
        return removed;
    }

    private void RemoveUserDataDirectory(string dataDir)
    {
        if (!Directory.Exists(dataDir)) return;

        foreach (string name in new[] { "config.json", "extensions.json", "backend-extensions.json", "log.txt", "als-trace.txt" })
        {
            string path = Path.Combine(dataDir, name);
            if (!File.Exists(path)) continue;
            try
            {
                File.Delete(path);
                _log.Info($"Removed Mi Manager user file '{path}'.");
            }
            catch (Exception ex)
            {
                _log.Warn($"Could not delete '{path}': {ex.Message}");
            }
        }
        TryDeleteEmptyDirectory(dataDir);
    }

    private void CleanupPartialFreshInstall(
        string targetDir,
        IReadOnlyList<string>? extractedFiles,
        HashSet<string> preExistingFiles,
        List<string> newlyCreatedDirs)
    {
        if (extractedFiles is null || extractedFiles.Count == 0)
        {
            foreach (string d in newlyCreatedDirs.OrderByDescending(x => x.Length))
                TryDeleteEmptyDirectory(d);
            return;
        }

        _log.Warn($"Rolling back {extractedFiles.Count} extracted file(s) from aborted fresh install...");
        foreach (string rel in extractedFiles)
        {
            string full = Path.GetFullPath(Path.Combine(targetDir, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (preExistingFiles.Contains(full)) continue;
            if (File.Exists(full))
            {
                try { File.Delete(full); } catch { /* best effort */ }
            }
        }

        string statePath = Path.Combine(targetDir, StateFileName);
        if (!preExistingFiles.Contains(statePath) && File.Exists(statePath))
            try { File.Delete(statePath); } catch { }

        if (Directory.Exists(targetDir))
        {
            foreach (string sub in Directory.GetDirectories(targetDir, "*", SearchOption.AllDirectories)
                         .OrderByDescending(d => d.Length))
            {
                TryDeleteEmptyDirectory(sub);
            }
        }

        foreach (string d in newlyCreatedDirs.OrderByDescending(x => x.Length))
            TryDeleteEmptyDirectory(d);
    }

    private static void RecordDirectoryBaseline(string targetDir, List<string> newlyCreatedDirs, HashSet<string> preExistingFiles)
    {
        string? cur = Path.GetFullPath(targetDir);
        var missingChain = new List<string>();
        while (!string.IsNullOrEmpty(cur) && !Directory.Exists(cur))
        {
            missingChain.Add(cur);
            cur = Path.GetDirectoryName(cur);
        }
        newlyCreatedDirs.AddRange(missingChain);

        if (Directory.Exists(targetDir))
        {
            foreach (string f in Directory.GetFiles(targetDir, "*", SearchOption.AllDirectories))
                preExistingFiles.Add(Path.GetFullPath(f));
        }
    }

    private void CopySelfToInstallDir(string? setupSourcePath, string destinationPath)
    {
        if (string.IsNullOrWhiteSpace(setupSourcePath) || !File.Exists(setupSourcePath)) return;
        try
        {
            if (string.Equals(Path.GetFullPath(setupSourcePath), Path.GetFullPath(destinationPath), StringComparison.OrdinalIgnoreCase))
                return;
            File.Copy(setupSourcePath, destinationPath, overwrite: true);
            _log.Info($"Copied uninstaller/repair executable to '{destinationPath}'.");
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not copy setup executable to '{destinationPath}': {ex.Message}");
        }
    }

    private static void WriteState(string targetDir, InstallState state)
    {
        string path = Path.Combine(targetDir, StateFileName);
        File.WriteAllText(path, JsonSerializer.Serialize(state, JsonOpts));
    }

    private static InstallState? TryReadState(string installDir)
    {
        try
        {
            string path = Path.Combine(installDir, StateFileName);
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<InstallState>(File.ReadAllText(path), JsonOpts);
        }
        catch
        {
            return null;
        }
    }

    private static bool HasAnyInstallFootprint(string dir) =>
        Directory.Exists(dir) &&
        (File.Exists(Path.Combine(dir, "MiManager.exe")) ||
         File.Exists(Path.Combine(dir, StateFileName)) ||
         File.Exists(Path.Combine(dir, "MiManager.dll")));

    private static bool HasAnyUserConfig(string? installDir, UserSessionContext user)
    {
        string appData = user.MiManagerDataDir;
        if (File.Exists(Path.Combine(appData, "config.json")) ||
            File.Exists(Path.Combine(appData, "extensions.json")))
        {
            return true;
        }
        return !string.IsNullOrWhiteSpace(installDir) && IsPortableConfigPresent(installDir);
    }

    private static bool IsPortableConfigPresent(string installDir) =>
        File.Exists(Path.Combine(installDir, "config.json")) ||
        File.Exists(Path.Combine(installDir, ".portable")) ||
        File.Exists(Path.Combine(installDir, "portable.txt"));

    private static void TryDeleteEmptyDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir, recursive: false);
        }
        catch { /* ignore */ }
    }

    private static string NormalizeSafe(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}

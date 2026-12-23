using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace MiManager.Installer.Core;

public interface IDependencyDetector
{
    DependencyReport Inspect(Version minDotNetVersion);
}

public interface IDependencyRunner
{
    Task<(int ExitCode, string? InstallerLogTail)> RunSilentInstallerAsync(
        string installerPath,
        string arguments,
        string logPath,
        CancellationToken ct);
}

public sealed class SystemDependencyDetector : IDependencyDetector
{
    public DependencyReport Inspect(Version minDotNetVersion)
    {
        try
        {
            var versions = new List<Version>();
            string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string netCoreShared = Path.Combine(progFiles, "dotnet", "shared", "Microsoft.NETCore.App");
            string fxrDir = Path.Combine(progFiles, "dotnet", "host", "fxr");

            if (Directory.Exists(netCoreShared))
            {
                foreach (string dir in Directory.GetDirectories(netCoreShared))
                {
                    string name = Path.GetFileName(dir);
                    if (Version.TryParse(name, out var v) && v.Major == minDotNetVersion.Major)
                        versions.Add(v);
                }
            }

            // Also inspect registry for x64 sharedfx entries
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.NETCore.App");
                if (key is not null)
                {
                    foreach (string valName in key.GetValueNames())
                    {
                        if (Version.TryParse(valName, out var v) && v.Major == minDotNetVersion.Major)
                            versions.Add(v);
                    }
                }
            }
            catch { /* non-fatal registry read */ }

            bool hasHostFxr = Directory.Exists(fxrDir) &&
                              Directory.GetDirectories(fxrDir).Any(d =>
                                  Version.TryParse(Path.GetFileName(d), out var fv) && fv.Major >= minDotNetVersion.Major);

            var compatible = versions
                .Where(v => v >= minDotNetVersion)
                .OrderByDescending(v => v)
                .FirstOrDefault();

            if (compatible is not null && hasHostFxr)
            {
                return new DependencyReport
                {
                    DotNet8State = DependencyCheckState.Satisfied,
                    DotNet8Version = compatible.ToString(),
                    WindowsAppSdkState = DependencyCheckState.BundledSelfContained,
                    VcRedistState = DependencyCheckState.NotRequired
                };
            }

            if (versions.Count > 0)
            {
                var found = versions.OrderByDescending(v => v).First();
                return new DependencyReport
                {
                    DotNet8State = DependencyCheckState.IncompatibleVersion,
                    DotNet8Version = found.ToString(),
                    WindowsAppSdkState = DependencyCheckState.BundledSelfContained,
                    VcRedistState = DependencyCheckState.NotRequired
                };
            }

            return new DependencyReport
            {
                DotNet8State = DependencyCheckState.Missing,
                WindowsAppSdkState = DependencyCheckState.BundledSelfContained,
                VcRedistState = DependencyCheckState.NotRequired
            };
        }
        catch (Exception ex)
        {
            return new DependencyReport
            {
                DotNet8State = DependencyCheckState.CheckFailed,
                ErrorDetail = ex.Message
            };
        }
    }
}

public sealed class ProcessDependencyRunner : IDependencyRunner
{
    public async Task<(int ExitCode, string? InstallerLogTail)> RunSilentInstallerAsync(
        string installerPath,
        string arguments,
        string logPath,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = installerPath,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        using var proc = Process.Start(psi)
            ?? throw new InstallerException(
                InstallerErrorCode.DependencyInstallFailed,
                "Could not start prerequisite installer",
                $"Failed to launch '{Path.GetFileName(installerPath)}'.",
                isRecoverable: true);

        try
        {
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!proc.HasExited)
                    proc.Kill(entireProcessTree: true);
            }
            catch { /* best effort */ }
            throw;
        }

        string? tail = ReadLogTail(logPath, 20);
        return (proc.ExitCode, tail);
    }

    private static string? ReadLogTail(string logPath, int maxLines)
    {
        try
        {
            if (!File.Exists(logPath)) return null;
            var lines = File.ReadLines(logPath).TakeLast(maxLines).ToArray();
            return lines.Length == 0 ? null : string.Join(Environment.NewLine, lines);
        }
        catch
        {
            return null;
        }
    }
}

public sealed class DependencyManager
{
    private readonly IDependencyDetector _detector;
    private readonly IDependencyRunner _runner;
    private readonly IPayloadSource _payloadSource;
    private readonly IInstallerLogger _log;

    public DependencyManager(
        IDependencyDetector detector,
        IDependencyRunner runner,
        IPayloadSource payloadSource,
        IInstallerLogger log)
    {
        _detector = detector;
        _runner = runner;
        _payloadSource = payloadSource;
        _log = log;
    }

    public DependencyReport InspectAndLog(PayloadManifest manifest)
    {
        var minVer = Version.TryParse(manifest.DotnetRuntimeMinVersion, out var parsed)
            ? parsed
            : new Version(8, 0, 0);

        var report = _detector.Inspect(minVer);
        switch (report.DotNet8State)
        {
            case DependencyCheckState.Satisfied:
                _log.Info($"Dependency check: .NET 8 Runtime x64 satisfied (version {report.DotNet8Version} >= {minVer}).");
                break;
            case DependencyCheckState.IncompatibleVersion:
                _log.Warn($"Dependency check: found incompatible .NET 8 Runtime ({report.DotNet8Version}); requires >= {minVer}.");
                break;
            case DependencyCheckState.Missing:
                _log.Warn($"Dependency check: .NET 8 Runtime x64 (>= {minVer}) is not installed.");
                break;
            case DependencyCheckState.CheckFailed:
                _log.Warn($"Dependency check warning: could not inspect .NET 8 Runtime ({report.ErrorDetail}).");
                break;
        }

        _log.Info("Dependency check: Windows App SDK 2.7.2 runtime is self-contained in Mi Manager package (no separate runtime needed).");
        _log.Info("Dependency check: Visual C++ Redistributable is not required (zero VCRUNTIME140/MSVCP140 imports).");
        return report;
    }

    public async Task<bool> EnsureDependenciesInstalledAsync(
        PayloadManifest manifest,
        IProgress<InstallerProgress>? progress,
        CancellationToken ct)
    {
        var report = InspectAndLog(manifest);
        if (report.DotNet8State == DependencyCheckState.CheckFailed)
        {
            throw new InstallerException(
                InstallerErrorCode.DependencyCheckFailed,
                "Dependency detection failed",
                $"Unable to verify installed .NET 8 Runtime: {report.ErrorDetail}",
                isRecoverable: true);
        }

        if (!report.NeedsDotNetInstall)
            return false; // No reboot required

        ct.ThrowIfCancellationRequested();
        progress?.Report(new InstallerProgress("Installing dependencies...", "Preparing bundled .NET 8 Runtime (x64)...", 15));

        string tempDir = Path.Combine(Path.GetTempPath(), $"MiManager-Deps-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string installerPath = Path.Combine(tempDir, manifest.DotnetRuntimeFileName);
        string burnLogPath = Path.Combine(tempDir, "dotnet8-runtime-install.log");

        try
        {
            await _payloadSource.ExtractDotNetInstallerAsync(manifest, installerPath, ct).ConfigureAwait(false);
            _log.Info($"Extracted bundled prerequisite '{manifest.DotnetRuntimeFileName}' to '{installerPath}'.");

            if (!string.IsNullOrWhiteSpace(manifest.DotnetRuntimeSha256))
            {
                string actualHash = await ComputeSha256Async(installerPath, ct).ConfigureAwait(false);
                if (!string.Equals(actualHash, manifest.DotnetRuntimeSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InstallerException(
                        InstallerErrorCode.PayloadCorrupted,
                        "Corrupted prerequisite package",
                        $"SHA-256 verification failed for '{manifest.DotnetRuntimeFileName}' (expected {manifest.DotnetRuntimeSha256}, actual {actualHash}).",
                        isRecoverable: false);
                }
                _log.Info($"Verified SHA-256 checksum for '{manifest.DotnetRuntimeFileName}'.");
            }

            string args = $"/install /quiet /norestart /log \"{burnLogPath}\"";
            _log.Info($"Running silent prerequisite install: {manifest.DotnetRuntimeFileName} /install /quiet /norestart");
            progress?.Report(new InstallerProgress("Installing dependencies...", "Installing .NET 8 Runtime (x64) silently...", 25));

            var (exitCode, logTail) = await _runner.RunSilentInstallerAsync(installerPath, args, burnLogPath, ct).ConfigureAwait(false);
            _log.Info($".NET 8 Runtime installer exited with code {exitCode}.");

            var minVer = Version.TryParse(manifest.DotnetRuntimeMinVersion, out var parsed)
                ? parsed
                : new Version(8, 0, 0);

            var outcome = InterpretExitCode(exitCode, out string message, out bool recoverable);
            switch (outcome)
            {
                case RuntimeInstallOutcome.Succeeded:
                    break;
                case RuntimeInstallOutcome.RebootRequired:
                    _log.Warn($".NET 8 Runtime installer requested a system restart (exit code {exitCode}).");
                    break;
                case RuntimeInstallOutcome.CancelledByUser:
                    throw new InstallerException(
                        InstallerErrorCode.OperationCancelled,
                        "Dependency installation cancelled",
                        message,
                        exitCode,
                        isRecoverable: true);
                default:
                    if (!string.IsNullOrWhiteSpace(logTail))
                        _log.Error($"Prerequisite log tail:{Environment.NewLine}{logTail}");
                    throw new InstallerException(
                        exitCode == 5 ? InstallerErrorCode.InsufficientPermissions : InstallerErrorCode.DependencyInstallFailed,
                        "Dependency installation failed",
                        message,
                        exitCode,
                        isRecoverable: recoverable);
            }

            // Verify runtime is now detected (note: on 3010 reboot required, files may still need reboot if hostfxr isn't committed yet)
            var post = _detector.Inspect(minVer);
            if (post.DotNet8State != DependencyCheckState.Satisfied && outcome != RuntimeInstallOutcome.RebootRequired)
            {
                throw new InstallerException(
                    InstallerErrorCode.DependencyInstallFailed,
                    "Dependency verification failed",
                    $"The .NET 8 Runtime installer returned success (exit code {exitCode}), but .NET 8 Runtime (>= {minVer}) is still not detected.",
                    exitCode,
                    isRecoverable: true);
            }

            return outcome == RuntimeInstallOutcome.RebootRequired;
        }
        catch (System.ComponentModel.Win32Exception w32) when (w32.NativeErrorCode == 740 || w32.NativeErrorCode == 5)
        {
            throw new InstallerException(
                InstallerErrorCode.InsufficientPermissions,
                "Administrator permission required",
                "Administrator rights are required to install the .NET 8 Runtime.",
                w32.NativeErrorCode,
                isRecoverable: true,
                innerException: w32);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* best effort cleanup */ }
        }
    }

    public static RuntimeInstallOutcome InterpretExitCode(int exitCode, out string description, out bool recoverable)
    {
        switch (exitCode)
        {
            case 0:
                description = "Installed successfully.";
                recoverable = true;
                return RuntimeInstallOutcome.Succeeded;
            case 1638:
                description = "A newer or compatible version of .NET 8 Runtime is already installed (exit code 1638).";
                recoverable = true;
                return RuntimeInstallOutcome.Succeeded;
            case 3010:
            case 1641:
                description = $"A system restart is required to finish setting up .NET 8 Runtime (exit code {exitCode}).";
                recoverable = true;
                return RuntimeInstallOutcome.RebootRequired;
            case 1602:
                description = "The .NET 8 Runtime installation was cancelled (exit code 1602).";
                recoverable = true;
                return RuntimeInstallOutcome.CancelledByUser;
            case 1618:
                description = "Another Windows installation is currently in progress (exit code 1618). Wait for it to finish and retry.";
                recoverable = true;
                return RuntimeInstallOutcome.AnotherInstallInProgress;
            case 5:
                description = "Access was denied while installing .NET 8 Runtime (exit code 5). Administrator privileges are required.";
                recoverable = true;
                return RuntimeInstallOutcome.Failed;
            default:
                description = $"The .NET 8 Runtime installer failed with exit code {exitCode} (0x{exitCode:X8}).";
                recoverable = true;
                return RuntimeInstallOutcome.Failed;
        }
    }

    internal static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        using var sha = SHA256.Create();
        byte[] hash = await sha.ComputeHashAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

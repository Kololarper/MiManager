using System.Security.AccessControl;
using System.Security.Principal;

namespace MiManager.Installer.Core;

public interface IEnvironmentValidator
{
    string NormalizeAndValidateInstallPath(string rawPath);
    void EnsureDiskSpace(string targetDirectory, long requiredBytes);
    bool CanWriteToDirectory(string targetDirectory);
    bool RequiresElevationForDirectory(string targetDirectory);
    InstallScope DetermineScope(string targetDirectory);
}

public sealed class PathValidator : IEnvironmentValidator
{
    public const long SafetyMarginBytes = 50L * 1024 * 1024;

    public static string DefaultInstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Mi Manager");

    public static string DefaultPerUserInstallDirectory(UserSessionContext user) =>
        Path.Combine(user.LocalAppDataDir, "Programs", "Mi Manager");

    public string NormalizeAndValidateInstallPath(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            throw new InstallerException(
                InstallerErrorCode.InvalidInstallDirectory,
                "Invalid installation directory",
                "Please choose a non-empty installation folder.",
                isRecoverable: true);
        }

        string trimmed = rawPath.Trim().Trim('"');
        if (trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            throw new InstallerException(
                InstallerErrorCode.InvalidInstallDirectory,
                "Invalid installation directory",
                $"The path '{trimmed}' contains invalid filesystem characters.",
                isRecoverable: true);
        }

        if (!Path.IsPathFullyQualified(trimmed))
        {
            throw new InstallerException(
                InstallerErrorCode.InvalidInstallDirectory,
                "Invalid installation directory",
                $"Please specify a full absolute path (for example '{DefaultInstallDirectory}').",
                isRecoverable: true);
        }

        string normalized;
        try
        {
            normalized = Path.GetFullPath(trimmed).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex)
        {
            throw new InstallerException(
                InstallerErrorCode.InvalidInstallDirectory,
                "Invalid installation directory",
                $"The path '{trimmed}' could not be resolved: {ex.Message}",
                isRecoverable: true,
                innerException: ex);
        }

        string root = (Path.GetPathRoot(normalized) ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(normalized, root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InstallerException(
                InstallerErrorCode.InvalidInstallDirectory,
                "Invalid installation directory",
                "Installing directly to a drive root is not supported. Please choose a subfolder such as 'Mi Manager'.",
                isRecoverable: true);
        }

        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
        string sysDir = Environment.GetFolderPath(Environment.SpecialFolder.System).TrimEnd('\\');
        string tempDir = Path.GetTempPath().TrimEnd('\\');

        if (IsSameOrChildOf(normalized, sysDir) ||
            string.Equals(normalized, winDir, StringComparison.OrdinalIgnoreCase) ||
            IsSameOrChildOf(normalized, Path.Combine(winDir, "System32")) ||
            IsSameOrChildOf(normalized, Path.Combine(winDir, "SysWOW64")) ||
            IsSameOrChildOf(normalized, tempDir))
        {
            throw new InstallerException(
                InstallerErrorCode.InvalidInstallDirectory,
                "Protected or temporary directory",
                $"The selected path '{normalized}' is inside a Windows system or temporary folder and cannot be used.",
                isRecoverable: true);
        }

        return normalized;
    }

    public void EnsureDiskSpace(string targetDirectory, long requiredBytes)
    {
        if (requiredBytes <= 0) return;

        string? root = Path.GetPathRoot(targetDirectory);
        if (string.IsNullOrWhiteSpace(root)) return;

        try
        {
            var drive = new DriveInfo(root);
            if (!drive.IsReady)
            {
                throw new InstallerException(
                    InstallerErrorCode.InvalidInstallDirectory,
                    "Target drive unavailable",
                    $"Drive '{root}' is not ready.",
                    isRecoverable: true);
            }

            long needed = requiredBytes + SafetyMarginBytes;
            if (drive.AvailableFreeSpace < needed)
            {
                double reqMb = needed / (1024.0 * 1024.0);
                double availMb = drive.AvailableFreeSpace / (1024.0 * 1024.0);
                throw new InstallerException(
                    InstallerErrorCode.InsufficientDiskSpace,
                    "Insufficient disk space",
                    $"Drive '{root}' requires at least {reqMb:F0} MB free (including safety margin), but only {availMb:F0} MB is available.",
                    isRecoverable: true);
            }
        }
        catch (InstallerException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InstallerException(
                InstallerErrorCode.InvalidInstallDirectory,
                "Unable to access target drive",
                $"Could not inspect drive '{root}': {ex.Message}",
                isRecoverable: true,
                innerException: ex);
        }
    }

    public bool CanWriteToDirectory(string targetDirectory)
    {
        try
        {
            string? probeBase = FindExistingAncestor(targetDirectory);
            if (probeBase is null) return false;

            string probeFile = Path.Combine(probeBase, $".mimanager-probe-{Guid.NewGuid():N}");
            using (File.Create(probeFile, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) == 5)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    public bool RequiresElevationForDirectory(string targetDirectory) =>
        DetermineScope(targetDirectory) == InstallScope.PerMachine || !CanWriteToDirectory(targetDirectory);

    public InstallScope DetermineScope(string targetDirectory)
    {
        string normalized = Path.GetFullPath(targetDirectory).TrimEnd('\\');
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles).TrimEnd('\\');
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86).TrimEnd('\\');
        string commonAppData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData).TrimEnd('\\');

        if ((!string.IsNullOrEmpty(pf) && IsSameOrChildOf(normalized, pf)) ||
            (!string.IsNullOrEmpty(pf86) && IsSameOrChildOf(normalized, pf86)) ||
            (!string.IsNullOrEmpty(commonAppData) && IsSameOrChildOf(normalized, commonAppData)))
        {
            return InstallScope.PerMachine;
        }

        return InstallScope.PerUser;
    }

    public static bool IsCurrentProcessElevated()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsSameOrChildOf(string candidate, string parent)
    {
        if (string.IsNullOrEmpty(parent)) return false;
        string c = candidate.TrimEnd('\\');
        string p = parent.TrimEnd('\\');
        return string.Equals(c, p, StringComparison.OrdinalIgnoreCase) ||
               c.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string? FindExistingAncestor(string path)
    {
        string? cur = path;
        while (!string.IsNullOrEmpty(cur))
        {
            if (Directory.Exists(cur)) return cur;
            cur = Path.GetDirectoryName(cur);
        }
        return null;
    }
}

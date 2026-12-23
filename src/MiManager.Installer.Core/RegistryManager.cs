using Microsoft.Win32;

namespace MiManager.Installer.Core;

public sealed record UninstallRegistryEntry(string InstallLocation, string Version, InstallScope Scope);

public interface IRegistryManager
{
    UninstallRegistryEntry? TryReadUninstallEntry(UserSessionContext user);
    void WriteUninstallEntry(
        InstallScope scope,
        string installDirectory,
        PayloadManifest manifest,
        string setupExePathInInstallDir,
        long estimatedSizeBytes,
        UserSessionContext user);
    void RemoveUninstallEntries(UserSessionContext user);
}

public sealed class WindowsRegistryManager : IRegistryManager
{
    public const string UninstallSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MiManager";
    private readonly IInstallerLogger _log;

    public WindowsRegistryManager(IInstallerLogger log) => _log = log;

    public UninstallRegistryEntry? TryReadUninstallEntry(UserSessionContext user)
    {
        var machine = ReadFromHive(RegistryHive.LocalMachine, null, InstallScope.PerMachine);
        if (machine is not null) return machine;

        var currentUser = ReadUserHive(user);
        return currentUser;
    }

    public void WriteUninstallEntry(
        InstallScope scope,
        string installDirectory,
        PayloadManifest manifest,
        string setupExePathInInstallDir,
        long estimatedSizeBytes,
        UserSessionContext user)
    {
        using var key = OpenWritableKey(scope, user);
        string exePath = Path.Combine(installDirectory, "MiManager.exe");
        int estimatedKb = (int)Math.Max(1, Math.Min(int.MaxValue, estimatedSizeBytes / 1024));

        key.SetValue("DisplayName", manifest.ProductName, RegistryValueKind.String);
        key.SetValue("DisplayVersion", manifest.AppVersion, RegistryValueKind.String);
        key.SetValue("Publisher", manifest.Publisher, RegistryValueKind.String);
        key.SetValue("InstallLocation", installDirectory, RegistryValueKind.String);
        key.SetValue("DisplayIcon", $"\"{exePath}\",0", RegistryValueKind.String);
        key.SetValue("UninstallString", $"\"{setupExePathInInstallDir}\" --uninstall", RegistryValueKind.String);
        key.SetValue("QuietUninstallString", $"\"{setupExePathInInstallDir}\" --uninstall --quiet", RegistryValueKind.String);
        key.SetValue("ModifyPath", $"\"{setupExePathInInstallDir}\"", RegistryValueKind.String);
        key.SetValue("URLInfoAbout", "https://github.com/Oksion/XiControl", RegistryValueKind.String);
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"), RegistryValueKind.String);
        key.SetValue("EstimatedSize", estimatedKb, RegistryValueKind.DWord);
        key.SetValue("NoModify", 0, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 0, RegistryValueKind.DWord);
        key.SetValue("InstallScope", scope.ToString(), RegistryValueKind.String);
        key.SetValue("Components", string.Join(",", manifest.Components.Select(c => c.Id)), RegistryValueKind.String);

        _log.Info($"Registered application in Windows Apps & Features ({scope}).");
    }

    public void RemoveUninstallEntries(UserSessionContext user)
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            if (hklm.OpenSubKey(UninstallSubKey) is not null)
            {
                hklm.DeleteSubKeyTree(UninstallSubKey, throwOnMissingSubKey: false);
                _log.Info("Removed HKLM Uninstall registry entry.");
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new InstallerException(
                InstallerErrorCode.InsufficientPermissions,
                "Administrator permission required",
                "Cannot remove HKLM application registration without administrator rights.",
                5,
                isRecoverable: true,
                innerException: ex);
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(user.UserSid))
            {
                string foreignPath = $@"{user.UserSid}\{UninstallSubKey}";
                using var hku = Registry.Users.OpenSubKey(foreignPath);
                if (hku is not null)
                {
                    Registry.Users.DeleteSubKeyTree(foreignPath, throwOnMissingSubKey: false);
                    _log.Info("Removed user Uninstall registry entry.");
                    return;
                }
            }

            if (Registry.CurrentUser.OpenSubKey(UninstallSubKey) is not null)
            {
                Registry.CurrentUser.DeleteSubKeyTree(UninstallSubKey, throwOnMissingSubKey: false);
                _log.Info("Removed HKCU Uninstall registry entry.");
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not remove user Uninstall key: {ex.Message}");
        }
    }

    private static RegistryKey OpenWritableKey(InstallScope scope, UserSessionContext user)
    {
        if (scope == InstallScope.PerMachine)
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            return hklm.CreateSubKey(UninstallSubKey, writable: true);
        }

        if (!string.IsNullOrWhiteSpace(user.UserSid) &&
            !string.Equals(GetProcessSid(), user.UserSid, StringComparison.OrdinalIgnoreCase))
        {
            return Registry.Users.CreateSubKey($@"{user.UserSid}\{UninstallSubKey}", writable: true);
        }

        return Registry.CurrentUser.CreateSubKey(UninstallSubKey, writable: true);
    }

    private static UninstallRegistryEntry? ReadFromHive(RegistryHive hive, string? subKeyPrefix, InstallScope scope)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            string path = string.IsNullOrEmpty(subKeyPrefix) ? UninstallSubKey : $@"{subKeyPrefix}\{UninstallSubKey}";
            using var key = baseKey.OpenSubKey(path);
            if (key is null) return null;
            string? loc = key.GetValue("InstallLocation") as string;
            if (string.IsNullOrWhiteSpace(loc)) return null;
            string ver = key.GetValue("DisplayVersion") as string ?? "";
            return new UninstallRegistryEntry(loc, ver, scope);
        }
        catch
        {
            return null;
        }
    }

    private static UninstallRegistryEntry? ReadUserHive(UserSessionContext user)
    {
        if (!string.IsNullOrWhiteSpace(user.UserSid))
        {
            var viaSid = ReadFromHive(RegistryHive.Users, user.UserSid, InstallScope.PerUser);
            if (viaSid is not null) return viaSid;
        }
        return ReadFromHive(RegistryHive.CurrentUser, null, InstallScope.PerUser);
    }

    private static string GetProcessSid()
    {
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return id.User?.Value ?? "";
        }
        catch { return ""; }
    }
}

using System.Text.Json.Serialization;

namespace MiManager.Installer.Core;

public enum InstallerOperation
{
    Install,
    Repair,
    FactoryReset,
    Uninstall
}

public enum InstallStatus
{
    NotInstalled,
    Installed,
    Damaged
}

public enum InstallScope
{
    PerMachine,
    PerUser
}

public enum ComponentKind
{
    DesktopGui,
    HardwareService,
    HardwareScheduledTask
}

public enum StartupRegistrationKind
{
    None,
    StartMenuShortcut,
    ScheduledTask,
    WindowsService
}

public enum DependencyCheckState
{
    Satisfied,
    Missing,
    IncompatibleVersion,
    BundledSelfContained,
    NotRequired,
    CheckFailed
}

public enum RuntimeInstallOutcome
{
    Succeeded,
    RebootRequired,
    CancelledByUser,
    AnotherInstallInProgress,
    Failed
}

public enum AlreadyInstalledMode
{
    Prompt,
    InPlaceUpdate,
    MigrateToTarget,
    BlockDuplicate
}

public sealed record UserSessionContext
{
    public string AppDataDir { get; init; } = "";
    public string LocalAppDataDir { get; init; } = "";
    public string StartMenuProgramsDir { get; init; } = "";
    public string UserSid { get; init; } = "";
    public string UserName { get; init; } = "";

    public string MiManagerDataDir => Path.Combine(AppDataDir, "Mi Manager");
    public string LegacyXiControlDataDir => Path.Combine(AppDataDir, "XiControl");

    public static UserSessionContext FromCurrentUser()
    {
        string sid = "";
        string name = Environment.UserName;
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            sid = id.User?.Value ?? "";
            name = id.Name;
        }
        catch { /* best effort */ }

        return new UserSessionContext
        {
            AppDataDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            LocalAppDataDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            StartMenuProgramsDir = Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            UserSid = sid,
            UserName = name
        };
    }
}

public sealed class ComponentDescriptor
{
    public string Id { get; set; } = "";
    public string DisplayName { get; set; } = "";
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ComponentKind Kind { get; set; }
    public string RelativeExecutable { get; set; } = "";
    public string? LaunchArguments { get; set; }
    public bool RequiresElevation { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public StartupRegistrationKind StartupRegistration { get; set; }
    public string? StartupTargetName { get; set; }
    public bool EnabledByDefault { get; set; } = true;
}

public sealed class PayloadManifest
{
    public int ManifestVersion { get; set; } = 1;
    public string ProductName { get; set; } = "Mi Manager";
    public string Publisher { get; set; } = "Mi Manager Contributors (based on Oksion/XiControl)";
    public string AppVersion { get; set; } = "0.11.0";
    public string MinUpgradeFromVersion { get; set; } = "0.4.0";
    public int SupportedConfigSchemaVersion { get; set; } = 1;
    public string PayloadFileName { get; set; } = "payload.zip";
    public string PayloadSha256 { get; set; } = "";
    public long PayloadUncompressedBytes { get; set; }
    public int PayloadFileCount { get; set; }
    public string DotnetRuntimeFileName { get; set; } = "dotnet-runtime-8-win-x64.exe";
    public string DotnetRuntimeSha256 { get; set; } = "";
    public long DotnetRuntimeSizeBytes { get; set; }
    public string DotnetRuntimeMinVersion { get; set; } = "8.0.0";
    public string WindowsAppSdkMode { get; set; } = "BundledSelfContained";
    public string VcRedistMode { get; set; } = "NotRequired";
    public List<ComponentDescriptor> Components { get; set; } = new();
}

public sealed class InstallState
{
    public int ManifestVersion { get; set; } = 1;
    public string ProductName { get; set; } = "Mi Manager";
    public string Version { get; set; } = "";
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public InstallScope InstallScope { get; set; }
    public string InstallDirectory { get; set; } = "";
    public DateTimeOffset InstalledAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<ComponentDescriptor> Components { get; set; } = new();
    public List<string> TrackedFiles { get; set; } = new();
}

public sealed record DetectedInstallation
{
    public InstallStatus Status { get; init; }
    public string? InstallDirectory { get; init; }
    public string? Version { get; init; }
    public InstallScope Scope { get; init; }
    public bool HasExecutable { get; init; }
    public bool HasStateFile { get; init; }
    public bool HasRegistryEntry { get; init; }
    public IReadOnlyList<string> MissingCriticalFiles { get; init; } = Array.Empty<string>();
    public InstallState? State { get; init; }
    public bool HasUserConfig { get; init; }
}

public sealed record DependencyReport
{
    public DependencyCheckState DotNet8State { get; init; }
    public string? DotNet8Version { get; init; }
    public DependencyCheckState WindowsAppSdkState { get; init; } = DependencyCheckState.BundledSelfContained;
    public DependencyCheckState VcRedistState { get; init; } = DependencyCheckState.NotRequired;
    public string? ErrorDetail { get; init; }

    public bool NeedsDotNetInstall =>
        DotNet8State is DependencyCheckState.Missing or DependencyCheckState.IncompatibleVersion;
}

public sealed record InstallerProgress(string Stage, string Detail, int Percent = -1);

public sealed class InstallOptions
{
    public string TargetDirectory { get; set; } = "";
    public UserSessionContext User { get; set; } = UserSessionContext.FromCurrentUser();
    public AlreadyInstalledMode AlreadyInstalledMode { get; set; } = AlreadyInstalledMode.InPlaceUpdate;
    public bool CleanUserConfig { get; set; }
    public string? SetupExecutablePath { get; set; }
}

public sealed class RepairOptions
{
    public string? TargetDirectory { get; set; }
    public UserSessionContext User { get; set; } = UserSessionContext.FromCurrentUser();
    public string? SetupExecutablePath { get; set; }
}

public sealed class FactoryResetOptions
{
    public string? InstallDirectory { get; set; }
    public UserSessionContext User { get; set; } = UserSessionContext.FromCurrentUser();
}

public sealed class UninstallOptions
{
    public string? InstallDirectory { get; set; }
    public UserSessionContext User { get; set; } = UserSessionContext.FromCurrentUser();
    public bool RemoveUserConfiguration { get; set; }
    public bool DeferSelfDeletion { get; set; }
}

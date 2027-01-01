using System.Diagnostics;
using System.Security;
using System.Text;

namespace MiManager.Installer.Core;

public interface ITaskSchedulerRunner
{
    int Run(string arguments, out string stdOut);
}

public interface IComponentRegistrar
{
    void RegisterComponents(string installDirectory, PayloadManifest manifest, UserSessionContext user);
    void UnregisterAllOwnedComponents(InstallState? state, UserSessionContext user);
}

public sealed class SystemTaskSchedulerRunner : ITaskSchedulerRunner
{
    private readonly string _schtasks = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe");

    public int Run(string arguments, out string stdOut)
    {
        stdOut = "";
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = _schtasks,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var p = Process.Start(psi);
            if (p is null) return -1;
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            p.WaitForExit(10000);
            if (p.HasExited)
            {
                try { Task.WaitAll([outTask, errTask], 2000); } catch { /* ignore */ }
                stdOut = outTask.IsCompletedSuccessfully ? outTask.Result : "";
                return p.ExitCode;
            }
            return -1;
        }
        catch
        {
            return -1;
        }
    }
}

/// <summary>
/// Manages startup and background component registrations (scheduled tasks, Windows services).
/// Registers the per-user interactive <c>MiManager_MMHP_&lt;UserSid&gt;</c> scheduled task
/// (<c>HighestAvailable</c>, always available on demand, with optional logon trigger).
/// </summary>
public sealed class WindowsComponentRegistrar : IComponentRegistrar
{
    public const string MmhpTaskPrefix = "MiManager_MMHP_";
    public const string GuiTaskPrefix = "MiManager_GUI_";

    private readonly IInstallerLogger _log;
    private readonly ITaskSchedulerRunner _schtasks;

    public WindowsComponentRegistrar(IInstallerLogger log)
        : this(log, new SystemTaskSchedulerRunner())
    {
    }

    public WindowsComponentRegistrar(IInstallerLogger log, ITaskSchedulerRunner schtasks)
    {
        _log = log;
        _schtasks = schtasks ?? throw new ArgumentNullException(nameof(schtasks));
    }

    public static string ResolveTaskName(string? template, UserSessionContext user)
    {
        string sid = string.IsNullOrWhiteSpace(user.UserSid) ? "default" : user.UserSid.Trim();
        if (string.IsNullOrWhiteSpace(template))
            return MmhpTaskPrefix + sid;
        return template.Replace("{UserSid}", sid, StringComparison.OrdinalIgnoreCase);
    }

    public static string BuildMmhpTaskXml(string exePath, UserSessionContext user, bool enableLogonTrigger)
    {
        string userId = !string.IsNullOrWhiteSpace(user.UserSid)
            ? user.UserSid.Trim()
            : (string.IsNullOrWhiteSpace(user.UserName) ? Environment.UserName : user.UserName);
        string workDir = Path.GetDirectoryName(exePath) ?? "";

        string escUser = SecurityElement.Escape(userId) ?? "";
        string escExe = SecurityElement.Escape(exePath) ?? "";
        string escWorkDir = SecurityElement.Escape(workDir) ?? "";

        string triggersXml = enableLogonTrigger
            ? $"""
                  <Triggers>
                    <LogonTrigger>
                      <Enabled>true</Enabled>
                      <UserId>{escUser}</UserId>
                    </LogonTrigger>
                  </Triggers>
                """
            : "  <Triggers />";

        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>Mi Hardware Service — elevated interactive hardware daemon</Description>
              </RegistrationInfo>
            {triggersXml}
              <Principals>
                <Principal id="Author">
                  <UserId>{escUser}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{escExe}</Command>
                  <WorkingDirectory>{escWorkDir}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    public void RegisterComponents(string installDirectory, PayloadManifest manifest, UserSessionContext user)
    {
        foreach (var comp in manifest.Components)
        {
            if (comp.Kind == ComponentKind.DesktopGui)
            {
                string guiTaskName = GuiTaskPrefix + (string.IsNullOrWhiteSpace(user.UserSid) ? "default" : user.UserSid.Trim());
                string guiExePath = Path.Combine(installDirectory, comp.RelativeExecutable.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(guiExePath) && DetectExistingLogonTrigger(guiTaskName) == true)
                    RegisterGuiTask(guiTaskName, guiExePath, user);
                _log.Info($"Registered component '{comp.Id}' ({comp.DisplayName}) -> {comp.RelativeExecutable}.");
                continue;
            }

            if (comp.Kind == ComponentKind.HardwareScheduledTask &&
                comp.StartupRegistration == StartupRegistrationKind.ScheduledTask)
            {
                string taskName = ResolveTaskName(comp.StartupTargetName, user);
                string exePath = Path.Combine(installDirectory, comp.RelativeExecutable.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(exePath))
                {
                    _log.Warn($"MMHP executable '{exePath}' not found; skipping scheduled task registration '{taskName}'.");
                    continue;
                }

                // Preserve existing LogonTrigger choice on upgrade/repair; otherwise follow component default.
                bool enableLogonTrigger = DetectExistingLogonTrigger(taskName) ?? comp.EnabledByDefault;
                RegisterMmhpTask(taskName, exePath, user, enableLogonTrigger);
            }
            else if (comp.Kind == ComponentKind.HardwareService &&
                     comp.StartupRegistration == StartupRegistrationKind.WindowsService &&
                     !string.IsNullOrWhiteSpace(comp.StartupTargetName))
            {
                _log.Info($"Hardware Windows-service component '{comp.Id}' schema verified ({comp.StartupTargetName}).");
            }
        }
    }

    public bool SetMmhpLogonTrigger(string installDirectory, string exeRelativePath, UserSessionContext user, bool enableLogonTrigger)
    {
        string taskName = ResolveTaskName(null, user);
        string exePath = Path.Combine(installDirectory, exeRelativePath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(exePath))
            return false;

        return RegisterMmhpTask(taskName, exePath, user, enableLogonTrigger);
    }

    public static string BuildGuiTaskXml(string exePath, UserSessionContext user)
    {
        string userId = !string.IsNullOrWhiteSpace(user.UserSid)
            ? user.UserSid.Trim()
            : (string.IsNullOrWhiteSpace(user.UserName) ? Environment.UserName : user.UserName);
        string workDir = Path.GetDirectoryName(exePath) ?? "";

        string escUser = SecurityElement.Escape(userId) ?? "";
        string escExe = SecurityElement.Escape(exePath) ?? "";
        string escWorkDir = SecurityElement.Escape(workDir) ?? "";

        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>Mi Manager — launch GUI silently to system tray at login</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{escUser}</UserId>
                  <Delay>PT5S</Delay>
                </LogonTrigger>
                <SessionStateChangeTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{escUser}</UserId>
                  <StateChange>ConsoleConnect</StateChange>
                  <Delay>PT5S</Delay>
                </SessionStateChangeTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{escUser}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>LeastPrivilege</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{escExe}</Command>
                  <Arguments>--autostart</Arguments>
                  <WorkingDirectory>{escWorkDir}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    private bool RegisterGuiTask(string taskName, string exePath, UserSessionContext user)
    {
        string xml = BuildGuiTaskXml(exePath, user);
        string tempXml = Path.Combine(Path.GetTempPath(), $"MiManager-GUI-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(tempXml, xml, Encoding.Unicode);
            int rc = _schtasks.Run($"/create /tn \"{taskName}\" /xml \"{tempXml}\" /f", out _);
            if (rc == 0)
            {
                _log.Info($"Registered GUI autostart scheduled task '{taskName}' (Arguments=--autostart, RunLevel=LeastPrivilege).");
                return true;
            }
            _log.Warn($"Could not register GUI autostart scheduled task '{taskName}' (schtasks exit code {rc}).");
            return false;
        }
        finally
        {
            try { if (File.Exists(tempXml)) File.Delete(tempXml); } catch { /* ignore */ }
        }
    }

    private bool RegisterMmhpTask(string taskName, string exePath, UserSessionContext user, bool enableLogonTrigger)
    {
        string xml = BuildMmhpTaskXml(exePath, user, enableLogonTrigger);
        string tempXml = Path.Combine(Path.GetTempPath(), $"MiManager-MMHP-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(tempXml, xml, Encoding.Unicode);
            int rc = _schtasks.Run($"/create /tn \"{taskName}\" /xml \"{tempXml}\" /f", out _);
            if (rc == 0)
            {
                _log.Info($"Registered MMHP scheduled task '{taskName}' (LogonTrigger={enableLogonTrigger}, RunLevel=HighestAvailable, OnDemand=true).");
                return true;
            }

            if (rc == 5)
            {
                throw new InstallerException(
                    InstallerErrorCode.InsufficientPermissions,
                    "Administrator permission required",
                    $"Access denied while registering scheduled task '{taskName}'.",
                    5,
                    isRecoverable: true);
            }

            _log.Warn($"Could not register MMHP scheduled task '{taskName}' (schtasks exit code {rc}). Manual UAC fallback remains available.");
            return false;
        }
        finally
        {
            try { if (File.Exists(tempXml)) File.Delete(tempXml); } catch { /* ignore */ }
        }
    }

    private bool? DetectExistingLogonTrigger(string taskName)
    {
        int rc = _schtasks.Run($"/query /tn \"{taskName}\" /xml", out string xml);
        if (rc != 0 || string.IsNullOrWhiteSpace(xml))
            return null;
        try
        {
            var doc = System.Xml.Linq.XDocument.Parse(xml);
            var logon = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "LogonTrigger");
            if (logon is null) return false;
            var enabled = logon.Elements().FirstOrDefault(e => e.Name.LocalName == "Enabled");
            return enabled is null || !string.Equals(enabled.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return xml.Contains("<LogonTrigger>", StringComparison.OrdinalIgnoreCase);
        }
    }

    public void UnregisterAllOwnedComponents(InstallState? state, UserSessionContext user)
    {
        // Clean up any auto-start scheduled tasks created by Mi Manager / legacy XiControl
        var taskNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "XiControl",
            "MiManager",
            "MiManager_MMHP"
        };

        if (!string.IsNullOrWhiteSpace(user.UserSid))
        {
            taskNames.Add($"XiControl_{user.UserSid}");
            taskNames.Add(MmhpTaskPrefix + user.UserSid.Trim());
            taskNames.Add(GuiTaskPrefix + user.UserSid.Trim());
        }

        if (state is not null)
        {
            foreach (var comp in state.Components)
            {
                if (comp.StartupRegistration == StartupRegistrationKind.ScheduledTask &&
                    !string.IsNullOrWhiteSpace(comp.StartupTargetName))
                {
                    taskNames.Add(ResolveTaskName(comp.StartupTargetName, user));
                }
                else if (comp.StartupRegistration == StartupRegistrationKind.WindowsService &&
                         !string.IsNullOrWhiteSpace(comp.StartupTargetName))
                {
                    DeleteServiceIfPresent(comp.StartupTargetName!);
                }
            }
        }

        foreach (string taskName in taskNames)
            DeleteScheduledTaskIfPresent(taskName);
    }

    private void DeleteScheduledTaskIfPresent(string taskName)
    {
        int queryCode = _schtasks.Run($"/query /tn \"{taskName}\"", out _);
        if (queryCode != 0) return;

        int delCode = _schtasks.Run($"/delete /tn \"{taskName}\" /f", out _);
        if (delCode == 0)
            _log.Info($"Removed scheduled task '{taskName}'.");
        else if (delCode == 5)
            throw new InstallerException(
                InstallerErrorCode.InsufficientPermissions,
                "Administrator permission required",
                $"Access denied while removing scheduled task '{taskName}'.",
                5,
                isRecoverable: true);
        else
            _log.Warn($"Could not remove scheduled task '{taskName}' (schtasks exit code {delCode}).");
    }

    private void DeleteServiceIfPresent(string serviceName)
    {
        string sc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "sc.exe");
        int queryCode = RunHidden(sc, $"query \"{serviceName}\"");
        if (queryCode != 0) return;

        _ = RunHidden(sc, $"stop \"{serviceName}\"");
        int delCode = RunHidden(sc, $"delete \"{serviceName}\"");
        if (delCode == 0)
            _log.Info($"Removed Windows service '{serviceName}'.");
        else
            _log.Warn($"Could not remove Windows service '{serviceName}' (sc exit code {delCode}).");
    }

    private static int RunHidden(string exe, string args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var p = Process.Start(psi);
            if (p is null) return -1;
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            p.WaitForExit(10000);
            if (p.HasExited)
            {
                try { Task.WaitAll([outTask, errTask], 2000); } catch { /* ignore */ }
                return p.ExitCode;
            }
            return -1;
        }
        catch
        {
            return -1;
        }
    }
}

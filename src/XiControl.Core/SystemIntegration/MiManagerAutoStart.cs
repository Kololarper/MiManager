using System.Diagnostics;
using System.Security;
using System.Text;
using System.Xml.Linq;
using XiControl.Config;
using XiControl.Contracts;

namespace XiControl.SystemIntegration;

/// <summary>
/// Manages per-user Task Scheduler autostart entries for Mi Manager's two-process architecture:
/// <list type="bullet">
///   <item><c>MiManager_GUI_&lt;UserSid&gt;</c> — unelevated <c>MiManager.exe --autostart</c> (tray only, no Settings window).</item>
///   <item><c>MiManager_MMHP_&lt;UserSid&gt;</c> — elevated <c>MiHardwareService.exe</c> (optional logon trigger, always on-demand).</item>
/// </list>
/// Replaces upstream <see cref="AutoStart"/>, which pointed <c>Environment.ProcessPath</c> at
/// <c>MiHardwareService.exe</c> when called from the headless backend daemon.
/// </summary>
public static class MiManagerAutoStart
{
    public const string GuiTaskPrefix = "MiManager_GUI_";
    public const string MmhpTaskPrefix = IpcConstants.ScheduledTaskPrefix;
    public const string GuiExeName = "MiManager.exe";
    private const string LegacyTaskName = "XiControl";

    public readonly record struct AutoStartState(
        bool Enabled,
        bool HardwareOnly,
        bool GuiTaskEnabled,
        bool MmhpLogonEnabled,
        bool LegacyTaskPresent);

    private static string CurrentSid => SessionUser.Current.Sid;
    private static string CurrentName => SessionUser.Current.Name;

    public static string GuiTaskName => GuiTaskPrefix + CurrentSid;
    public static string MmhpTaskName => MmhpTaskPrefix + CurrentSid;
    private static string LegacyUserTaskName => $"XiControl_{CurrentSid}";
    private static string? StrayLegacyTaskName =>
        SessionUser.Current is { Foreign: true } u ? $"XiControl_{u.ProcessSid}" : null;

    private static string SchTasks =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe");

    public static AutoStartState ReadState()
    {
        bool guiEnabled = TaskExists(GuiTaskName);
        bool mmhpLogon = DetectLogonTrigger(MmhpTaskName) == true;
        bool legacyPresent = TaskExists(LegacyUserTaskName) || LegacyMachineTaskIsOurs();

        bool enabled = guiEnabled || mmhpLogon || legacyPresent;
        bool hardwareOnly = !guiEnabled && (mmhpLogon || legacyPresent);
        return new AutoStartState(enabled, hardwareOnly, guiEnabled, mmhpLogon, legacyPresent);
    }

    /// <summary>
    /// Applies the desired autostart mode:
    /// <list type="bullet">
    ///   <item><c>enabled = true, hardwareOnly = false</c>: starts both <c>MiManager.exe --autostart</c> (hidden in tray) and <c>MiHardwareService.exe</c> at login.</item>
    ///   <item><c>enabled = true, hardwareOnly = true</c>: starts only <c>MiHardwareService.exe</c> at login (no GUI/tray).</item>
    ///   <item><c>enabled = false</c>: removes the GUI task and clears the logon trigger on <c>MiManager_MMHP_&lt;SID&gt;</c> (leaving on-demand elevation intact).</item>
    /// </list>
    /// Always cleans up the broken legacy <c>XiControl_&lt;SID&gt;</c> task created by upstream <see cref="AutoStart"/>.
    /// </summary>
    public static bool Apply(bool enabled, bool hardwareOnly)
    {
        string installDir = ResolveInstallDirectory();
        string guiExe = Path.Combine(installDir, GuiExeName);
        string hwExe = Path.Combine(installDir, IpcConstants.HardwareExeName);

        bool ok = true;

        // Clean up legacy upstream tasks that pointed at MiHardwareService.exe --autostart
        DeleteTaskIfPresent(LegacyUserTaskName);
        if (StrayLegacyTaskName is { } stray)
            DeleteTaskIfPresent(stray);
        if (LegacyMachineTaskIsOurs())
            DeleteTaskIfPresent(LegacyTaskName);

        if (!enabled)
        {
            DeleteTaskIfPresent(GuiTaskName);
            if (File.Exists(hwExe))
                ok &= RegisterTask(MmhpTaskName, BuildMmhpTaskXml(hwExe, CurrentSid, CurrentName, enableLogonTrigger: false));
            Log.Write($"MiManagerAutoStart: disabled (ok={ok})");
            return ok;
        }

        // Keep MMHP registered with logon trigger for both Full and Hardware-only autostart modes.
        if (File.Exists(hwExe))
            ok &= RegisterTask(MmhpTaskName, BuildMmhpTaskXml(hwExe, CurrentSid, CurrentName, enableLogonTrigger: true));
        else
        {
            Log.Write($"MiManagerAutoStart: '{hwExe}' not found; skipping MMHP task update.");
            ok = false;
        }

        if (hardwareOnly)
        {
            DeleteTaskIfPresent(GuiTaskName);
        }
        else
        {
            if (File.Exists(guiExe))
                ok &= RegisterTask(GuiTaskName, BuildGuiTaskXml(guiExe, CurrentSid, CurrentName));
            else
            {
                Log.Write($"MiManagerAutoStart: '{guiExe}' not found; cannot register GUI autostart task.");
                ok = false;
            }
        }

        Log.Write($"MiManagerAutoStart: applied enabled={enabled}, hardwareOnly={hardwareOnly}, ok={ok}");
        return ok;
    }

    public static string BuildGuiTaskXml(string exePath, string userSid, string userName)
    {
        string userId = !string.IsNullOrWhiteSpace(userSid) ? userSid.Trim() : userName;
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
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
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
                  <Arguments>{ShellContractConstants.AutoStartArg}</Arguments>
                  <WorkingDirectory>{escWorkDir}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    public static string BuildMmhpTaskXml(string exePath, string userSid, string userName, bool enableLogonTrigger)
    {
        string userId = !string.IsNullOrWhiteSpace(userSid) ? userSid.Trim() : userName;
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
                    <SessionStateChangeTrigger>
                      <Enabled>true</Enabled>
                      <UserId>{escUser}</UserId>
                      <StateChange>ConsoleConnect</StateChange>
                    </SessionStateChangeTrigger>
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

    private static string ResolveInstallDirectory()
    {
        if (Environment.ProcessPath is { Length: > 0 } procPath &&
            Path.GetDirectoryName(procPath) is { Length: > 0 } dir)
            return dir;
        return AppContext.BaseDirectory;
    }

    private static bool TaskExists(string taskName) =>
        RunSchTasks($"/query /tn \"{taskName}\"", out _) == 0;

    private static bool? DetectLogonTrigger(string taskName)
    {
        int rc = RunSchTasks($"/query /tn \"{taskName}\" /xml", out string xml);
        if (rc != 0 || string.IsNullOrWhiteSpace(xml))
            return null;
        try
        {
            var doc = XDocument.Parse(xml);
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

    private static bool LegacyMachineTaskIsOurs()
    {
        int rc = RunSchTasks($"/query /tn \"{LegacyTaskName}\" /xml", out string xml);
        if (rc != 0 || string.IsNullOrWhiteSpace(xml))
            return false;
        try
        {
            var doc = XDocument.Parse(xml);
            foreach (var uid in doc.Descendants().Where(e => e.Name.LocalName == "UserId"))
            {
                string val = uid.Value.Trim();
                if ((!string.IsNullOrWhiteSpace(CurrentSid) && string.Equals(val, CurrentSid, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(CurrentName) && string.Equals(val, CurrentName, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool RegisterTask(string taskName, string xml)
    {
        string tempXml = Path.Combine(Path.GetTempPath(), $"MiManager-Task-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(tempXml, xml, Encoding.Unicode);
            int rc = RunSchTasks($"/create /tn \"{taskName}\" /xml \"{tempXml}\" /f", out _);
            if (rc != 0)
                Log.Write($"MiManagerAutoStart: schtasks /create '{taskName}' failed with exit code {rc}");
            return rc == 0;
        }
        catch (Exception ex)
        {
            Log.Ex($"MiManagerAutoStart.Register({taskName})", ex);
            return false;
        }
        finally
        {
            try { if (File.Exists(tempXml)) File.Delete(tempXml); } catch { /* ignore */ }
        }
    }

    private static void DeleteTaskIfPresent(string taskName)
    {
        if (!TaskExists(taskName)) return;
        int rc = RunSchTasks($"/delete /tn \"{taskName}\" /f", out _);
        if (rc != 0)
            Log.Write($"MiManagerAutoStart: schtasks /delete '{taskName}' exited with code {rc}");
    }

    private static int RunSchTasks(string arguments, out string stdOut)
    {
        stdOut = "";
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = SchTasks,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var p = Process.Start(psi);
            if (p is null) return -1;
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            p.WaitForExit(10_000);
            if (p.HasExited)
            {
                try { Task.WaitAll([outTask, errTask], 2_000); } catch { /* ignore */ }
                stdOut = outTask.IsCompletedSuccessfully ? outTask.Result : "";
                return p.ExitCode;
            }
            return -1;
        }
        catch (Exception ex)
        {
            Log.Ex("MiManagerAutoStart.RunSchTasks", ex);
            return -1;
        }
    }
}

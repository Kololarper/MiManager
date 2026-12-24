using System.ComponentModel;
using System.Diagnostics;

namespace MiManager.Installer.Core;

public enum ShutdownReason
{
    Exit,
    Update,
    Repair,
    FactoryReset,
    Uninstall
}

public interface IProcessManager
{
    IReadOnlyList<string> GetRunningAppProcesses();
    Task StopRunningAppProcessesAsync(CancellationToken ct);
    Task StopRunningAppProcessesAsync(ShutdownReason reason, UserSessionContext? user, CancellationToken ct) =>
        StopRunningAppProcessesAsync(ct);
}

public sealed class SystemProcessManager : IProcessManager
{
    public const string ShutdownEventPrefix = "Local\\MiManager.Shutdown.";

    public static readonly string[] TargetProcessNames =
    [
        "MiManager",
        "XiControl",
        "MiHardwareService",
        "MiManager.Hardware",
        "MMHP"
    ];

    private readonly IInstallerLogger _log;

    public SystemProcessManager(IInstallerLogger log) => _log = log;

    public IReadOnlyList<string> GetRunningAppProcesses()
    {
        int selfPid = Environment.ProcessId;
        var found = new List<string>();
        foreach (string name in TargetProcessNames)
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                try
                {
                    if (p.Id != selfPid && !p.HasExited)
                        found.Add($"{p.ProcessName} (PID {p.Id})");
                }
                catch { /* ignore transient exit */ }
                finally { p.Dispose(); }
            }
        }
        return found;
    }

    public Task StopRunningAppProcessesAsync(CancellationToken ct) =>
        StopRunningAppProcessesAsync(ShutdownReason.Update, user: null, ct);

    public async Task StopRunningAppProcessesAsync(ShutdownReason reason, UserSessionContext? user, CancellationToken ct)
    {
        string sid = !string.IsNullOrWhiteSpace(user?.UserSid)
            ? user!.UserSid.Trim()
            : UserSessionContext.FromCurrentUser().UserSid;

        // 1. Signal session-scoped graceful shutdown event so MMHP can restore Energy Saver / Awake / hooks cleanly.
        bool signaledGraceful = TrySignalGracefulShutdown(sid, reason);

        int selfPid = Environment.ProcessId;
        foreach (string name in TargetProcessNames)
        {
            Process[] procs = Process.GetProcessesByName(name);
            foreach (var p in procs)
            {
                using (p)
                {
                    if (p.Id == selfPid) continue;
                    try
                    {
                        if (p.HasExited) continue;
                        _log.Info($"Stopping running process {p.ProcessName} (PID {p.Id}, reason={reason})...");

                        if (signaledGraceful &&
                            (string.Equals(p.ProcessName, "MiManager", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(p.ProcessName, "MiHardwareService", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(p.ProcessName, "MiManager.Hardware", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(p.ProcessName, "MMHP", StringComparison.OrdinalIgnoreCase)))
                        {
                            using var graceCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            graceCts.CancelAfter(TimeSpan.FromSeconds(5.0));
                            try { await p.WaitForExitAsync(graceCts.Token).ConfigureAwait(false); }
                            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                        }

                        if (!p.HasExited)
                        {
                            try
                            {
                                if (p.CloseMainWindow())
                                {
                                    using var graceCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                    graceCts.CancelAfter(TimeSpan.FromSeconds(2.5));
                                    try { await p.WaitForExitAsync(graceCts.Token).ConfigureAwait(false); }
                                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                                }
                            }
                            catch (Win32Exception w32) when (w32.NativeErrorCode == 5)
                            {
                                throw new InstallerException(
                                    InstallerErrorCode.InsufficientPermissions,
                                    "Administrator permission required",
                                    $"Cannot stop elevated process {p.ProcessName} (PID {p.Id}) without administrator rights.",
                                    5,
                                    isRecoverable: true,
                                    innerException: w32);
                            }
                            catch { /* proceed to kill if needed */ }
                        }

                        if (!p.HasExited)
                        {
                            _log.Warn($"Process {p.ProcessName} (PID {p.Id}) did not exit gracefully; falling back to forced termination.");
                            try
                            {
                                p.Kill(entireProcessTree: true);
                            }
                            catch (Win32Exception w32) when (w32.NativeErrorCode == 5)
                            {
                                throw new InstallerException(
                                    InstallerErrorCode.InsufficientPermissions,
                                    "Administrator permission required",
                                    $"Access denied while stopping elevated process {p.ProcessName} (PID {p.Id}).",
                                    5,
                                    isRecoverable: true,
                                    innerException: w32);
                            }
                            catch (UnauthorizedAccessException uae)
                            {
                                throw new InstallerException(
                                    InstallerErrorCode.InsufficientPermissions,
                                    "Administrator permission required",
                                    $"Access denied while stopping elevated process {p.ProcessName} (PID {p.Id}).",
                                    5,
                                    isRecoverable: true,
                                    innerException: uae);
                            }

                            using var exitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            exitCts.CancelAfter(TimeSpan.FromSeconds(5));
                            try
                            {
                                await p.WaitForExitAsync(exitCts.Token).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                            {
                                throw new InstallerException(
                                    InstallerErrorCode.ProcessStopFailed,
                                    "Running process did not exit",
                                    $"Process {p.ProcessName} (PID {p.Id}) did not exit within 5 seconds. Close it manually and retry.",
                                    isRecoverable: true);
                            }
                        }

                        _log.Info($"Stopped {p.ProcessName} (PID {p.Id}).");
                    }
                    catch (InstallerException)
                    {
                        throw;
                    }
                    catch (InvalidOperationException)
                    {
                        // Process already exited between enumeration and Kill
                    }
                }
            }
        }
    }

    private bool TrySignalGracefulShutdown(string userSid, ShutdownReason reason)
    {
        if (string.IsNullOrWhiteSpace(userSid)) return false;
        string eventName = ShutdownEventPrefix + userSid;
        try
        {
            using var ev = EventWaitHandle.OpenExisting(eventName);
            ev.Set();
            _log.Info($"Signaled graceful shutdown event '{eventName}' (reason={reason}).");
            return true;
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            return false;
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not signal graceful shutdown event '{eventName}': {ex.Message}");
            return false;
        }
    }
}

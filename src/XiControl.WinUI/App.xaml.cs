using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using XiControl.Contracts;
using XiControl.Diagnostics;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.Services;
using XiControl.SystemIntegration;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI;

public partial class App : Application
{
    private readonly InstanceWake _wake;
    private readonly bool _showOnStartup;
    private readonly bool _inProcElevated;
    private WinUiShell? _shell;
    private IHardwareBackend? _backend;
    private DeviceStateStore? _stateStore;
    private EventWaitHandle? _shutdownEvent;
    private RegisteredWaitHandle? _shutdownWait;

    private static App? _current;
    private static int _shuttingDown;
    private static int _uacDeclinedOnce;

    public App(InstanceWake wake, bool showOnStartup, bool inProcElevated = false)
    {
        _wake = wake;
        _showOnStartup = showOnStartup;
        _inProcElevated = inProcElevated;
        _current = this;
        InitializeComponent();

        UnhandledException += (_, e) =>
        {
            AppLog.Ex("WinUI.UnhandledException", e.Exception);
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var queue = DispatcherQueue.GetForCurrentThread();
        UiDispatcher.Attach(action => queue.TryEnqueue(() => action()));

        UiPreferencesService uiPrefs;
        IHardwareBackend backend;
        try
        {
            uiPrefs = UiPreferencesService.Load();
            if (_inProcElevated)
            {
                AppLog.Write("App: starting in --inproc-elevated diagnostic mode");
                backend = HardwareBackendFactory.CreateInProcess(uiPrefs);
            }
            else
            {
                backend = HardwareBackendFactory.CreateNamedPipe(
                    ensureServerRunning: EnsureMmhpRunningAsync);
            }
        }
        catch (Exception ex)
        {
            AppLog.Ex("Startup", ex);
            WindowInterop.ShowMessageBox(
                Loc.T("err.noiface") + "\n\n" + ex.Message,
                Loc.T("err.title"),
                isError: true);
            Exit();
            return;
        }

        var stateStore = new DeviceStateStore(backend);
        var updateService = UpdateService.CreateForGui(
            () => stateStore.Current.Config.CheckUpdatesEnabled,
            on => _ = backend.ExecuteAsync(new SetCheckUpdatesEnabledCommand(on)),
            uiPrefs);
        var driverCatalog = new OemDriverCatalogService();

        var shell = new WinUiShell();
        _backend = backend;
        _stateStore = stateStore;
        _shell = shell;

        shell.AttachBackend(backend, stateStore, uiPrefs, updateService, driverCatalog);
        _ = backend.StartAsync();

        if (_inProcElevated)
        {
            HardwareBackendFactory.AttachWakeListener(backend, _wake, showNow: _showOnStartup);
        }
        else
        {
            _wake.Listen(() => UiDispatcher.Post(shell.RevealSettings));
            if (_showOnStartup)
                UiDispatcher.Post(shell.RevealSettings);
        }

        shell.ScheduleStartupUpdateCheck();
        AttachShutdownEventListener();
    }

    private void AttachShutdownEventListener()
    {
        try
        {
            string userSid = IpcConstants.GetCurrentUserSidString();
            if (string.IsNullOrWhiteSpace(userSid)) return;
            string eventName = IpcConstants.ShutdownEventPrefix + userSid;
            _shutdownEvent = new EventWaitHandle(false, EventResetMode.ManualReset, eventName);
            _shutdownWait = ThreadPool.RegisterWaitForSingleObject(
                _shutdownEvent,
                (_, timedOut) =>
                {
                    if (!timedOut)
                        UiDispatcher.Post(ShutdownApp);
                },
                null,
                Timeout.InfiniteTimeSpan,
                executeOnlyOnce: true);
        }
        catch (Exception ex)
        {
            AppLog.Ex("ShutdownEvent.Listen", ex);
        }
    }

    private static async Task EnsureMmhpRunningAsync(CancellationToken ct)
    {
        // 1. Try pre-registered per-SID Scheduled Task (0 UAC prompts when installed).
        string userSid = IpcConstants.GetCurrentUserSidString();
        string taskName = IpcConstants.GetScheduledTaskName(userSid);
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/run /tn \"{taskName}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (proc is not null)
            {
                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                waitCts.CancelAfter(TimeSpan.FromSeconds(3));
                await proc.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
                if (proc.ExitCode == 0)
                    return;
                AppLog.Write($"MMHP: schtasks /run '{taskName}' exited with code {proc.ExitCode}; falling back to elevated launch.");
            }
        }
        catch (Exception ex)
        {
            AppLog.Ex("MMHP.SchtasksLaunch", ex);
        }

        if (Volatile.Read(ref _uacDeclinedOnce) != 0)
            return;

        // 2. Fallback: launch sibling MiHardwareService.exe with UAC (handles 1223 decline cleanly).
        string hwExe = Path.Combine(AppContext.BaseDirectory, IpcConstants.HardwareExeName);
        if (!File.Exists(hwExe))
        {
            AppLog.Write($"MMHP: executable not found at '{hwExe}'; staying in degraded UI mode.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = hwExe,
                Arguments = IpcConstants.EphemeralArg,
                UseShellExecute = true,
                Verb = "runas",
            });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            Volatile.Write(ref _uacDeclinedOnce, 1);
            AppLog.Write("MMHP: user declined UAC elevation; continuing in read-only/degraded UI mode.");
        }
        catch (Exception ex)
        {
            AppLog.Ex("MMHP.RunasLaunch", ex);
        }
    }

    public static void ShutdownApp()
    {
        if (_current is null || Interlocked.Exchange(ref _shuttingDown, 1) != 0)
            return;

        // Leave the persistent Scheduled Task Mi Hardware Service running across normal GUI exits
        // so daemon-managed hardware guards stay active. Only dispose our own backend handle cleanly.
        try { _current._shutdownWait?.Unregister(null); } catch { /* ignore */ }
        _current._shutdownWait = null;
        try { _current._shutdownEvent?.Dispose(); } catch { /* ignore */ }
        _current._shutdownEvent = null;

        try { _current._shell?.Dispose(); } catch (Exception ex) { AppLog.Ex("Shutdown.Shell", ex); }
        _current._shell = null;

        try { _current._stateStore?.Dispose(); } catch (Exception ex) { AppLog.Ex("Shutdown.StateStore", ex); }
        _current._stateStore = null;

        try { _current._backend?.Dispose(); } catch (Exception ex) { AppLog.Ex("Shutdown.Backend", ex); }
        _current._backend = null;

        _current.Exit();
    }
}

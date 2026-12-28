using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using XiControl.Contracts;
using XiControl.Diagnostics;
using XiControl.Extensions;
using XiControl.SystemIntegration;

namespace MiManager.Hardware;

/// <summary>
/// Headless, zero-WinUI, zero-network elevated interactive-session daemon (MMHP).
/// Hosts <c>XiControlHost</c> / <c>UnifiedTelemetryHub</c> inside <c>InProcessHardwareBackend</c>
/// and exposes typed, ACL-protected Named Pipe IPC to the unelevated <c>MiManager.exe</c> GUI.
/// </summary>
internal static class Program
{
    private const uint WM_QUIT = 0x0012;
    private const uint WM_APP_POST = 0x8001;

    [STAThread]
    private static int Main(string[] args)
    {
        string userSid = IpcConstants.GetCurrentUserSidString();
        bool ephemeral = args.Contains(IpcConstants.EphemeralArg, StringComparer.OrdinalIgnoreCase);
        string? customPipe = GetArgValue(args, IpcConstants.PipeArg);
        string pipeName = string.IsNullOrWhiteSpace(customPipe)
            ? IpcConstants.GetPipeNameForUser(userSid)
            : customPipe;

        if (ephemeral)
            AppLog.Write("MMHP: running in ephemeral mode (launched via UAC fallback).");

        using var legacyMutex = new Mutex(true, IpcConstants.LegacyHardwareMutex, out bool legacyCreated);
        if (!legacyCreated)
        {
            AppLog.Write("MMHP: another XiControl/MMHP hardware host already holds the legacy mutex; exiting.");
            return 2;
        }

        using var mmhpMutex = new Mutex(true, IpcConstants.HardwareMutexPrefix + userSid, out bool mmhpCreated);
        if (!mmhpCreated)
        {
            AppLog.Write("MMHP: hardware daemon instance already running for this user; exiting.");
            return 0;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) AppLog.Ex("MMHP.UnhandledException", ex);
            else AppLog.Write($"MMHP.UnhandledException: {e.ExceptionObject}");
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Ex("MMHP.UnobservedTaskException", e.Exception);
            e.SetObserved();
        };

        uint mainThreadId = GetCurrentThreadId();
        var postQueue = new ConcurrentQueue<Action>();
        var syncCtx = new Win32PostSynchronizationContext(postQueue, mainThreadId);
        SynchronizationContext.SetSynchronizationContext(syncCtx);
        UiDispatcher.Attach(action =>
        {
            postQueue.Enqueue(action);
            PostThreadMessageW(mainThreadId, WM_APP_POST, 0, 0);
        });

        IHardwareBackend? backend = null;
        IDisposable? pipeServer = null;
        EventWaitHandle? shutdownEvent = null;
        RegisteredWaitHandle? shutdownWait = null;
        int shuttingDown = 0;

        void RequestShutdown(string reason)
        {
            if (Interlocked.Exchange(ref shuttingDown, 1) != 0)
                return;
            AppLog.Write($"MMHP: shutting down ({reason})");
            PostThreadMessageW(mainThreadId, WM_QUIT, 0, 0);
        }

        try
        {
            // Listen for session-scoped graceful shutdown signal (used by MiManager-Setup before force-kill fallback).
            try
            {
                var evSecurity = new System.Security.AccessControl.EventWaitHandleSecurity();
                try
                {
                    var currentSid = System.Security.Principal.WindowsIdentity.GetCurrent().User;
                    if (currentSid is not null)
                        evSecurity.AddAccessRule(new System.Security.AccessControl.EventWaitHandleAccessRule(
                            currentSid,
                            System.Security.AccessControl.EventWaitHandleRights.FullControl,
                            System.Security.AccessControl.AccessControlType.Allow));
                }
                catch { /* best-effort */ }
                evSecurity.AddAccessRule(new System.Security.AccessControl.EventWaitHandleAccessRule(
                    new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null),
                    System.Security.AccessControl.EventWaitHandleRights.FullControl,
                    System.Security.AccessControl.AccessControlType.Allow));
                evSecurity.AddAccessRule(new System.Security.AccessControl.EventWaitHandleAccessRule(
                    new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null),
                    System.Security.AccessControl.EventWaitHandleRights.FullControl,
                    System.Security.AccessControl.AccessControlType.Allow));

                shutdownEvent = EventWaitHandleAcl.Create(
                    initialState: false,
                    EventResetMode.ManualReset,
                    IpcConstants.ShutdownEventPrefix + userSid,
                    out _,
                    evSecurity);
                shutdownWait = ThreadPool.RegisterWaitForSingleObject(
                    shutdownEvent,
                    (_, timedOut) => { if (!timedOut) RequestShutdown("ShutdownSignal"); },
                    null,
                    Timeout.InfiniteTimeSpan,
                    executeOnlyOnce: true);
            }
            catch (Exception ex)
            {
                AppLog.Ex("MMHP.ShutdownEvent", ex);
            }

            var uiPrefs = UiPreferencesService.Load();
            backend = HardwareBackendFactory.CreateInProcess(uiPrefs, deferInitialCaps: true);
            pipeServer = HardwareBackendFactory.StartPipeServer(backend, pipeName, RequestShutdown);
            _ = backend.StartAsync();

            AppLog.Write($"MMHP: started headless daemon on pipe '{pipeName}'");

            // Lightweight Win32 message pump for WM_INPUT, WH_*_LL hooks, SystemEvents, and UiDispatcher posts.
            if (Volatile.Read(ref shuttingDown) == 0)
            {
                int gm;
                while ((gm = GetMessageW(out var msg, 0, 0, 0)) > 0)
                {
                    if (msg.message == WM_APP_POST)
                    {
                        while (postQueue.TryDequeue(out var work))
                        {
                            try { work(); }
                            catch (Exception ex) { AppLog.Ex("MMHP.UiDispatcher", ex); }
                        }
                        continue;
                    }

                    TranslateMessage(ref msg);
                    DispatchMessageW(ref msg);
                }
                if (gm == -1)
                {
                    int err = Marshal.GetLastWin32Error();
                    AppLog.Write($"MMHP: GetMessageW failed with Win32 error {err}");
                    return 1;
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Ex("MMHP.Fatal", ex);
            return 1;
        }
        finally
        {
            try { shutdownWait?.Unregister(null); } catch { /* ignore */ }
            try { shutdownEvent?.Dispose(); } catch { /* ignore */ }
            try { pipeServer?.Dispose(); } catch (Exception ex) { AppLog.Ex("MMHP.DisposePipe", ex); }
            try { backend?.Dispose(); } catch (Exception ex) { AppLog.Ex("MMHP.DisposeBackend", ex); }
            AppLog.Write("MMHP: exited cleanly");
        }

        return 0;
    }

    private static string? GetArgValue(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }

    private sealed class Win32PostSynchronizationContext(ConcurrentQueue<Action> queue, uint threadId) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            queue.Enqueue(() => d(state));
            PostThreadMessageW(threadId, WM_APP_POST, 0, 0);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam;
        public nint lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessageW(ref MSG lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostThreadMessageW(uint idThread, uint msg, nint wParam, nint lParam);
}

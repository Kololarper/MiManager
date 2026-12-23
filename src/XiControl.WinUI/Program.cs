using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using XiControl.Contracts;
using XiControl.Diagnostics;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.SystemIntegration;
using XiControl.WinUI.Helpers;

namespace XiControl.WinUI;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        bool inProcElevated = HasArg(args, IpcConstants.InProcElevatedArg);
        string mutexName = inProcElevated
            ? IpcConstants.LegacyHardwareMutex
            : IpcConstants.GuiMutexPrefix + IpcConstants.GetCurrentUserSidString();

        using var mutex = new Mutex(true, mutexName, out bool created);
        if (!created)
        {
            if (!HasArg(args, ShellContractConstants.AutoStartArg))
                WakeRunning();
            return;
        }

        using var wake = new InstanceWake();
        WatchForCrashes();

        if (!HardwareCompatibility.IsSupported())
        {
            Loc.Current = UiPreferencesService.ReadCachedLanguageOrDefault();
            WindowInterop.ShowMessageBox(
                "Model not supported.\n\nMi Manager requires a Xiaomi or Redmi laptop with the Bitland MiCommonInterface WMI interface (root/wmi).",
                "Mi Manager",
                isError: true);
            return;
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            bool showNow = HasArg(args, ShellContractConstants.ShowArg);
            _ = new App(wake, showNow, inProcElevated);
        });
    }

    private static bool HasArg(string[] args, string arg)
        => args.Contains(arg, StringComparer.OrdinalIgnoreCase);

    private static void WakeRunning()
    {
        if (InstanceWake.Signal()) return;
        Loc.Current = UiPreferencesService.ReadCachedLanguageOrDefault();
        WindowInterop.ShowMessageBox(Loc.T("err.running.elsewhere"), "Mi Manager", isError: false);
    }

    private static void WatchForCrashes()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) AppLog.Ex("UnhandledException", ex);
            else AppLog.Write($"UnhandledException: {e.ExceptionObject}");
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Ex("UnobservedTaskException", e.Exception);
            e.SetObserved();
        };
    }
}

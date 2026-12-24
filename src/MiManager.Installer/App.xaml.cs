using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using MiManager.Installer.Core;

namespace MiManager.Installer;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        string[] args = e.Args;

        // 1. Elevated worker mode: streams real logs/progress/result over named pipe
        if (HasArg(args, "--worker"))
        {
            string? pipe = GetArgValue(args, "--pipe");
            string? reqPath = GetArgValue(args, "--request");
            int code = 1;
            if (!string.IsNullOrWhiteSpace(pipe) && !string.IsNullOrWhiteSpace(reqPath))
                code = await ElevatedWorker.ExecuteServerAsync(pipe, reqPath);
            Shutdown(code);
            return;
        }

        // 2. If invoked for uninstall from inside the installed folder, re-spawn from %TEMP% so the install folder can be deleted cleanly
        bool isUninstall = HasArg(args, "--uninstall");
        bool isQuiet = HasArg(args, "--quiet");
        bool removeConfig = HasArg(args, "--remove-config");
        string? deleteSelfPath = GetArgValue(args, "--delete-self");

        if (isUninstall && string.IsNullOrWhiteSpace(deleteSelfPath))
        {
            string? self = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(self))
            {
                string selfDir = Path.GetDirectoryName(self) ?? "";
                if (File.Exists(Path.Combine(selfDir, InstallOrchestrator.StateFileName)) ||
                    File.Exists(Path.Combine(selfDir, "MiManager.exe")))
                {
                    if (RespawnFromTempForUninstall(self, isQuiet, removeConfig))
                    {
                        Shutdown(0);
                        return;
                    }
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(deleteSelfPath))
        {
            TryCleanupOriginalSetupDirectoryAfterDelay(deleteSelfPath);
        }

        // 3. Headless quiet uninstall (for Apps & Features QuietUninstallString)
        if (isUninstall && isQuiet)
        {
            var logger = new InstallerLogger();
            var orch = InstallOrchestrator.CreateDefault(typeof(App).Assembly, logger);
            var result = await orch.UninstallAsync(new UninstallOptions
            {
                RemoveUserConfiguration = removeConfig,
                DeferSelfDeletion = false,
                User = UserSessionContext.FromCurrentUser()
            });
            Shutdown(result.Success ? 0 : (result.ExitCode ?? 1));
            return;
        }

        // 3b. Single-instance guard for interactive GUI and --update mode
        _singleInstanceMutex = new Mutex(true, @"Local\MiManagerSetupSingleInstance", out bool created);
        if (!created)
        {
            MessageBox.Show(
                "Mi Manager Setup is already open.",
                "Mi Manager Setup",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        // 4. Compact in-place update splash mode: MiManager-Setup.exe --update --target "<dir>"
        if (HasArg(args, "--update"))
        {
            string? targetDir = GetArgValue(args, "--target");
            if (string.IsNullOrWhiteSpace(targetDir))
                targetDir = PathValidator.DefaultInstallDirectory;

            FluentTheme.ApplyCurrentTheme(this);
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            var splash = new UpdateSplashWindow(targetDir, cleanInstall: HasArg(args, "--clean-install"));
            MainWindow = splash;
            splash.Show();
            return;
        }

        FluentTheme.ApplyCurrentTheme(this);
        ShutdownMode = ShutdownMode.OnMainWindowClose;

        var win = new MainWindow(promptUninstallOnLoad: isUninstall);
        MainWindow = win;
        win.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }

    private static bool RespawnFromTempForUninstall(string selfPath, bool quiet, bool removeConfig)
    {
        try
        {
            string tempCopy = Path.Combine(Path.GetTempPath(), $"MiManager-Uninstall-{Guid.NewGuid():N}.exe");
            File.Copy(selfPath, tempCopy, overwrite: true);

            var extraArgs = new List<string>
            {
                "--uninstall",
                $"--delete-self \"{selfPath}\""
            };
            if (quiet) extraArgs.Add("--quiet");
            if (removeConfig) extraArgs.Add("--remove-config");

            Process.Start(new ProcessStartInfo
            {
                FileName = tempCopy,
                Arguments = string.Join(" ", extraArgs),
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void TryCleanupOriginalSetupDirectoryAfterDelay(string origSetupPath)
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(1200);
            for (int i = 0; i < 6; i++)
            {
                try
                {
                    if (File.Exists(origSetupPath))
                        File.Delete(origSetupPath);
                    break;
                }
                catch
                {
                    await Task.Delay(500);
                }
            }
        });
    }

    private static bool HasArg(string[] args, string flag) =>
        args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

    private static string? GetArgValue(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }
}

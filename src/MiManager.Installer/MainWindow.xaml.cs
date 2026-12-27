using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using MiManager.Installer.Core;

namespace MiManager.Installer;

public partial class MainWindow : Window
{
    private readonly InstallerLogger _logger = new();
    private readonly InstallOrchestrator _orchestrator;
    private readonly UserSessionContext _user = UserSessionContext.FromCurrentUser();
    private readonly bool _promptUninstallOnLoad;

    private DetectedInstallation _detected = new() { Status = InstallStatus.NotInstalled };
    private CancellationTokenSource? _opCts;
    private bool _isBusy;
    private bool _detailsExpanded;
    private Func<Task>? _lastRetryAction;
    private string? _lastInstalledDir;

    public MainWindow(bool promptUninstallOnLoad = false)
    {
        _promptUninstallOnLoad = promptUninstallOnLoad;
        InitializeComponent();

        _orchestrator = InstallOrchestrator.CreateDefault(typeof(MainWindow).Assembly, _logger);
        _logger.LogAdded += OnLogAdded;

        SourceInitialized += (_, _) => DwmHelper.ApplyWindows11Frame(this, FluentTheme.IsDarkTheme);
        Loaded += OnWindowLoaded;
        Closing += OnWindowClosing;
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var manifest = new EmbeddedPayloadSource(typeof(MainWindow).Assembly, _logger).LoadManifest();
            SubtitleText.Text = $"Xiaomi & Redmi Laptop Control • Version {manifest.AppVersion}";
        }
        catch (Exception ex)
        {
            _logger.Warn($"Manifest read warning: {ex.Message}");
        }

        _logger.Info($"Mi Manager Setup started (elevated={PathValidator.IsCurrentProcessElevated()}, user={_user.UserName}).");
        RefreshDetectionState();

        if (_promptUninstallOnLoad && _detected.Status != InstallStatus.NotInstalled)
        {
            Dispatcher.BeginInvoke(new Action(async () => await ExecuteUninstallFlowAsync()));
        }
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isBusy)
        {
            var dlg = new ConfirmDialog(
                "Operation in progress",
                "An installation task is still running. Do you want to cancel it and exit?",
                "Cancel & Exit",
                isDanger: true) { Owner = this };

            if (dlg.ShowDialog() != true)
            {
                e.Cancel = true;
                return;
            }
            _opCts?.Cancel();
        }
    }

    private void RefreshDetectionState()
    {
        _detected = _orchestrator.DetectInstallation(null, _user);
        bool isInstalledOrDamaged = _detected.Status != InstallStatus.NotInstalled;

        if (!isInstalledOrDamaged)
        {
            if (string.IsNullOrWhiteSpace(InstallPathBox.Text))
                InstallPathBox.Text = PathValidator.DefaultInstallDirectory;

            InstallBtn.Content = "Install";
            StatusBadge.Background = (Brush)Application.Current.Resources["BadgeNeutralBgBrush"];
            StatusBadgeText.Foreground = (Brush)Application.Current.Resources["TextSecondaryBrush"];
            StatusBadgeText.Text = "Not installed";
            LocationHintText.Text = "Optional — defaults to Program Files";
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(_detected.InstallDirectory))
                InstallPathBox.Text = _detected.InstallDirectory;

            if (_detected.Status == InstallStatus.Installed)
            {
                InstallBtn.Content = "Update / Reinstall";
                StatusBadge.Background = (Brush)Application.Current.Resources["BadgeSuccessBgBrush"];
                StatusBadgeText.Foreground = (Brush)Application.Current.Resources["BadgeSuccessFgBrush"];
                StatusBadgeText.Text = string.IsNullOrWhiteSpace(_detected.Version)
                    ? "Installed"
                    : $"Installed • v{_detected.Version}";
                LocationHintText.Text = $"Currently installed ({_detected.Scope})";
            }
            else
            {
                InstallBtn.Content = "Reinstall";
                StatusBadge.Background = (Brush)Application.Current.Resources["BadgeWarningBgBrush"];
                StatusBadgeText.Foreground = (Brush)Application.Current.Resources["BadgeWarningFgBrush"];
                StatusBadgeText.Text = "Needs repair";
                LocationHintText.Text = "Existing installation appears incomplete";
            }
        }

        UpdateButtonStates();
    }

    private void UpdateButtonStates()
    {
        bool installed = _detected.Status != InstallStatus.NotInstalled;
        InstallBtn.IsEnabled = !_isBusy;
        RepairBtn.IsEnabled = !_isBusy && installed;
        FactoryResetBtn.IsEnabled = !_isBusy && installed;
        UninstallBtn.IsEnabled = !_isBusy && installed;
        InstallPathBox.IsEnabled = !_isBusy;
        BrowseBtn.IsEnabled = !_isBusy;
        CancelOpBtn.IsEnabled = _isBusy;
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Mi Manager installation folder",
            InitialDirectory = Directory.Exists(InstallPathBox.Text)
                ? InstallPathBox.Text
                : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            string selected = dialog.FolderName.TrimEnd('\\');
            // Append \Mi Manager automatically if user picks a root container like C:\Program Files
            if (!string.Equals(Path.GetFileName(selected), "Mi Manager", StringComparison.OrdinalIgnoreCase) &&
                !File.Exists(Path.Combine(selected, "MiManager.exe")) &&
                Directory.Exists(selected) &&
                Directory.EnumerateFileSystemEntries(selected).Any())
            {
                selected = Path.Combine(selected, "Mi Manager");
            }
            InstallPathBox.Text = selected;
        }
    }

    private async void OnInstallClick(object sender, RoutedEventArgs e)
    {
        await ExecuteInstallFlowAsync();
    }

    private async void OnRepairClick(object sender, RoutedEventArgs e)
    {
        await ExecuteRepairFlowAsync();
    }

    private async void OnFactoryResetClick(object sender, RoutedEventArgs e)
    {
        await ExecuteFactoryResetFlowAsync();
    }

    private async void OnUninstallClick(object sender, RoutedEventArgs e)
    {
        await ExecuteUninstallFlowAsync();
    }

    private async Task ExecuteInstallFlowAsync()
    {
        string targetDir = InstallPathBox.Text.Trim();
        var env = new PathValidator();
        try
        {
            targetDir = env.NormalizeAndValidateInstallPath(targetDir);
            InstallPathBox.Text = targetDir;
        }
        catch (InstallerException ix)
        {
            ShowResultBanner(InstallerResult.FromException(ix), null);
            return;
        }

        AlreadyInstalledMode alreadyMode = AlreadyInstalledMode.InPlaceUpdate;
        if (_detected.Status != InstallStatus.NotInstalled &&
            !string.IsNullOrWhiteSpace(_detected.InstallDirectory))
        {
            bool sameDir = string.Equals(
                Path.GetFullPath(_detected.InstallDirectory).TrimEnd('\\'),
                targetDir.TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase);

            if (sameDir)
            {
                var confirm = new ConfirmDialog(
                    "Mi Manager is already installed",
                    $"Mi Manager ({_detected.Version ?? "current"}) is already installed at:\n{_detected.InstallDirectory}\n\nReinstalling here will update all application files and preserve your user configuration.",
                    "Update / Reinstall") { Owner = this };

                if (confirm.ShowDialog() != true) return;
                alreadyMode = AlreadyInstalledMode.InPlaceUpdate;
            }
            else
            {
                var confirm = new ConfirmDialog(
                    "Mi Manager is already installed",
                    $"Mi Manager is already installed at:\n{_detected.InstallDirectory}\n\nTo avoid duplicate installations, moving to '{targetDir}' will remove the previous copy while preserving your user configuration.",
                    "Move to new location") { Owner = this };

                if (confirm.ShowDialog() != true) return;
                alreadyMode = AlreadyInstalledMode.MigrateToTarget;
            }
        }

        bool cleanUserConfig = false;
        var compat = _orchestrator.CheckConfigCompatibility(targetDir, _user);
        if (compat.RequiresCleanInstall)
        {
            _logger.Warn($"Incompatible configuration detected: {compat.Reason}");
            var cleanConfirm = new ConfirmDialog(
                "Incompatible configuration detected",
                $"{compat.Reason}\n\nTo prevent crashes or broken behavior, Mi Manager Setup needs to perform a clean configuration install.\n\nYour existing config files will be backed up first (system recovery data stays protected), and fresh default settings will be created on next launch.\n\nAccept clean install to continue, or Cancel to keep everything as it is.",
                "Clean Install",
                isDanger: true) { Owner = this };

            if (cleanConfirm.ShowDialog() != true)
            {
                _logger.Info("User cancelled installation after incompatible configuration warning.");
                return;
            }
            cleanUserConfig = true;
        }

        _lastRetryAction = ExecuteInstallFlowAsync;

        await RunOperationAsync(async (progress, ct) =>
        {
            bool needsElevation = _orchestrator.NeedsElevation(
                InstallerOperation.Install, targetDir, _user, PathValidator.IsCurrentProcessElevated());

            if (needsElevation)
            {
                return await ElevatedWorker.RunElevatedAsync(new WorkerRequest
                {
                    Operation = InstallerOperation.Install,
                    TargetDirectory = targetDir,
                    AlreadyInstalledMode = alreadyMode,
                    CleanUserConfig = cleanUserConfig,
                    SetupExecutablePath = Environment.ProcessPath,
                    User = _user
                }, _logger, progress, ct);
            }

            return await _orchestrator.InstallAsync(new InstallOptions
            {
                TargetDirectory = targetDir,
                AlreadyInstalledMode = alreadyMode,
                CleanUserConfig = cleanUserConfig,
                SetupExecutablePath = Environment.ProcessPath,
                User = _user
            }, progress, ct);
        }, allowLaunchOnSuccess: true);
    }

    private async Task ExecuteRepairFlowAsync()
    {
        string? targetDir = _detected.InstallDirectory ?? InstallPathBox.Text.Trim();
        _lastRetryAction = ExecuteRepairFlowAsync;

        await RunOperationAsync(async (progress, ct) =>
        {
            bool needsElevation = _orchestrator.NeedsElevation(
                InstallerOperation.Repair, targetDir, _user, PathValidator.IsCurrentProcessElevated());

            if (needsElevation)
            {
                return await ElevatedWorker.RunElevatedAsync(new WorkerRequest
                {
                    Operation = InstallerOperation.Repair,
                    TargetDirectory = targetDir,
                    SetupExecutablePath = Environment.ProcessPath,
                    User = _user
                }, _logger, progress, ct);
            }

            return await _orchestrator.RepairAsync(new RepairOptions
            {
                TargetDirectory = targetDir,
                SetupExecutablePath = Environment.ProcessPath,
                User = _user
            }, progress, ct);
        }, allowLaunchOnSuccess: true);
    }

    private async Task ExecuteFactoryResetFlowAsync()
    {
        var confirm = new ConfirmDialog(
            "Reset user configuration?",
            $"This resets Mi Manager's user settings by removing:\n• {_user.MiManagerDataDir}\\config.json\n• {_user.MiManagerDataDir}\\extensions.json\n\nMi Manager will recreate fresh default settings on its next launch.\n\nInstalled application files, shortcuts, dependencies, and logs will be preserved.",
            "Factory Reset",
            isDanger: false) { Owner = this };

        if (confirm.ShowDialog() != true) return;

        string? installDir = _detected.InstallDirectory;
        _lastRetryAction = ExecuteFactoryResetFlowAsync;

        await RunOperationAsync(async (progress, ct) =>
        {
            bool needsElevation = _orchestrator.NeedsElevation(
                InstallerOperation.FactoryReset, installDir, _user, PathValidator.IsCurrentProcessElevated());

            if (needsElevation)
            {
                return await ElevatedWorker.RunElevatedAsync(new WorkerRequest
                {
                    Operation = InstallerOperation.FactoryReset,
                    TargetDirectory = installDir,
                    User = _user
                }, _logger, progress, ct);
            }

            return await _orchestrator.FactoryResetAsync(new FactoryResetOptions
            {
                InstallDirectory = installDir,
                User = _user
            }, progress, ct);
        }, allowLaunchOnSuccess: true);
    }

    private async Task ExecuteUninstallFlowAsync()
    {
        string installDir = _detected.InstallDirectory ?? InstallPathBox.Text.Trim();
        var confirm = new ConfirmDialog(
            "Uninstall Mi Manager",
            $"This will remove Mi Manager from:\n{installDir}\n\nShortcuts and Windows registrations will be removed. Shared runtimes such as .NET 8 will be preserved.",
            "Uninstall",
            isDanger: true,
            checkBoxLabel: $"Also remove my user configuration ({_user.MiManagerDataDir})",
            checkBoxDefault: false) { Owner = this };

        if (confirm.ShowDialog() != true) return;

        bool removeConfig = confirm.IsChecked;
        string selfDir = Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? "";
        bool deferSelf = string.Equals(
            selfDir.TrimEnd('\\'),
            installDir.TrimEnd('\\'),
            StringComparison.OrdinalIgnoreCase);

        _lastRetryAction = ExecuteUninstallFlowAsync;

        await RunOperationAsync(async (progress, ct) =>
        {
            bool needsElevation = _orchestrator.NeedsElevation(
                InstallerOperation.Uninstall, installDir, _user, PathValidator.IsCurrentProcessElevated());

            if (needsElevation)
            {
                return await ElevatedWorker.RunElevatedAsync(new WorkerRequest
                {
                    Operation = InstallerOperation.Uninstall,
                    TargetDirectory = installDir,
                    RemoveUserConfiguration = removeConfig,
                    DeferSelfDeletion = deferSelf,
                    User = _user
                }, _logger, progress, ct);
            }

            return await _orchestrator.UninstallAsync(new UninstallOptions
            {
                InstallDirectory = installDir,
                RemoveUserConfiguration = removeConfig,
                DeferSelfDeletion = deferSelf,
                User = _user
            }, progress, ct);
        }, allowLaunchOnSuccess: false);
    }

    private async Task RunOperationAsync(
        Func<IProgress<InstallerProgress>, CancellationToken, Task<InstallerResult>> action,
        bool allowLaunchOnSuccess)
    {
        _isBusy = true;
        _opCts?.Dispose();
        _opCts = new CancellationTokenSource();

        ResultBanner.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        StageText.Text = "Preparing...";
        StageDetailText.Text = "";
        OperationProgress.IsIndeterminate = true;
        OperationProgress.Value = 0;
        UpdateButtonStates();

        var progress = new Progress<InstallerProgress>(p =>
        {
            StageText.Text = p.Stage;
            StageDetailText.Text = p.Detail;
            if (p.Percent < 0)
            {
                OperationProgress.IsIndeterminate = true;
            }
            else
            {
                OperationProgress.IsIndeterminate = false;
                OperationProgress.Value = Math.Clamp(p.Percent, 0, 100);
            }
        });

        InstallerResult result;
        try
        {
            result = await action(progress, _opCts.Token);
        }
        catch (Exception ex)
        {
            _logger.Error("Unhandled installer exception.", ex);
            result = InstallerResult.FromException(ex);
        }
        finally
        {
            _isBusy = false;
            ProgressPanel.Visibility = Visibility.Collapsed;
            RefreshDetectionState();
        }

        ShowResultBanner(result, allowLaunchOnSuccess ? result.InstalledPath : null);
    }

    private void ShowResultBanner(InstallerResult result, string? launchDir)
    {
        ResultBanner.Visibility = Visibility.Visible;
        _lastInstalledDir = launchDir;

        if (result.Success && result.RebootRequired)
        {
            ResultBanner.Background = (Brush)Application.Current.Resources["InfoWarningBgBrush"];
            ResultBanner.BorderBrush = (Brush)Application.Current.Resources["InfoWarningBorderBrush"];
        }
        else if (result.Success && result.Warnings.Count > 0)
        {
            ResultBanner.Background = (Brush)Application.Current.Resources["InfoWarningBgBrush"];
            ResultBanner.BorderBrush = (Brush)Application.Current.Resources["InfoWarningBorderBrush"];
        }
        else if (result.Success)
        {
            ResultBanner.Background = (Brush)Application.Current.Resources["InfoSuccessBgBrush"];
            ResultBanner.BorderBrush = (Brush)Application.Current.Resources["InfoSuccessBorderBrush"];
        }
        else
        {
            ResultBanner.Background = (Brush)Application.Current.Resources["InfoErrorBgBrush"];
            ResultBanner.BorderBrush = (Brush)Application.Current.Resources["InfoErrorBorderBrush"];
        }

        ResultTitleText.Text = result.Title;
        string body = result.Message;
        if (result.Warnings.Count > 0)
            body += "\n\nNote: " + string.Join("\n", result.Warnings);
        if (!result.Success && result.ExitCode is int code)
            body += $" (Exit code: {code})";
        ResultMessageText.Text = body;

        bool showLaunch = result.Success && !string.IsNullOrWhiteSpace(launchDir) &&
                          File.Exists(Path.Combine(launchDir, "MiManager.exe"));
        bool showRetry = !result.Success && result.IsRecoverable && _lastRetryAction is not null;

        LaunchAppBtn.Visibility = showLaunch ? Visibility.Visible : Visibility.Collapsed;
        RetryBtn.Visibility = showRetry ? Visibility.Visible : Visibility.Collapsed;
        ResultActionsPanel.Visibility = (showLaunch || showRetry) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnCancelOpClick(object sender, RoutedEventArgs e)
    {
        _logger.Warn("Cancellation requested by user...");
        CancelOpBtn.IsEnabled = false;
        _opCts?.Cancel();
    }

    private async void OnRetryClick(object sender, RoutedEventArgs e)
    {
        if (_lastRetryAction is not null)
            await _lastRetryAction();
    }

    private void OnLaunchAppClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastInstalledDir)) return;
        string exe = Path.Combine(_lastInstalledDir, "MiManager.exe");
        if (!File.Exists(exe)) return;

        try
        {
            // Executed from the unelevated installer UI via ShellExecute so MiManager's own UAC manifest
            // handles elevation cleanly if needed, and in 0.3.x the GUI starts unelevated by design.
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = "--show",
                WorkingDirectory = _lastInstalledDir,
                UseShellExecute = true
            });
            _logger.Info($"Launched '{exe} --show' from installer.");
        }
        catch (Exception ex)
        {
            _logger.Error("Failed to launch Mi Manager.", ex);
            ShowResultBanner(new InstallerResult
            {
                Success = false,
                ErrorCode = InstallerErrorCode.UnexpectedError,
                Title = "Could not launch Mi Manager",
                Message = ex.Message,
                IsRecoverable = false
            }, null);
        }
    }

    private void OnToggleDetailsClick(object sender, RoutedEventArgs e)
    {
        _detailsExpanded = !_detailsExpanded;
        DiagnosticPanel.Visibility = _detailsExpanded ? Visibility.Visible : Visibility.Collapsed;
        CopyLogBtn.Visibility = _detailsExpanded ? Visibility.Visible : Visibility.Collapsed;
        SaveLogBtn.Visibility = _detailsExpanded ? Visibility.Visible : Visibility.Collapsed;
        DetailsToggleBtn.Content = _detailsExpanded ? "▾ Hide details" : "▸ View details";

        if (_detailsExpanded)
            LogTextBox.ScrollToEnd();
    }

    private void OnCopyLogClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_logger.GetFullText());
            _logger.Info("Copied diagnostic log to clipboard.");
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not copy log: {ex.Message}");
        }
    }

    private void OnSaveLogClick(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Save Mi Manager Setup Diagnostic Log",
            Filter = "Log files (*.log;*.txt)|*.log;*.txt|All files (*.*)|*.*",
            FileName = $"MiManager-Setup-{DateTime.Now:yyyyMMdd-HHmmss}.log"
        };
        if (dlg.ShowDialog(this) == true)
        {
            try
            {
                _logger.SaveToFile(dlg.FileName);
                _logger.Info($"Saved diagnostic log to '{dlg.FileName}'.");
            }
            catch (Exception ex)
            {
                _logger.Error("Failed to save diagnostic log.", ex);
            }
        }
    }

    private void OnLogAdded(InstallerLogEntry entry)
    {
        void Append()
        {
            LogTextBox.AppendText(entry.FormatLine() + Environment.NewLine);
            if (_detailsExpanded)
                LogTextBox.ScrollToEnd();
        }

        if (Dispatcher.CheckAccess())
            Append();
        else
            Dispatcher.BeginInvoke(Append);
    }
}

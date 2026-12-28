using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using MiManager.Installer.Core;

namespace MiManager.Installer;

public partial class MainWindow : Window
{
    private enum CardView
    {
        Idle,
        Progress,
        Success,
        Error
    }

    private readonly InstallerLogger _logger = new();
    private readonly InstallOrchestrator _orchestrator;
    private readonly UserSessionContext _user = UserSessionContext.FromCurrentUser();
    private readonly bool _promptUninstallOnLoad;

    private DetectedInstallation _detected = new() { Status = InstallStatus.NotInstalled };
    private string? _manifestVersion;
    private CancellationTokenSource? _opCts;
    private Task? _activeOperationTask;
    private bool _isBusy;
    private bool _isReverting;
    private bool _allowImmediateClose;
    private bool _detailsExpanded;
    private bool _locationExpanded;
    private Func<Task>? _lastRetryAction;
    private string? _lastInstalledDir;
    private bool _successCanOpenApp;

    public MainWindow(bool promptUninstallOnLoad = false)
    {
        _promptUninstallOnLoad = promptUninstallOnLoad;
        InitializeComponent();

        _orchestrator = InstallOrchestrator.CreateDefault(typeof(MainWindow).Assembly, _logger);
        _logger.LogAdded += OnLogAdded;

        Loaded += OnWindowLoaded;
        Closing += OnWindowClosing;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var manifest = new EmbeddedPayloadSource(typeof(MainWindow).Assembly, _logger).LoadManifest();
            _manifestVersion = CleanVersion(manifest.AppVersion);
        }
        catch (Exception ex)
        {
            _logger.Warn($"Manifest read warning: {ex.Message}");
        }

        _logger.Info($"Mi Manager Setup started (elevated={PathValidator.IsCurrentProcessElevated()}, user={_user.UserName}).");
        RefreshDetectionState();
        SetView(CardView.Idle);

        if (_promptUninstallOnLoad && _detected.Status != InstallStatus.NotInstalled)
        {
            Dispatcher.BeginInvoke(new Action(async () => await ExecuteUninstallFlowAsync()));
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnCardMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        if (e.OriginalSource is DependencyObject src && IsInteractiveAncestor(src))
            return;
        DragMove();
    }

    private static bool IsInteractiveAncestor(DependencyObject src)
    {
        DependencyObject? cur = src;
        while (cur is not null)
        {
            if (cur is Button || cur is TextBox || cur is CheckBox)
                return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void OnInfoClick(object sender, RoutedEventArgs e)
    {
        var dlg = new CreditsDialog(_manifestVersion) { Owner = this };
        dlg.ShowDialog();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowImmediateClose) return;

        if (_isReverting)
        {
            // Wait for active rollback to complete so we never leave half-written files behind.
            e.Cancel = true;
            return;
        }

        if (_isBusy)
        {
            e.Cancel = true;
            Dispatcher.BeginInvoke(new Action(async () => await ConfirmCancelAndRevertAsync(closeAfter: true)));
        }
    }

    private async Task ConfirmCancelAndRevertAsync(bool closeAfter)
    {
        if (!_isBusy || _isReverting) return;

        var dlg = new ConfirmDialog(
            "Cancel setup?",
            "An installation task is still running. Are you sure you want to stop it?\n\nSetup will revert all changes made so far before exiting.",
            "Cancel & Revert",
            isDanger: true) { Owner = this };

        if (dlg.ShowDialog() != true) return;
        if (!_isBusy || _isReverting) return;

        _isReverting = true;
        CancelOpBtn.IsEnabled = false;
        CloseBtn.IsEnabled = false;
        StageText.Text = "Reverting changes…";
        StageDetailText.Text = "Restoring previous state before closing…";
        OperationProgress.IsIndeterminate = true;
        _logger.Warn("Cancellation confirmed by user; reverting changes...");
        _opCts?.Cancel();

        if (_activeOperationTask is { } active)
        {
            try { await active; } catch { /* handled inside RunOperationAsync */ }
        }

        _isReverting = false;
        CloseBtn.IsEnabled = true;

        if (closeAfter)
        {
            _allowImmediateClose = true;
            Close();
        }
    }

    private void SetView(CardView view)
    {
        IdlePanel.Visibility = view == CardView.Idle ? Visibility.Visible : Visibility.Collapsed;
        ProgressPanel.Visibility = view == CardView.Progress ? Visibility.Visible : Visibility.Collapsed;
        SuccessPanel.Visibility = view == CardView.Success ? Visibility.Visible : Visibility.Collapsed;
        ErrorPanel.Visibility = view == CardView.Error ? Visibility.Visible : Visibility.Collapsed;

        LocationPanel.Visibility = (view == CardView.Idle && _locationExpanded) ? Visibility.Visible : Visibility.Collapsed;

        if (view == CardView.Idle)
        {
            _detailsExpanded = false;
            UpdateDetailsVisibility();
        }
        else if (view == CardView.Success && SuccessDetailsBtn.Visibility != Visibility.Visible)
        {
            _detailsExpanded = false;
            UpdateDetailsVisibility();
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

            PrimaryActionBtn.Content = "Install";
            PrimaryActionBtn.MinWidth = 156;
            ResetBtn.Visibility = Visibility.Collapsed;
            UninstallLinkBtn.Visibility = Visibility.Collapsed;
            IdleLinksDot.Visibility = Visibility.Collapsed;

            StatusText.Foreground = (Brush)Application.Current.Resources["TextSecondaryBrush"];
            StatusText.Text = string.IsNullOrWhiteSpace(_manifestVersion) ? "" : $"v{_manifestVersion}";
            LocationHintText.Text = "Install location (defaults to Program Files)";
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(_detected.InstallDirectory))
                InstallPathBox.Text = _detected.InstallDirectory;

            ResetBtn.Visibility = Visibility.Visible;
            UninstallLinkBtn.Visibility = Visibility.Visible;
            IdleLinksDot.Visibility = Visibility.Visible;
            PrimaryActionBtn.MinWidth = 120;

            if (_detected.Status == InstallStatus.Installed)
            {
                string? installedVer = CleanVersion(_detected.Version);
                bool hasNewerBundle = IsBundledVersionNewer(_manifestVersion, installedVer);
                PrimaryActionBtn.Content = hasNewerBundle ? "Update" : "Reinstall";
                StatusText.Foreground = (Brush)Application.Current.Resources["TextSecondaryBrush"];
                StatusText.Text = string.IsNullOrWhiteSpace(installedVer)
                    ? "Installed"
                    : hasNewerBundle && !string.IsNullOrWhiteSpace(_manifestVersion)
                        ? $"v{installedVer} → v{_manifestVersion}"
                        : $"v{installedVer} installed";
                LocationHintText.Text = $"Currently installed ({_detected.Scope})";
            }
            else
            {
                PrimaryActionBtn.Content = "Repair";
                StatusText.Foreground = (Brush)Application.Current.Resources["WarningTextBrush"];
                StatusText.Text = "Needs repair";
                LocationHintText.Text = "Existing installation appears incomplete";
            }
        }

        UpdateCustomPathHint();
        UpdateInteractiveState();
    }

    private static string? CleanVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return raw.Split('+')[0].Trim();
    }

    private static bool IsBundledVersionNewer(string? bundled, string? installed)
    {
        if (string.IsNullOrWhiteSpace(bundled) || string.IsNullOrWhiteSpace(installed))
            return true;
        if (ConfigCompatibilityInspector.TryParseVersion(bundled, out var bv) &&
            ConfigCompatibilityInspector.TryParseVersion(installed, out var iv))
        {
            return bv > iv;
        }
        return !string.Equals(bundled.Trim(), installed.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateCustomPathHint()
    {
        string current = InstallPathBox.Text.Trim().TrimEnd('\\');
        string baseline = (_detected.Status != InstallStatus.NotInstalled && !string.IsNullOrWhiteSpace(_detected.InstallDirectory))
            ? _detected.InstallDirectory.TrimEnd('\\')
            : PathValidator.DefaultInstallDirectory.TrimEnd('\\');

        bool isCustom = !string.IsNullOrWhiteSpace(current) &&
                        !string.Equals(current, baseline, StringComparison.OrdinalIgnoreCase);

        if (isCustom)
        {
            CustomPathHint.Text = current;
            CustomPathHint.ToolTip = current;
            CustomPathHint.Visibility = Visibility.Visible;
        }
        else
        {
            CustomPathHint.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateInteractiveState()
    {
        PrimaryActionBtn.IsEnabled = !_isBusy;
        ResetBtn.IsEnabled = !_isBusy && _detected.Status != InstallStatus.NotInstalled;
        UninstallLinkBtn.IsEnabled = !_isBusy && _detected.Status != InstallStatus.NotInstalled;
        LocationToggleBtn.IsEnabled = !_isBusy;
        InstallPathBox.IsEnabled = !_isBusy;
        BrowseBtn.IsEnabled = !_isBusy;
        CancelOpBtn.IsEnabled = _isBusy && !_isReverting;
    }

    private void OnInstallPathChanged(object sender, TextChangedEventArgs e)
    {
        if (CustomPathHint is not null)
            UpdateCustomPathHint();
    }

    private void OnToggleLocationClick(object sender, RoutedEventArgs e)
    {
        _locationExpanded = !_locationExpanded;
        LocationPanel.Visibility = _locationExpanded ? Visibility.Visible : Visibility.Collapsed;
        LocationToggleBtn.Content = _locationExpanded ? "Hide location" : "Change location";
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

    private async void OnPrimaryActionClick(object sender, RoutedEventArgs e)
    {
        await ExecuteInstallFlowAsync();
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
            ShowErrorView(InstallerResult.FromException(ix));
            return;
        }

        AlreadyInstalledMode alreadyMode = AlreadyInstalledMode.InPlaceUpdate;
        string progressVerb = "Installing…";
        string successTitle = "Successfully installed";

        if (_detected.Status != InstallStatus.NotInstalled &&
            !string.IsNullOrWhiteSpace(_detected.InstallDirectory))
        {
            bool sameDir = string.Equals(
                Path.GetFullPath(_detected.InstallDirectory).TrimEnd('\\'),
                targetDir.TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase);

            if (sameDir)
            {
                alreadyMode = AlreadyInstalledMode.InPlaceUpdate;
                if (_detected.Status == InstallStatus.Damaged)
                {
                    progressVerb = "Repairing…";
                    successTitle = "Repair complete";
                }
                else if (IsBundledVersionNewer(_manifestVersion, _detected.Version))
                {
                    progressVerb = "Updating…";
                    successTitle = string.IsNullOrWhiteSpace(_manifestVersion)
                        ? "Successfully updated"
                        : $"Updated to v{_manifestVersion}";
                }
                else
                {
                    progressVerb = "Reinstalling…";
                    successTitle = "Reinstall complete";
                }
            }
            else
            {
                var confirm = new ConfirmDialog(
                    "Move installation?",
                    $"Mi Manager is currently installed at:\n{_detected.InstallDirectory}\n\nMoving to '{targetDir}' removes the old copy after the new one finishes installing. Your settings are preserved.",
                    "Move here") { Owner = this };

                if (confirm.ShowDialog() != true) return;
                alreadyMode = AlreadyInstalledMode.MigrateToTarget;
                progressVerb = "Moving installation…";
                successTitle = "Moved & updated";
            }
        }

        bool cleanUserConfig = false;
        var compat = _orchestrator.CheckConfigCompatibility(targetDir, _user);
        if (compat.RequiresCleanInstall)
        {
            _logger.Warn($"Incompatible configuration detected: {compat.Reason}");
            var cleanConfirm = new ConfirmDialog(
                "Incompatible configuration detected",
                $"{compat.Reason}\n\nTo prevent crashes or broken behavior, Setup needs to perform a clean configuration install.\n\nYour existing config files will be backed up first (system recovery data stays protected), and fresh default settings will be created on next launch.",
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

        await RunOperationAsync(
            initialStage: progressVerb,
            successTitleOverride: successTitle,
            allowLaunchOnSuccess: true,
            action: async (progress, ct) =>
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
            });
    }

    private async Task ExecuteFactoryResetFlowAsync()
    {
        var confirm = new ConfirmDialog(
            "Reset user settings?",
            $"This removes Mi Manager's saved configuration from:\n{_user.MiManagerDataDir}\n\nFresh defaults are created on the next launch. App files, shortcuts, and logs stay untouched.",
            "Reset",
            isDanger: false) { Owner = this };

        if (confirm.ShowDialog() != true) return;

        string? installDir = _detected.InstallDirectory;
        _lastRetryAction = ExecuteFactoryResetFlowAsync;

        await RunOperationAsync(
            initialStage: "Resetting settings…",
            successTitleOverride: "Settings reset",
            allowLaunchOnSuccess: true,
            action: async (progress, ct) =>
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
            });
    }

    private async Task ExecuteUninstallFlowAsync()
    {
        string installDir = _detected.InstallDirectory ?? InstallPathBox.Text.Trim();
        var confirm = new ConfirmDialog(
            "Uninstall Mi Manager?",
            $"This removes Mi Manager from:\n{installDir}\n\nShortcuts and Windows registrations will be removed. Shared runtimes such as .NET 8 are preserved.",
            "Uninstall",
            isDanger: true,
            checkBoxLabel: $"Also remove my settings ({_user.MiManagerDataDir})",
            checkBoxDefault: false) { Owner = this };

        if (confirm.ShowDialog() != true) return;

        bool removeConfig = confirm.IsChecked;
        string selfDir = Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? "";
        bool deferSelf = string.Equals(
            selfDir.TrimEnd('\\'),
            installDir.TrimEnd('\\'),
            StringComparison.OrdinalIgnoreCase);

        _lastRetryAction = ExecuteUninstallFlowAsync;

        await RunOperationAsync(
            initialStage: "Uninstalling…",
            successTitleOverride: "Mi Manager uninstalled",
            allowLaunchOnSuccess: false,
            action: async (progress, ct) =>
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
            });
    }

    private async Task RunOperationAsync(
        string initialStage,
        string successTitleOverride,
        bool allowLaunchOnSuccess,
        Func<IProgress<InstallerProgress>, CancellationToken, Task<InstallerResult>> action)
    {
        _isBusy = true;
        _opCts?.Dispose();
        _opCts = new CancellationTokenSource();

        _locationExpanded = false;
        LocationToggleBtn.Content = "Change location";
        StageText.Text = initialStage;
        StageDetailText.Text = "";
        OperationProgress.IsIndeterminate = true;
        OperationProgress.Value = 0;
        SetView(CardView.Progress);
        UpdateInteractiveState();

        var progress = new Progress<InstallerProgress>(p =>
        {
            if (!string.IsNullOrWhiteSpace(p.Stage))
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

        var opTask = RunCoreAsync(action, progress, _opCts.Token);
        _activeOperationTask = opTask;

        InstallerResult result = await opTask;

        _activeOperationTask = null;
        _isBusy = false;
        RefreshDetectionState();

        if (result.Success)
            ShowSuccessView(result, successTitleOverride, allowLaunchOnSuccess ? result.InstalledPath : null);
        else
            ShowErrorView(result);
    }

    private async Task<InstallerResult> RunCoreAsync(
        Func<IProgress<InstallerProgress>, CancellationToken, Task<InstallerResult>> action,
        IProgress<InstallerProgress> progress,
        CancellationToken ct)
    {
        try
        {
            return await action(progress, ct);
        }
        catch (Exception ex)
        {
            _logger.Error("Unhandled installer exception.", ex);
            return InstallerResult.FromException(ex);
        }
    }

    private void ShowSuccessView(InstallerResult result, string title, string? launchDir)
    {
        _lastInstalledDir = launchDir;
        SuccessTitleText.Text = title;

        var notes = new List<string>();
        if (result.RebootRequired)
            notes.Add("Restart Windows to finish .NET 8 Runtime setup.");
        if (result.Warnings.Count > 0)
            notes.Add(result.Warnings.Count == 1
                ? result.Warnings[0]
                : $"{result.Warnings.Count} note(s) — click Details to review.");

        if (notes.Count > 0)
        {
            SuccessNoteText.Text = string.Join("\n", notes);
            SuccessNoteText.Visibility = Visibility.Visible;
        }
        else
        {
            SuccessNoteText.Visibility = Visibility.Collapsed;
        }

        _successCanOpenApp = !string.IsNullOrWhiteSpace(launchDir) &&
                             File.Exists(Path.Combine(launchDir, "MiManager.exe"));
        SuccessActionBtn.Content = _successCanOpenApp ? "Open" : "Close";

        bool hasWarnings = result.Warnings.Count > 0;
        SuccessDetailsBtn.Visibility = hasWarnings ? Visibility.Visible : Visibility.Collapsed;
        SuccessFooterPanel.Visibility = hasWarnings ? Visibility.Visible : Visibility.Collapsed;
        SuccessActionBtn.Margin = hasWarnings ? new Thickness(0, 22, 0, 0) : new Thickness(0, 24, 0, 28);

        SetView(CardView.Success);
    }

    private void ShowErrorView(InstallerResult result)
    {
        bool cancelled = result.ErrorCode == InstallerErrorCode.OperationCancelled;
        ErrorTitleText.Text = cancelled ? "Cancelled — changes reverted" : result.Title;
        ErrorTitleText.Foreground = (Brush)Application.Current.Resources[cancelled ? "TextPrimaryBrush" : "DangerTextBrush"];

        string body = cancelled
            ? "Setup stopped and restored the previous state."
            : result.Message;
        if (!cancelled && result.ExitCode is int code)
            body += $" (Exit code: {code})";
        ErrorMessageText.Text = body;

        bool showRetry = !cancelled && result.IsRecoverable && _lastRetryAction is not null;
        RetryBtn.Visibility = showRetry ? Visibility.Visible : Visibility.Collapsed;
        RetryBtn.Margin = showRetry ? new Thickness(0, 0, 8, 0) : new Thickness(0);

        SetView(CardView.Error);
    }

    private async void OnCancelOpClick(object sender, RoutedEventArgs e)
    {
        await ConfirmCancelAndRevertAsync(closeAfter: false);
    }

    private async void OnRetryClick(object sender, RoutedEventArgs e)
    {
        if (_lastRetryAction is not null)
            await _lastRetryAction();
    }

    private void OnBackToIdleClick(object sender, RoutedEventArgs e)
    {
        RefreshDetectionState();
        SetView(CardView.Idle);
    }

    private void OnSuccessActionClick(object sender, RoutedEventArgs e)
    {
        if (!_successCanOpenApp || string.IsNullOrWhiteSpace(_lastInstalledDir))
        {
            _allowImmediateClose = true;
            Close();
            return;
        }

        string exe = Path.Combine(_lastInstalledDir, "MiManager.exe");
        if (!File.Exists(exe))
        {
            _allowImmediateClose = true;
            Close();
            return;
        }

        try
        {
            // Setup runs unelevated (asInvoker), so ShellExecute launches Mi Manager cleanly as the user.
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = "--show",
                WorkingDirectory = _lastInstalledDir,
                UseShellExecute = true
            });
            _logger.Info($"Launched '{exe} --show' from installer.");
            _allowImmediateClose = true;
            Close();
        }
        catch (Exception ex)
        {
            _logger.Error("Failed to launch Mi Manager.", ex);
            ShowErrorView(new InstallerResult
            {
                Success = false,
                ErrorCode = InstallerErrorCode.UnexpectedError,
                Title = "Could not launch Mi Manager",
                Message = ex.Message,
                IsRecoverable = false
            });
        }
    }

    private void OnToggleDetailsClick(object sender, RoutedEventArgs e)
    {
        _detailsExpanded = !_detailsExpanded;
        UpdateDetailsVisibility();
        if (_detailsExpanded)
            LogTextBox.ScrollToEnd();
    }

    private void UpdateDetailsVisibility()
    {
        DiagnosticContainer.Visibility = _detailsExpanded ? Visibility.Visible : Visibility.Collapsed;
        string label = _detailsExpanded ? "Hide details" : "Details";
        ProgressDetailsBtn.Content = label;
        ErrorDetailsBtn.Content = label;
        SuccessDetailsBtn.Content = label;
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

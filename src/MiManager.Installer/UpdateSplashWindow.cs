using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MiManager.Installer.Core;

namespace MiManager.Installer;

/// <summary>
/// Minimal Windows 11-style in-place update splash window shown when <c>MiManager-Setup.exe</c>
/// is launched with <c>--update --target "&lt;dir&gt;"</c>. Displays the Mi Manager logo, title,
/// and "Updating..." status, runs <see cref="InstallOrchestrator.InstallAsync"/>, and automatically
/// relaunches <c>MiManager.exe</c> once finished.
/// </summary>
public sealed class UpdateSplashWindow : Window
{
    private readonly string _targetDir;
    private readonly bool _cleanInstall;
    private readonly TextBlock _statusText;
    private readonly ProgressBar _progressBar;
    private readonly Button _closeBtn;

    public UpdateSplashWindow(string targetDir, bool cleanInstall = false)
    {
        _targetDir = targetDir;
        _cleanInstall = cleanInstall;

        Title = "Mi Manager";
        Width = 340;
        Height = 250;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;

        bool isDark = FluentTheme.IsDarkTheme;
        var cardBg = new SolidColorBrush(isDark ? Color.FromRgb(0x20, 0x20, 0x20) : Color.FromRgb(0xF9, 0xF9, 0xF9));
        var cardBorder = new SolidColorBrush(isDark ? Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x33, 0x00, 0x00, 0x00));
        var fg = new SolidColorBrush(isDark ? Colors.White : Color.FromRgb(0x1A, 0x1A, 0x1A));
        var subFg = new SolidColorBrush(isDark ? Color.FromRgb(0xB8, 0xB8, 0xB8) : Color.FromRgb(0x5C, 0x5C, 0x5C));

        var logo = new Image
        {
            Width = 64,
            Height = 64,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12),
        };
        try
        {
            logo.Source = new BitmapImage(new Uri("pack://application:,,,/Assets/mi-manager.png", UriKind.Absolute));
        }
        catch { /* optional logo */ }

        var title = new TextBlock
        {
            Text = "Mi Manager",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = fg,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 6),
        };

        _statusText = new TextBlock
        {
            Text = "Updating…",
            FontSize = 13.5,
            Foreground = subFg,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12, 0, 12, 16),
        };

        _progressBar = new ProgressBar
        {
            IsIndeterminate = true,
            Width = 180,
            Height = 4,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        _closeBtn = new Button
        {
            Content = "Close",
            Width = 96,
            Margin = new Thickness(0, 14, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        _closeBtn.Click += (_, _) => Close();

        var stack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { logo, title, _statusText, _progressBar, _closeBtn },
        };

        Content = new Border
        {
            Background = cardBg,
            BorderBrush = cardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(24),
            Child = stack,
        };

        Loaded += async (_, _) => await RunUpdateAsync();
    }

    private async Task RunUpdateAsync()
    {
        try
        {
            var logger = new InstallerLogger();
            var orch = InstallOrchestrator.CreateDefault(typeof(App).Assembly, logger);
            var user = UserSessionContext.FromCurrentUser();

            var progress = new Progress<InstallerProgress>(p =>
            {
                Dispatcher.Invoke(() =>
                {
                    if (!string.IsNullOrWhiteSpace(p.Stage))
                        _statusText.Text = p.Stage;
                });
            });

            bool cleanUserConfig = _cleanInstall;
            if (!cleanUserConfig)
            {
                var compat = orch.CheckConfigCompatibility(_targetDir, user);
                if (compat.RequiresCleanInstall)
                {
                    logger.Warn($"Incompatible configuration detected during update: {compat.Reason}");
                    var cleanConfirm = new ConfirmDialog(
                        "Incompatible configuration detected",
                        $"{compat.Reason}\n\nTo prevent crashes, this update needs to perform a clean configuration install.\n\nYour existing config files will be backed up first (system recovery data stays protected).\n\nAccept clean install to continue, or Cancel to abort the update.",
                        "Clean Install",
                        isDanger: true) { Owner = this };

                    if (cleanConfirm.ShowDialog() != true)
                    {
                        _progressBar.Visibility = Visibility.Collapsed;
                        _statusText.Text = "Update cancelled.";
                        _closeBtn.Visibility = Visibility.Visible;
                        return;
                    }
                    cleanUserConfig = true;
                }
            }

            if (cleanUserConfig)
                _statusText.Text = "Performing clean update…";

            var result = await RunWithOptionalElevationAsync(
                orch, user, logger, progress, AlreadyInstalledMode.InPlaceUpdate, cleanUserConfig);

            if (result.Success)
            {
                _statusText.Text = "Starting Mi Manager…";
                TryScheduleSelfCleanupIfInUpdatesCache();
                string exe = Path.Combine(_targetDir, "MiManager.exe");
                if (File.Exists(exe))
                {
                    try
                    {
                        // MiManager-Setup.exe runs asInvoker (unelevated), so UseShellExecute launches MiManager unelevated.
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = exe,
                            Arguments = "--show",
                            WorkingDirectory = _targetDir,
                            UseShellExecute = true,
                        });
                    }
                    catch { /* ignore launch failure */ }
                }
                Close();
                return;
            }

            _progressBar.Visibility = Visibility.Collapsed;
            _statusText.Text = $"Update failed: {(string.IsNullOrWhiteSpace(result.Message) ? "Unknown error" : result.Message)}";
            _closeBtn.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            _progressBar.Visibility = Visibility.Collapsed;
            _statusText.Text = $"Update failed: {ex.Message}";
            _closeBtn.Visibility = Visibility.Visible;
        }
    }

    private async Task<InstallerResult> RunWithOptionalElevationAsync(
        InstallOrchestrator orch,
        UserSessionContext user,
        InstallerLogger logger,
        IProgress<InstallerProgress> progress,
        AlreadyInstalledMode alreadyMode,
        bool cleanUserConfig)
    {
        bool needsElevation = orch.NeedsElevation(
            InstallerOperation.Install, _targetDir, user, PathValidator.IsCurrentProcessElevated());

        if (needsElevation)
        {
            return await ElevatedWorker.RunElevatedAsync(new WorkerRequest
            {
                Operation = InstallerOperation.Install,
                TargetDirectory = _targetDir,
                AlreadyInstalledMode = alreadyMode,
                CleanUserConfig = cleanUserConfig,
                SetupExecutablePath = Environment.ProcessPath,
                User = user,
            }, logger, progress, CancellationToken.None);
        }

        return await orch.InstallAsync(new InstallOptions
        {
            TargetDirectory = _targetDir,
            SetupExecutablePath = Environment.ProcessPath ?? "",
            AlreadyInstalledMode = alreadyMode,
            CleanUserConfig = cleanUserConfig,
            User = user,
        }, progress, CancellationToken.None);
    }

    private static void TryScheduleSelfCleanupIfInUpdatesCache()
    {
        try
        {
            string? self = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(self)) return;
            string? dir = Path.GetDirectoryName(self);
            if (string.IsNullOrWhiteSpace(dir)) return;

            string updatesMarker = Path.Combine("Mi Manager", "updates");
            if (!dir.Contains(updatesMarker, StringComparison.OrdinalIgnoreCase)) return;

            // Delete the downloaded update directory shortly after this process exits.
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c timeout /t 2 /nobreak >nul & rmdir /s /q \"{dir}\"",
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                UseShellExecute = false,
            });
        }
        catch { /* best effort cleanup */ }
    }
}

using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using MiManager.Installer.Core;

namespace MiManager.Installer;

/// <summary>
/// Minimal frameless rounded card shown when <c>MiManager-Setup.exe</c> is launched with
/// <c>--update --target "&lt;dir&gt;"</c>. Matches <see cref="MainWindow"/>'s design language
/// while staying stripped down to an "Updating…" screen. Preserves clean-install checks,
/// elevation, cooperative rollback on cancel/close, self-cleanup, and automatic relaunch.
/// </summary>
public sealed class UpdateSplashWindow : Window
{
    private readonly string _targetDir;
    private readonly bool _cleanInstall;
    private readonly InstallerLogger _logger = new();

    private readonly TextBlock _titleText;
    private readonly TextBlock _statusText;
    private readonly TextBlock _detailText;
    private readonly ProgressBar _progressBar;
    private readonly Button _closeCaptionBtn;

    private readonly StackPanel _actionRow;
    private readonly Button _retryBtn;
    private readonly Button _closeActionBtn;
    private readonly Button _detailsToggleBtn;
    private readonly StackPanel _diagnosticContainer;
    private readonly TextBox _logTextBox;

    private CancellationTokenSource? _opCts;
    private Task? _updateTask;
    private bool _isBusy;
    private bool _isReverting;
    private bool _allowImmediateClose;
    private bool _detailsExpanded;

    public UpdateSplashWindow(string targetDir, bool cleanInstall = false)
    {
        _targetDir = targetDir;
        _cleanInstall = cleanInstall;

        Title = "Mi Manager";
        Width = 432;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        Topmost = true;

        var res = Application.Current.Resources;
        var cardBg = (Brush)res["CardWindowBackgroundBrush"];
        var cardBorder = (Brush)res["CardWindowBorderBrush"];
        var fg = (Brush)res["TextPrimaryBrush"];
        var subFg = (Brush)res["TextSecondaryBrush"];
        var mutedFg = (Brush)res["SubtleLinkMutedBrush"];
        var appFont = (FontFamily)res["AppFontFamily"];
        var displayFont = (FontFamily)res["AppDisplayFontFamily"];
        var monoFont = (FontFamily)res["MonoFontFamily"];
        double shadowOpacity = res["CardShadowOpacity"] is double d ? d : 0.30;

        FontFamily = appFont;
        Foreground = fg;

        // Top-right subtle × button (triggers cancel + revert confirmation when busy)
        _closeCaptionBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 10, 10, 0),
            Style = (Style)res["FluentCaptionCloseButtonStyle"],
            ToolTip = "Close",
            Content = CreateCloseGlyph(),
        };
        Panel.SetZIndex(_closeCaptionBtn, 10);
        _closeCaptionBtn.Click += (_, _) => Close();

        var logo = new Image
        {
            Width = 72,
            Height = 72,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        try
        {
            logo.Source = new BitmapImage(new Uri("pack://application:,,,/Assets/mi-manager.png", UriKind.Absolute));
        }
        catch { /* optional logo */ }

        _titleText = new TextBlock
        {
            Text = "Mi Manager",
            Margin = new Thickness(0, 12, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            FontFamily = displayFont,
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = fg,
        };

        _statusText = new TextBlock
        {
            Text = "Updating…",
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            FontSize = 13.5,
            Foreground = subFg,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 336,
        };

        _progressBar = new ProgressBar
        {
            IsIndeterminate = true,
            Width = 220,
            Height = 3,
            Minimum = 0,
            Maximum = 100,
            Margin = new Thickness(0, 16, 0, 10),
            HorizontalAlignment = HorizontalAlignment.Center,
            Style = (Style)res["FluentProgressBarStyle"],
        };

        _detailText = new TextBlock
        {
            Text = "",
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            FontSize = 11.5,
            Foreground = mutedFg,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 336,
            MinHeight = 16,
        };

        _retryBtn = new Button
        {
            Content = "Retry",
            MinWidth = 112,
            Margin = new Thickness(0, 0, 8, 0),
            Visibility = Visibility.Collapsed,
            Style = (Style)res["FluentAccentButtonStyle"],
        };
        _retryBtn.Click += (_, _) =>
        {
            if (_isBusy || _isReverting) return;
            _updateTask = RunUpdateAsync();
        };

        _closeActionBtn = new Button
        {
            Content = "Close",
            MinWidth = 96,
            Style = (Style)res["FluentSecondaryButtonStyle"],
        };
        _closeActionBtn.Click += (_, _) =>
        {
            _allowImmediateClose = true;
            Close();
        };

        _actionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 20, 0, 0),
            Visibility = Visibility.Collapsed,
            Children = { _retryBtn, _closeActionBtn },
        };

        _detailsToggleBtn = new Button
        {
            Content = "Details",
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 16, 0, 0),
            Visibility = Visibility.Collapsed,
            Style = (Style)res["FluentMutedLinkButtonStyle"],
        };
        _detailsToggleBtn.Click += (_, _) => ToggleDetails();

        var centerStack = new StackPanel
        {
            Margin = new Thickness(28, 34, 28, 28),
            Children = { logo, _titleText, _statusText, _progressBar, _detailText, _actionRow, _detailsToggleBtn },
        };

        // Expandable diagnostic log (shown only after user clicks Details on failure)
        var copyBtn = new Button { Content = "Copy log", Style = (Style)res["FluentMutedLinkButtonStyle"] };
        copyBtn.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(_logger.GetFullText());
                _logger.Info("Copied diagnostic log to clipboard.");
            }
            catch (Exception ex) { _logger.Warn($"Could not copy log: {ex.Message}"); }
        };

        var saveBtn = new Button
        {
            Content = "Save log...",
            Margin = new Thickness(2, 0, 0, 0),
            Style = (Style)res["FluentMutedLinkButtonStyle"],
        };
        saveBtn.Click += (_, _) =>
        {
            var dlg = new SaveFileDialog
            {
                Title = "Save Mi Manager Update Log",
                Filter = "Log files (*.log;*.txt)|*.log;*.txt|All files (*.*)|*.*",
                FileName = $"MiManager-Update-{DateTime.Now:yyyyMMdd-HHmmss}.log",
            };
            if (dlg.ShowDialog(this) == true)
            {
                try { _logger.SaveToFile(dlg.FileName); }
                catch (Exception ex) { _logger.Error("Failed to save diagnostic log.", ex); }
            }
        };

        var logHeader = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        logHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        logHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        logHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var logTitle = new TextBlock
        {
            Text = "Diagnostic log",
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 11,
            Foreground = mutedFg,
        };
        Grid.SetColumn(copyBtn, 1);
        Grid.SetColumn(saveBtn, 2);
        logHeader.Children.Add(logTitle);
        logHeader.Children.Add(copyBtn);
        logHeader.Children.Add(saveBtn);

        _logTextBox = new TextBox
        {
            Height = 148,
            Padding = new Thickness(10, 8, 10, 8),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = new SolidColorBrush(Color.FromRgb(0xE2, 0xE2, 0xE2)),
            FontFamily = monoFont,
            FontSize = 11,
            IsReadOnly = true,
            TextWrapping = TextWrapping.NoWrap,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        var logBorder = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14)),
            BorderBrush = (Brush)res["CardBorderBrush"],
            BorderThickness = new Thickness(1),
            Child = _logTextBox,
        };

        _diagnosticContainer = new StackPanel
        {
            Margin = new Thickness(18, 0, 18, 16),
            Visibility = Visibility.Collapsed,
            Children = { logHeader, logBorder },
        };

        var rootGrid = new Grid();
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_closeCaptionBtn, 0);
        Grid.SetRow(centerStack, 0);
        Grid.SetRow(_diagnosticContainer, 1);
        rootGrid.Children.Add(_closeCaptionBtn);
        rootGrid.Children.Add(centerStack);
        rootGrid.Children.Add(_diagnosticContainer);

        var card = new Border
        {
            Margin = new Thickness(16),
            Background = cardBg,
            BorderBrush = cardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 24,
                ShadowDepth = 6,
                Opacity = shadowOpacity,
            },
            Child = rootGrid,
        };
        card.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            if (e.OriginalSource is DependencyObject src && IsInteractiveAncestor(src))
                return;
            DragMove();
        };

        Content = card;

        _logger.LogAdded += OnLogAdded;

        Loaded += (_, _) =>
        {
            _updateTask = RunUpdateAsync();
        };
        Closing += OnSplashClosing;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        };
    }

    private static UIElement CreateCloseGlyph()
    {
        var path = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 0,0 L 9,9 M 9,0 L 0,9"),
            StrokeThickness = 1.25,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        };
        path.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(
                System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1),
        });
        return path;
    }

    private static bool IsInteractiveAncestor(DependencyObject src)
    {
        DependencyObject? cur = src;
        while (cur is not null)
        {
            if (cur is Button || cur is TextBox)
                return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void ToggleDetails()
    {
        _detailsExpanded = !_detailsExpanded;
        _diagnosticContainer.Visibility = _detailsExpanded ? Visibility.Visible : Visibility.Collapsed;
        _detailsToggleBtn.Content = _detailsExpanded ? "Hide details" : "Details";
        if (_detailsExpanded)
            _logTextBox.ScrollToEnd();
    }

    private void OnLogAdded(InstallerLogEntry entry)
    {
        void Append()
        {
            _logTextBox.AppendText(entry.FormatLine() + Environment.NewLine);
            if (_detailsExpanded)
                _logTextBox.ScrollToEnd();
        }

        if (Dispatcher.CheckAccess())
            Append();
        else
            Dispatcher.BeginInvoke(Append);
    }

    private void OnSplashClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowImmediateClose) return;
        if (_isReverting)
        {
            e.Cancel = true;
            return;
        }
        if (_isBusy)
        {
            e.Cancel = true;
            Dispatcher.BeginInvoke(new Action(async () => await ConfirmCancelAndRevertAsync()));
        }
    }

    private async Task ConfirmCancelAndRevertAsync()
    {
        if (!_isBusy || _isReverting) return;
        var dlg = new ConfirmDialog(
            "Cancel update?",
            "Mi Manager is currently updating. Are you sure you want to stop it?\n\nSetup will revert all changes made so far before exiting.",
            "Cancel & Revert",
            isDanger: true) { Owner = this };

        if (dlg.ShowDialog() != true) return;
        if (!_isBusy || _isReverting) return;

        _isReverting = true;
        _closeCaptionBtn.IsEnabled = false;
        _statusText.Text = "Reverting changes…";
        _detailText.Text = "Restoring previous state before closing…";
        _progressBar.IsIndeterminate = true;
        _logger.Warn("Update cancellation confirmed by user; reverting changes...");
        _opCts?.Cancel();

        if (_updateTask is { } t)
        {
            try { await t; } catch { /* handled inside RunUpdateAsync */ }
        }

        _isReverting = false;
        _closeCaptionBtn.IsEnabled = true;
        _allowImmediateClose = true;
        Close();
    }

    private void ShowProgressState(string stage)
    {
        var res = Application.Current.Resources;
        _statusText.Foreground = (Brush)res["TextSecondaryBrush"];
        _statusText.FontWeight = FontWeights.Normal;
        _statusText.Text = stage;
        _detailText.Text = "";
        _detailText.TextWrapping = TextWrapping.NoWrap;
        _detailText.MaxHeight = double.PositiveInfinity;
        _detailText.Visibility = Visibility.Visible;
        _progressBar.Visibility = Visibility.Visible;
        _progressBar.IsIndeterminate = true;
        _progressBar.Value = 0;
        _actionRow.Visibility = Visibility.Collapsed;
        _detailsToggleBtn.Visibility = Visibility.Collapsed;
        _detailsExpanded = false;
        _diagnosticContainer.Visibility = Visibility.Collapsed;
        _detailsToggleBtn.Content = "Details";
    }

    private void ShowTerminalState(string title, string detail, bool isCancelled, bool canRetry)
    {
        var res = Application.Current.Resources;
        _progressBar.Visibility = Visibility.Collapsed;
        _statusText.Foreground = (Brush)res[isCancelled ? "TextPrimaryBrush" : "DangerTextBrush"];
        _statusText.FontWeight = FontWeights.SemiBold;
        _statusText.Text = title;
        _detailText.Text = detail;
        _detailText.TextWrapping = TextWrapping.Wrap;
        _detailText.MaxHeight = 64;
        _detailText.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
        _retryBtn.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;
        _actionRow.Visibility = Visibility.Visible;
        _detailsToggleBtn.Visibility = Visibility.Visible;
    }

    private async Task RunUpdateAsync()
    {
        _isBusy = true;
        _opCts?.Dispose();
        _opCts = new CancellationTokenSource();

        ShowProgressState(_cleanInstall ? "Performing clean update…" : "Updating…");
        _logger.Info($"Mi Manager Updater started (target='{_targetDir}', cleanInstall={_cleanInstall}).");

        try
        {
            var orch = InstallOrchestrator.CreateDefault(typeof(App).Assembly, _logger);
            var user = UserSessionContext.FromCurrentUser();

            var progress = new Progress<InstallerProgress>(p =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (!string.IsNullOrWhiteSpace(p.Stage))
                        _statusText.Text = p.Stage;
                    if (p.Detail is not null)
                        _detailText.Text = p.Detail;
                    if (p.Percent < 0)
                    {
                        _progressBar.IsIndeterminate = true;
                    }
                    else
                    {
                        _progressBar.IsIndeterminate = false;
                        _progressBar.Value = Math.Clamp(p.Percent, 0, 100);
                    }
                });
            });

            bool cleanUserConfig = _cleanInstall;
            if (!cleanUserConfig)
            {
                var compat = orch.CheckConfigCompatibility(_targetDir, user);
                if (compat.RequiresCleanInstall)
                {
                    _logger.Warn($"Incompatible configuration detected during update: {compat.Reason}");
                    var cleanConfirm = new ConfirmDialog(
                        "Incompatible configuration detected",
                        $"{compat.Reason}\n\nTo prevent crashes, this update needs to perform a clean configuration install.\n\nYour existing config files will be backed up first (system recovery data stays protected).\n\nAccept clean install to continue, or Cancel to abort the update.",
                        "Clean Install",
                        isDanger: true) { Owner = this };

                    if (cleanConfirm.ShowDialog() != true)
                    {
                        ShowTerminalState("Update cancelled", "No changes were made.", isCancelled: true, canRetry: false);
                        return;
                    }
                    cleanUserConfig = true;
                    _statusText.Text = "Performing clean update…";
                }
            }

            var result = await RunWithOptionalElevationAsync(
                orch, user, _logger, progress, AlreadyInstalledMode.InPlaceUpdate, cleanUserConfig, _opCts.Token);

            if (result.Success)
            {
                _statusText.Text = "Starting Mi Manager…";
                _detailText.Text = "";
                _progressBar.IsIndeterminate = false;
                _progressBar.Value = 100;
                TryScheduleSelfCleanupIfInUpdatesCache();
                string exe = System.IO.Path.Combine(_targetDir, "MiManager.exe");
                if (File.Exists(exe))
                {
                    try
                    {
                        // MiManager-Setup.exe runs asInvoker (unelevated), so ShellExecute launches Mi Manager unelevated.
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = exe,
                            Arguments = "--show",
                            WorkingDirectory = _targetDir,
                            UseShellExecute = true,
                        });
                    }
                    catch (Exception ex) { _logger.Warn($"Could not relaunch Mi Manager: {ex.Message}"); }
                }
                _allowImmediateClose = true;
                Close();
                return;
            }

            bool cancelled = result.ErrorCode == InstallerErrorCode.OperationCancelled;
            string detail = cancelled
                ? "The previous version was restored."
                : (string.IsNullOrWhiteSpace(result.Message) ? "Unknown error." : result.Message);
            if (!cancelled && result.ExitCode is int code)
                detail += $" (Exit code: {code})";

            ShowTerminalState(
                cancelled ? "Cancelled — changes reverted" : result.Title,
                detail,
                isCancelled: cancelled,
                canRetry: !cancelled && result.IsRecoverable);
        }
        catch (Exception ex)
        {
            _logger.Error("Unhandled updater exception.", ex);
            ShowTerminalState("Update failed", ex.Message, isCancelled: false, canRetry: true);
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task<InstallerResult> RunWithOptionalElevationAsync(
        InstallOrchestrator orch,
        UserSessionContext user,
        InstallerLogger logger,
        IProgress<InstallerProgress> progress,
        AlreadyInstalledMode alreadyMode,
        bool cleanUserConfig,
        CancellationToken ct)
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
            }, logger, progress, ct);
        }

        return await orch.InstallAsync(new InstallOptions
        {
            TargetDirectory = _targetDir,
            SetupExecutablePath = Environment.ProcessPath ?? "",
            AlreadyInstalledMode = alreadyMode,
            CleanUserConfig = cleanUserConfig,
            User = user,
        }, progress, ct);
    }

    private static void TryScheduleSelfCleanupIfInUpdatesCache()
    {
        try
        {
            string? self = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(self)) return;
            string? dir = System.IO.Path.GetDirectoryName(self);
            if (string.IsNullOrWhiteSpace(dir)) return;

            string updatesMarker = System.IO.Path.Combine("Mi Manager", "updates");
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

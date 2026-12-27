using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.Services;
using XiControl.SystemIntegration;
using XiControl.Updates;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Settings.Pages;

internal static class AboutPage
{
    private const string UpstreamRepoUrl = "https://github.com/Oksion/XiControl";
    private const string UpstreamLicenseUrl = "https://github.com/Oksion/XiControl/blob/main/LICENSE";
    private const string UpstreamReleasesUrl = "https://github.com/Oksion/XiControl/releases";
    private static DiscoveredUpdate? _discoveredUpdate;
    private static VerifiedUpdatePackage? _verifiedUpdate;
    private static string? _updateStatusMessage;
    private static bool _isChecking;
    private static bool _isDownloading;

    public static UIElement Build(SettingsContext ctx, Action rebuild, Action<string>? navigate = null)
    {
        var caps = ctx.Store.Current.Capabilities;
        var stack = Win11Ui.CreatePageStack(Loc.T("settings.tab.about"), ForkLoc.T("ext.app.tagline"));

        // App Identity & Version Card (Phase 6 — GitHub Releases Update Engine)
        string ver = AppVersion();
        var dq = stack.DispatcherQueue;
        var curVersion = UpdateSignatureVerifier.TryParseReleaseVersion(ver, out var pv, out _)
            ? pv
            : new Version(0, 9, 0, 0);

        var checkBtn = new Button
        {
            Content = _isChecking ? "Checking…" : "Check for updates",
            IsEnabled = !_isChecking && !_isDownloading,
        };
        checkBtn.Click += (_, _) =>
        {
            if (_isChecking || _isDownloading) return;
            _isChecking = true;
            _updateStatusMessage = "Checking GitHub Releases…";
            bool includePre = ctx.UiPrefs.Current.IncludePreReleasesInUpdates;
            rebuild();
            _ = Task.Run(async () =>
            {
                DiscoveredUpdate? found = null;
                string? status;
                bool succeeded = false;
                try
                {
                    var (upd, err) = await UpdateEngine.CheckForUpdateWithStatusAsync(
                        curVersion,
                        includePre).ConfigureAwait(false);
                    if (err is not null)
                    {
                        status = err;
                    }
                    else
                    {
                        succeeded = true;
                        found = upd;
                        status = found is not null
                            ? $"Update available: {found.Tag}{(found.IsPreRelease ? " (Pre-release)" : "")}"
                            : "You're up to date.";
                    }
                }
                catch (Exception ex)
                {
                    status = $"Update check failed: {ex.Message}";
                }

                dq.TryEnqueue(() =>
                {
                    _isChecking = false;
                    if (succeeded)
                    {
                        _discoveredUpdate = found;
                        _verifiedUpdate = null;
                    }
                    _updateStatusMessage = status;
                    rebuild();
                });
            });
        };

        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "mi-manager.png");
        var versionCard = Win11Ui.Card(
            $"Mi Manager  {ver}",
            "GPL-3.0 · WinUI 3" + (!string.IsNullOrWhiteSpace(_updateStatusMessage) ? $"  ·  {_updateStatusMessage}" : ""),
            checkBtn,
            FluentRegularIcon.Info);
        if (File.Exists(iconPath))
            versionCard.SetCustomIcon(new Image { Source = new BitmapImage(new Uri(iconPath)), Width = 32, Height = 32 });
        stack.Children.Add(versionCard);

        // Discovered / Verified update card with Release Notes, Download & Verify, and Update now
        if (_discoveredUpdate is { } rel)
        {
            var progressBar = new ProgressBar { Minimum = 0, Maximum = 1, Value = 0, Width = 140, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
            var actionBtn = new Button
            {
                Content = _verifiedUpdate is not null ? "Update now" : "Download update",
                VerticalAlignment = VerticalAlignment.Center,
            };

            actionBtn.Click += (_, _) =>
            {
                if (_isDownloading) return;

                if (_verifiedUpdate is { } ready)
                {
                    string installDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
                    string args = ready.RequiresCleanInstall
                        ? $"--update --clean-install --target \"{installDir}\""
                        : $"--update --target \"{installDir}\"";
                    DesktopLaunchService.LaunchExecutable(ready.PackagePath, args);
                    ctx.Navigator.RequestExit();
                    return;
                }

                _isDownloading = true;
                bool allowPre = ctx.UiPrefs.Current.IncludePreReleasesInUpdates;
                actionBtn.IsEnabled = false;
                checkBtn.IsEnabled = false;
                actionBtn.Content = "Downloading…";
                progressBar.Visibility = Visibility.Visible;
                var progress = new Progress<double>(p => dq.TryEnqueue(() => progressBar.Value = p));

                _ = Task.Run(async () =>
                {
                    var (pkg, err) = await UpdateEngine.DownloadAndVerifyAsync(
                        rel, curVersion, progress, allowPreReleases: allowPre).ConfigureAwait(false);
                    dq.TryEnqueue(() =>
                    {
                        _isDownloading = false;
                        progressBar.Visibility = Visibility.Collapsed;
                        if (pkg is not null)
                        {
                            _verifiedUpdate = pkg;
                            _updateStatusMessage = pkg.RequiresCleanInstall
                                ? $"Verified {pkg.Release.Tag} (clean install required)"
                                : $"Verified {pkg.Release.Tag} — ready to install";
                        }
                        else
                        {
                            _updateStatusMessage = err ?? "Update verification failed.";
                        }
                        rebuild();
                    });
                });
            };

            var rightRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { progressBar, actionBtn },
            };

            string notes = string.IsNullOrWhiteSpace(rel.ReleaseNotes)
                ? "Release notes are available on GitHub."
                : rel.ReleaseNotes.Trim();
            stack.Children.Add(Win11Ui.Card(
                $"Mi Manager {rel.Tag}{(rel.IsPreRelease ? " (Pre-release)" : "")}",
                notes.Length > 260 ? notes[..260] + "…" : notes,
                rightRow,
                FluentRegularIcon.ArrowSync));
        }

        // Credits & Acknowledgements
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.about.links")));
        var ghBtn = new Button { Content = ForkLoc.T("ext.about.github") };
        ghBtn.Click += (_, _) => DesktopLaunchService.OpenUrl(UpstreamRepoUrl);
        var coffeeBtn = new Button { Content = "Buy Me a Coffee ☕" };
        coffeeBtn.Click += (_, _) => DesktopLaunchService.OpenUrl("https://buymeacoffee.com/3CLiAI1");

        var creditActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { ghBtn, coffeeBtn },
        };
        stack.Children.Add(Win11Ui.Card(
            ForkLoc.T("ext.about.credits"),
            ForkLoc.T("ext.about.credits.desc"),
            creditActions,
            FluentRegularIcon.Heart));

        var noticesBtn = new Button { Content = ForkLoc.T("ext.about.thirdparty.open") };
        noticesBtn.Click += async (_, _) => await ShowThirdPartyNoticesAsync(stack);
        stack.Children.Add(Win11Ui.Card(
            ForkLoc.T("ext.about.thirdparty"),
            ForkLoc.T("ext.about.thirdparty.desc"),
            noticesBtn,
            FluentRegularIcon.ShieldCheckmark));

        var linksGrid = new Grid
        {
            ColumnSpacing = 8,
            RowSpacing = 8,
            Margin = new Thickness(0, 6, 0, 6),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
        };
        int linkIdx = 0;
        void AddLink(string label, string url)
        {
            var b = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch };
            b.Click += (_, _) => DesktopLaunchService.OpenUrl(url);
            Grid.SetColumn(b, linkIdx++);
            linksGrid.Children.Add(b);
        }
        AddLink(Loc.T("settings.about.forum"), "https://4pda.to/forum/index.php?showtopic=1122287");
        AddLink(Loc.T("settings.about.license"), UpstreamLicenseUrl);
        AddLink(Loc.T("settings.about.updates"), UpstreamReleasesUrl);
        stack.Children.Add(linksGrid);

        // Developer Options entry (uses official Fluent Color icon)
        if (navigate is not null)
        {
            var devCard = Win11Ui.NavCard(
                "Developer Options",
                "Advanced capability overrides and diagnostic tools.",
                glyph: null,
                onClick: () => navigate("developer"));
            devCard.SetCustomIcon(FluentIcons.CreateColorIcon(FluentColorIcon.Developer, 24));
            stack.Children.Add(devCard);
        }

        // Device Specifications
        stack.Children.Add(Win11Ui.SectionHeader(ForkLoc.T("ext.sec.devicespecs")));
        void AddKv(string key, string val, string? desc = null, FluentRegularIcon? icon = null) =>
            stack.Children.Add(icon is FluentRegularIcon regularIcon
                ? Win11Ui.Card(Loc.T(key), desc, Win11Ui.ValueText(val, selectable: true), regularIcon)
                : Win11Ui.Card(Loc.T(key), desc, Win11Ui.ValueText(val, selectable: true)));

        if (caps.DeviceModelLine is { } model) AddKv("settings.about.model", model, null, FluentRegularIcon.Laptop);
        if (caps.BiosVersionLine is { } bios) AddKv("settings.about.bios", bios, null, FluentRegularIcon.DeveloperBoard);
        if (caps.SerialMasked is { } masked && caps.SerialFull is { } serial)
        {
            var revealBtn = new Button { Content = masked };
            ToolTipService.SetToolTip(revealBtn, Loc.T("settings.about.serial.show"));
            revealBtn.Click += (_, _) => { revealBtn.Content = serial; revealBtn.IsEnabled = false; };
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.about.serial"), Loc.T("settings.about.serial.show"), revealBtn, FluentRegularIcon.NumberSymbol));
        }
        AddKv("settings.about.iface", "MiCommonInterface (MIFS)", null, FluentRegularIcon.DeveloperBoard);

        var openFolderBtn = new Button { Content = ForkLoc.T("ext.about.openfolder") };
        openFolderBtn.Click += (_, _) => DesktopLaunchService.OpenFolder(caps.DataDirectoryPath);
        stack.Children.Add(Win11Ui.Card(
            Loc.T("settings.about.config"),
            caps.PrettyConfigFilePath,
            openFolderBtn,
            FluentRegularIcon.Folder));
        AddKv("settings.about.log", caps.PrettyLogFilePath, null, FluentRegularIcon.DocumentText);
        if (caps.IsPortableMode) AddKv("settings.about.portable", Loc.T("settings.about.portable.on"));

        stack.Children.Add(Win11Ui.Caption(Loc.T("settings.about.note")));

        return stack;
    }

    private static async Task ShowThirdPartyNoticesAsync(FrameworkElement host)
    {
        string noticesPath = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.md");
        if (!File.Exists(noticesPath) || host.XamlRoot is null)
        {
            DesktopLaunchService.OpenUrl("https://github.com/microsoft/fluentui-system-icons/blob/main/LICENSE");
            return;
        }

        string text;
        try { text = await File.ReadAllTextAsync(noticesPath); }
        catch
        {
            DesktopLaunchService.OpenUrl("https://github.com/microsoft/fluentui-system-icons/blob/main/LICENSE");
            return;
        }

        var viewer = new ScrollViewer
        {
            MaxHeight = 460,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock
            {
                Text = text,
                FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"),
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Margin = new Thickness(0, 0, 12, 0),
            },
        };

        var dlg = new ContentDialog
        {
            XamlRoot = host.XamlRoot,
            Title = ForkLoc.T("ext.about.thirdparty"),
            Content = viewer,
            PrimaryButtonText = "Copy",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = host.ActualTheme,
        };

        if (await dlg.ShowAsync() == ContentDialogResult.Primary)
        {
            var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dp.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
        }
    }

    private static string AppVersion()
    {
        try { return FileVersionInfo.GetVersionInfo(Environment.ProcessPath!).ProductVersion?.Split('+')[0] ?? "0.9.1"; }
        catch { return "0.9.1"; }
    }
}

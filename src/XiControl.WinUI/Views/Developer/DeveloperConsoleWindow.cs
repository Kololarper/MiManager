using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using XiControl.Diagnostics;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;
using XiControl.WinUI.Views.Developer.Pages;

namespace XiControl.WinUI.Views.Developer;

/// <summary>
/// Standalone Windows 11 Developer Console matching <c>SettingsWindow</c>'s seamless Mica surface
/// (no title-bar logo, full Light/Dark theme sync via <see cref="ThemeService"/>),
/// split cleanly into 8 focused diagnostic, QA, simulation, and log pages.
/// </summary>
public sealed class DeveloperConsoleWindow : Window
{
    private static DeveloperConsoleWindow? _instance;

    public static void OpenOrActivate(SettingsContext ctx, string? initialTab = null)
    {
        if (_instance is not null)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(initialTab))
                    _instance.SelectTab(initialTab);
                _instance.Activate();
                return;
            }
            catch
            {
                _instance = null;
            }
        }

        var win = new DeveloperConsoleWindow(ctx, initialTab);
        _instance = win;
        win.Activate();
    }

    private readonly SettingsContext _ctx;
    private readonly AppWindow _appWindow;
    private readonly OverlappedPresenter? _presenter;
    private readonly Grid _root;
    private readonly NavigationView _navView;
    private readonly Grid _contentHost;
    private readonly Dictionary<string, UIElement> _views = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Action> _cleanupActions = [];
    private readonly TextBlock _overrideBadgeText;
    private readonly Border _overrideBadge;
    private Action _refreshLogs = () => { };
    private Action _stopHardwareLive = () => { };
    private bool _disposed;

    private DeveloperConsoleWindow(SettingsContext ctx, string? initialTab)
    {
        _ctx = ctx;

        Title = "Developer Console";
        SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };

        _appWindow = AppWindow;
        _presenter = _appWindow.Presenter as OverlappedPresenter;
        double scale = WindowInterop.GetDpiScale(this);
        _appWindow.Resize(new SizeInt32((int)Math.Round(1080 * scale), (int)Math.Round(740 * scale)));

        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "mi-manager.ico");
        if (File.Exists(iconPath))
        {
            try { _appWindow.SetIcon(iconPath); } catch { /* ignore */ }
        }

        _root = new Grid
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            RowDefinitions =
            {
                new RowDefinition { Height = new GridLength(48) },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
        };

        // Clean 48px Mica title bar matching SettingsWindow (no logo!)
        var titleBar = new Grid
        {
            Padding = new Thickness(16, 0, 148, 0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
        };

        var titleText = new TextBlock
        {
            Text = "Developer Console",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(titleText, 0);
        titleBar.Children.Add(titleText);

        _overrideBadgeText = new TextBlock
        {
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x1A, 0x1A, 0x1A)),
        };
        _overrideBadge = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(10, 0, 0, 0),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xF7, 0xC9, 0x48)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _overrideBadgeText,
            Visibility = Visibility.Collapsed,
        };
        Grid.SetColumn(_overrideBadge, 1);
        titleBar.Children.Add(_overrideBadge);

        Grid.SetRow(titleBar, 0);
        _root.Children.Add(titleBar);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(titleBar);

        // Seamless NavigationView (matches SettingsWindow — no raised content sheet, border, or divider)
        _navView = new NavigationView
        {
            PaneDisplayMode = NavigationViewPaneDisplayMode.Left,
            OpenPaneLength = 228,
            IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
            IsSettingsVisible = false,
            IsPaneToggleButtonVisible = false,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        _navView.Resources["NavigationViewContentBackground"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _navView.Resources["NavigationViewContentGridBorderBrush"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _navView.Resources["NavigationViewContentGridBorderThickness"] = new Thickness(0);
        _navView.Resources["NavigationViewContentGridCornerRadius"] = new CornerRadius(0);

        NavigationViewItem MakeItem(string tag, string label, FluentRegularIcon icon) => new()
        {
            Tag = tag,
            Content = label,
            Icon = FluentIcons.CreateRegularIcon(icon, 16),
        };

        _navView.MenuItems.Add(MakeItem("overview", "Overview & Full Test", FluentRegularIcon.Pulse));
        _navView.MenuItems.Add(MakeItem("hardware", "Hardware & Sensors", FluentRegularIcon.Temperature));
        _navView.MenuItems.Add(MakeItem("capabilities", "Capabilities & Overrides", FluentRegularIcon.DeveloperBoard));
        _navView.MenuItems.Add(MakeItem("shell", "Home, QS & Shell", FluentRegularIcon.PanelBottom));
        _navView.MenuItems.Add(MakeItem("simulators", "Simulators", FluentRegularIcon.Play));
        _navView.MenuItems.Add(MakeItem("localization", "Localization & Theme", FluentRegularIcon.Globe));
        _navView.MenuItems.Add(MakeItem("config", "Config & Updates", FluentRegularIcon.ShieldCheckmark));
        _navView.MenuItems.Add(MakeItem("logs", "Live Logs & Events", FluentRegularIcon.DocumentText));

        var pinToggle = new ToggleSwitch
        {
            Header = "Always on top",
            OffContent = "Off",
            OnContent = "On",
            Margin = new Thickness(16, 4, 16, 10),
        };
        pinToggle.Toggled += (_, _) =>
        {
            if (_presenter is not null)
                _presenter.IsAlwaysOnTop = pinToggle.IsOn;
        };
        _navView.PaneFooter = pinToggle;

        _contentHost = new Grid();
        _navView.Content = _contentHost;

        Grid.SetRow(_navView, 1);
        _root.Children.Add(_navView);
        Content = _root;

        var state = new DevConsoleState { OnOverridesChanged = UpdateOverrideBadge };

        _views["overview"] = DevUi.WrapScroll(DevOverviewPage.Build(ctx, state, SelectTab));
        var (hwView, hwStop) = DevHardwarePage.Build(ctx);
        _stopHardwareLive = hwStop;
        _cleanupActions.Add(hwStop);
        _views["hardware"] = DevUi.WrapScroll(hwView);
        _views["capabilities"] = DevUi.WrapScroll(DevCapabilitiesPage.Build(ctx, state));
        _views["shell"] = DevUi.WrapScroll(DevShellPage.Build(ctx));
        _views["simulators"] = DevUi.WrapScroll(DevSimulatorsPage.Build(ctx));
        _views["localization"] = DevUi.WrapScroll(DevLocalizationPage.Build(ctx, this));
        _views["config"] = DevUi.WrapScroll(DevConfigUpdatesPage.Build(ctx));
        var (logsView, logsRefresh, logsStop) = DevLogsPage.Build(ctx, state);
        _refreshLogs = logsRefresh;
        _cleanupActions.Add(logsStop);
        _views["logs"] = logsView;

        foreach (var kv in _views)
        {
            kv.Value.Visibility = Visibility.Collapsed;
            _contentHost.Children.Add(kv.Value);
        }

        _navView.SelectionChanged += (_, args) =>
        {
            if (args.SelectedItem is NavigationViewItem item && item.Tag is string tag)
                ShowView(tag);
        };

        ApplyTheme();
        ThemeService.AppThemeChanged += ApplyTheme;
        _cleanupActions.Add(() => ThemeService.AppThemeChanged -= ApplyTheme);

        UpdateOverrideBadge();
        SelectTab(string.IsNullOrWhiteSpace(initialTab) ? "overview" : initialTab);

        Closed += (_, _) =>
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var action in _cleanupActions)
            {
                try { action(); } catch { /* ignore */ }
            }
            if (ReferenceEquals(_instance, this))
                _instance = null;
        };
    }

    private void ApplyTheme()
    {
        if (_disposed) return;
        bool isDark = ThemeService.ResolveAppIsDark(_ctx.UiPrefs.Current.AppTheme);
        ThemeService.ApplyToWindow(this, _root, _appWindow, isDark, updateTitleBarButtons: true);
    }

    public void SelectTab(string tag)
    {
        foreach (var obj in _navView.MenuItems)
        {
            if (obj is NavigationViewItem item && string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                _navView.SelectedItem = item;
                ShowView(tag);
                return;
            }
        }
        _navView.SelectedItem = _navView.MenuItems[0];
        ShowView("overview");
    }

    private void ShowView(string tag)
    {
        foreach (var kv in _views)
            kv.Value.Visibility = string.Equals(kv.Key, tag, StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed;

        if (!string.Equals(tag, "hardware", StringComparison.OrdinalIgnoreCase))
            _stopHardwareLive();

        if (string.Equals(tag, "logs", StringComparison.OrdinalIgnoreCase))
            _refreshLogs();
    }

    private void UpdateOverrideBadge()
    {
        int count = _ctx.UiPrefs.Current.CapabilityOverrides?.Count ?? 0;
        if (count > 0)
        {
            _overrideBadgeText.Text = $"{count} override{(count == 1 ? "" : "s")}";
            _overrideBadge.Visibility = Visibility.Visible;
        }
        else
        {
            _overrideBadge.Visibility = Visibility.Collapsed;
        }
    }
}

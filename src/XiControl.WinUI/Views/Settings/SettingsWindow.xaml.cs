using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.System;
using XiControl.Contracts;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;
using XiControl.WinUI.Views.Settings.Pages;
using XiControl.Wmi;

namespace XiControl.WinUI.Views.Settings;

/// <summary>
/// Native Windows 11 24H2 Settings shell (<c>MicaBackdrop</c>, clickable device header,
/// live <c>Find a setting</c> AutoSuggestBox, categorized NavigationView, Back stack &amp; BreadcrumbBar sub-pages).
/// </summary>
public sealed partial class SettingsWindow : Window
{
    private sealed record NavEntry(string Route, string LocKey, FluentColorIcon Icon, bool IsFooter = false, bool SeparatorBefore = false);

    private static readonly NavEntry[] SidebarItems =
    [
        new("home", "ext.nav.home", FluentColorIcon.Home),
        new("battery", "settings.tab.battery", FluentColorIcon.Battery, SeparatorBefore: true),
        new("perf", "settings.tab.perf", FluentColorIcon.Performance),
        new("display", "settings.tab.display", FluentColorIcon.Display),
        new("touchpad", "settings.tab.touchpad", FluentColorIcon.Touchpad),
        new("keys", "settings.tab.keys", FluentColorIcon.Keys),
        new("personalization", "ext.nav.personalization", FluentColorIcon.Personalization, SeparatorBefore: true),
        new("osd", "settings.tab.osd", FluentColorIcon.Osd),
        new("system", "ext.nav.system", FluentColorIcon.System),
        new("developer", "ext.nav.developer", FluentColorIcon.Developer, IsFooter: true),
        new("about", "settings.tab.about", FluentColorIcon.About, IsFooter: true),
    ];

    private readonly SettingsContext _ctx;
    private readonly AppWindow _appWindow;
    private readonly Stack<string> _history = new();

    private string _activeRoute = "home";
    private IDisposable? _activePageCleanup;
    private bool _homeCustomizeMode;
    private bool? _perfEditingAc;
    private bool? _displayEditingAc;
    private bool _suppressNav;
    private bool _allowRealClose;

    public bool IsWindowVisible { get; private set; }
    public string ActiveRoute => _activeRoute;
    public event Action? HiddenToTray;
    public event Action? ShownFromTray;

    public SettingsWindow(SettingsContext ctx)
    {
        _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
        InitializeComponent();

        _appWindow = WindowInterop.GetAppWindow(this);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        double scale = WindowInterop.GetDpiScale(this);
        _appWindow.Resize(new Windows.Graphics.SizeInt32((int)Math.Round(1080 * scale), (int)Math.Round(760 * scale)));
        if (_appWindow.Presenter is OverlappedPresenter op)
        {
            op.PreferredMinimumWidth = (int)Math.Round(480 * scale);
            op.PreferredMinimumHeight = (int)Math.Round(520 * scale);
        }
        RootGrid.SizeChanged += OnRootSizeChanged;

        string exeIcon = Path.Combine(AppContext.BaseDirectory, "Assets", "mi-manager.ico");
        if (!File.Exists(exeIcon))
            exeIcon = Path.Combine(AppContext.BaseDirectory, "MiManager.exe");
        if (File.Exists(exeIcon))
        {
            try { _appWindow.SetIcon(exeIcon); } catch { /* ignore */ }
        }
        DeviceBadgeIconPresenter.Content = FluentIcons.CreateRegularIcon(FluentRegularIcon.Laptop, 20);

        ApplyTheme();
        ThemeService.AppThemeChanged += ApplyTheme;
        _ctx.Store.Changed += OnStoreChanged;
        _ctx.UiPrefs.Changed += OnUiPrefsChanged;

        _appWindow.Closing += (_, e) =>
        {
            if (_allowRealClose) return;
            e.Cancel = true;
            HideToTray();
        };
        _appWindow.Changed += OnAppWindowChanged;

        PopulateNavigationItems();
        RefreshDeviceIdentity();
        RenderActivePage(preserveScroll: false, animateEntrance: false);
    }

    private void OnStoreChanged(BackendSnapshot snap, SnapshotChangeFlags flags)
    {
        if (_allowRealClose || !IsWindowVisible) return;
        if ((flags & (SnapshotChangeFlags.State | SnapshotChangeFlags.Capabilities)) != 0)
            RefreshDeviceIdentity();
    }

    public void ApplyTheme()
    {
        bool isDark = ThemeService.ResolveAppIsDark(_ctx.UiPrefs.Current.AppTheme);
        ThemeService.ApplyToWindow(this, RootGrid, _appWindow, isDark, updateTitleBarButtons: true);
    }

    public void ShowTab(string? tabKey = null)
    {
        ShownFromTray?.Invoke();
        ApplyTheme();
        RefreshDeviceIdentity();
        _ = _ctx.Backend.ExecuteAsync(new RefreshHardwareStateCommand(SyncCareFromFirmware: false));

        if (!string.IsNullOrEmpty(tabKey))
        {
            string route = MapLegacyKeyToRoute(tabKey);
            NavigateTo(route, pushHistory: false);
        }
        else
        {
            RenderActivePage(preserveScroll: false, animateEntrance: true);
        }

        IsWindowVisible = true;
        _appWindow.Show();
        Activate();
        WindowInterop.BringToFront(this);
    }

    public void Reveal()
    {
        if (!IsWindowVisible)
        {
            ShowTab();
            return;
        }
        ShownFromTray?.Invoke();
        ApplyTheme();
        RefreshDeviceIdentity();
        _ = _ctx.Backend.ExecuteAsync(new RefreshHardwareStateCommand(SyncCareFromFirmware: false));
        _appWindow.Show();
        Activate();
        WindowInterop.BringToFront(this);
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (_allowRealClose || !args.DidPresenterChange) return;
        if (sender.Presenter is OverlappedPresenter op)
        {
            bool minimized = op.State == OverlappedPresenterState.Minimized;
            if (minimized && IsWindowVisible)
            {
                // Pause active page polling/ALS timers while minimized to taskbar.
                IsWindowVisible = false;
                _activePageCleanup?.Dispose();
                _activePageCleanup = null;
            }
            else if (!minimized && !IsWindowVisible && sender.IsVisible)
            {
                IsWindowVisible = true;
                RefreshDeviceIdentity();
                _ = _ctx.Backend.ExecuteAsync(new RefreshHardwareStateCommand(SyncCareFromFirmware: false));
                RenderActivePage(preserveScroll: true, animateEntrance: false);
            }
        }
    }

    public void HideToTray()
    {
        _homeCustomizeMode = false;
        SettingsSearchBox.Text = "";
        SettingsSearchBox.ItemsSource = null;
        _activePageCleanup?.Dispose();
        _activePageCleanup = null;
        IsWindowVisible = false;
        _appWindow.Hide();
        HiddenToTray?.Invoke();
    }

    public void CloseForReclamation() => DisposeAndClose();

    public void CloseForShutdown() => DisposeAndClose();

    private void DisposeAndClose()
    {
        if (_allowRealClose) return;
        _allowRealClose = true;
        IsWindowVisible = false;
        _appWindow.Changed -= OnAppWindowChanged;
        ThemeService.AppThemeChanged -= ApplyTheme;
        _ctx.Store.Changed -= OnStoreChanged;
        _ctx.UiPrefs.Changed -= OnUiPrefsChanged;
        RootGrid.SizeChanged -= OnRootSizeChanged;
        _activePageCleanup?.Dispose();
        _activePageCleanup = null;
        PageContainer.Children.Clear();
        NavView.MenuItems.Clear();
        NavView.FooterMenuItems.Clear();
        _history.Clear();
        Close();
    }

    public void RefreshLocalization()
    {
        PopulateNavigationItems();
        RefreshDeviceIdentity();
        if (IsWindowVisible)
            RenderActivePage(preserveScroll: true, animateEntrance: false);
    }

    public void NavigateTo(string route, bool pushHistory = true)
    {
        string normalized = MapLegacyKeyToRoute(route);
        if (normalized == _activeRoute)
        {
            SelectNavItem(SidebarRouteFor(_activeRoute));
            RenderActivePage(preserveScroll: false, animateEntrance: false);
            return;
        }

        if (pushHistory)
            _history.Push(_activeRoute);

        if (normalized != "home")
            _homeCustomizeMode = false;

        _activeRoute = normalized;
        TitleBarBackButton.IsEnabled = _history.Count > 0;
        SelectNavItem(SidebarRouteFor(_activeRoute));
        CloseMinimalPaneIfNeeded();
        RenderActivePage(preserveScroll: false, animateEntrance: true);
    }

    private void NavigateBack()
    {
        if (_history.Count == 0) return;
        string prev = _history.Pop();
        if (prev != "home")
            _homeCustomizeMode = false;
        _activeRoute = prev;
        TitleBarBackButton.IsEnabled = _history.Count > 0;
        SelectNavItem(SidebarRouteFor(_activeRoute));
        CloseMinimalPaneIfNeeded();
        RenderActivePage(preserveScroll: false, animateEntrance: true);
    }

    private void CloseMinimalPaneIfNeeded()
    {
        if (NavView.DisplayMode == NavigationViewDisplayMode.Minimal && NavView.IsPaneOpen)
            NavView.IsPaneOpen = false;
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = e.NewSize.Width;
        PageContentBorder.Padding = w < 740
            ? new Thickness(16, 10, 16, 24)
            : new Thickness(38, 14, 38, 28);
    }

    private static string MapLegacyKeyToRoute(string key) => key switch
    {
        "settings.tab.general" or "general" => "home",
        "settings.tab.features" or "features" => "system",
        "settings.tab.battery" => "battery",
        "settings.tab.perf" => "perf",
        "settings.tab.display" => "display",
        "settings.tab.touchpad" => "touchpad",
        "settings.tab.keys" => "keys",
        "settings.tab.osd" => "osd",
        "settings.tab.drivers" => "drivers",
        "settings.tab.about" => "about",
        _ => key,
    };

    private string SidebarRouteFor(string route) => route switch
    {
        "drivers" => "system",
        "developer" when !_ctx.UiPrefs.Current.ShowDeveloperOptionsInSidebar => "about",
        _ => route,
    };

    private bool _lastShowDevInSidebar;

    private void OnUiPrefsChanged(UiPreferencesSnapshot next)
    {
        if (_allowRealClose || next.ShowDeveloperOptionsInSidebar == _lastShowDevInSidebar)
            return;
        _lastShowDevInSidebar = next.ShowDeveloperOptionsInSidebar;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_allowRealClose)
                PopulateNavigationItems();
        });
    }

    private void PopulateNavigationItems()
    {
        _lastShowDevInSidebar = _ctx.UiPrefs.Current.ShowDeveloperOptionsInSidebar;
        _suppressNav = true;
        Title = ForkLoc.T("ext.settings.title");
        WindowTitleText.Text = ForkLoc.T("ext.settings.title");
        SettingsSearchBox.PlaceholderText = ForkLoc.T("ext.nav.search");
        ToolTipService.SetToolTip(TitleBarBackButton, ForkLoc.T("ext.nav.back"));
        ToolTipService.SetToolTip(TitleBarPaneToggleButton, ForkLoc.T("ext.nav.menu"));

        NavView.MenuItems.Clear();
        NavView.FooterMenuItems.Clear();

        foreach (var entry in SidebarItems)
        {
            if (entry.Route == "developer" && !_ctx.UiPrefs.Current.ShowDeveloperOptionsInSidebar)
                continue;

            if (entry.SeparatorBefore && !entry.IsFooter)
                NavView.MenuItems.Add(new NavigationViewItemSeparator());

            var item = new NavigationViewItem
            {
                Content = ForkLoc.T(entry.LocKey),
                Tag = entry.Route,
                Icon = FluentIcons.CreateColorIcon(entry.Icon, 20),
            };

            if (entry.IsFooter) NavView.FooterMenuItems.Add(item);
            else NavView.MenuItems.Add(item);
        }

        SelectNavItem(SidebarRouteFor(_activeRoute));
        _suppressNav = false;
    }

    private void SelectNavItem(string sidebarRoute)
    {
        _suppressNav = true;
        NavigationViewItem? match = NavView.MenuItems
            .Concat(NavView.FooterMenuItems)
            .OfType<NavigationViewItem>()
            .FirstOrDefault(i => (string?)i.Tag == sidebarRoute);

        NavView.SelectedItem = match ?? NavView.MenuItems.OfType<NavigationViewItem>().FirstOrDefault();
        _suppressNav = false;
    }

    private void RefreshDeviceIdentity()
    {
        var snap = _ctx.Store.Current;
        if (!string.IsNullOrWhiteSpace(snap.Capabilities.DeviceModelLine))
            DeviceNameText.Text = snap.Capabilities.DeviceModelLine;

        string? modeStr = snap.State.ActivePerfMode is PerfMode m && PerfModeInfo.LocalizationKey(m) is string mk ? Loc.T(mk) : null;
        string? pctStr = snap.State.BatteryPercent is int p ? $"{p}%" : null;
        DeviceStatusText.Text = (modeStr, pctStr) switch
        {
            ({ } a, { } b) => $"{a} · {b}",
            ({ } a, null) => a,
            (null, { } b) => b,
            _ => ForkLoc.T("ext.status.ready"),
        };
    }

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_suppressNav) return;
        if (args.SelectedItem is NavigationViewItem item && item.Tag is string route)
        {
            if (route == _activeRoute && _activeRoute != "drivers" && !(_activeRoute == "developer" && !_ctx.UiPrefs.Current.ShowDeveloperOptionsInSidebar))
                return;

            _history.Push(_activeRoute);
            if (route != "home")
                _homeCustomizeMode = false;
            _activeRoute = route;
            TitleBarBackButton.IsEnabled = _history.Count > 0;
            CloseMinimalPaneIfNeeded();
            RenderActivePage(preserveScroll: false, animateEntrance: true);
        }
    }

    private void OnBackClicked(object sender, RoutedEventArgs e) => NavigateBack();

    private void OnPaneToggleClicked(object sender, RoutedEventArgs e) => NavView.IsPaneOpen = !NavView.IsPaneOpen;

    private void OnDeviceHeaderClicked(object sender, RoutedEventArgs e) => NavigateTo("about");

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Left &&
            (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0)
        {
            e.Handled = true;
            NavigateBack();
        }
    }

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;

        var hits = SettingsSearchIndex.Search(sender.Text);
        if (hits.Count == 0 && !string.IsNullOrWhiteSpace(sender.Text))
            sender.ItemsSource = new[] { new SettingsSearchIndex.SearchEntry("", "ext.nav.search.empty", "", "") };
        else
            sender.ItemsSource = hits;
    }

    private void OnSearchSuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is SettingsSearchIndex.SearchEntry entry && !string.IsNullOrEmpty(entry.PageKey))
        {
            NavigateTo(entry.PageKey);
            sender.Text = "";
        }
    }

    private void OnSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (args.ChosenSuggestion is SettingsSearchIndex.SearchEntry chosen && !string.IsNullOrEmpty(chosen.PageKey))
        {
            NavigateTo(chosen.PageKey);
            sender.Text = "";
            return;
        }
        var first = SettingsSearchIndex.Search(args.QueryText).FirstOrDefault();
        if (first is not null && !string.IsNullOrEmpty(first.PageKey))
        {
            NavigateTo(first.PageKey);
            sender.Text = "";
        }
    }

    private void OnBreadcrumbItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Index != 0) return;
        if (_activeRoute == "drivers")
            NavigateTo("system");
        else if (_activeRoute == "developer")
            NavigateTo("about");
    }

    private void RenderActivePage(bool preserveScroll, bool animateEntrance)
    {
        if (_allowRealClose) return;
        double oldOffset = preserveScroll ? PageScroller.VerticalOffset : 0;

        _activePageCleanup?.Dispose();
        _activePageCleanup = null;

        void Rebuild()
        {
            if (_allowRealClose || !IsWindowVisible) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_allowRealClose || !IsWindowVisible) return;
                RenderActivePage(preserveScroll: true, animateEntrance: false);
            });
        }
        void Navigate(string route)
        {
            if (_allowRealClose) return;
            NavigateTo(route);
        }

        if (_activeRoute == "drivers")
        {
            SubPageBreadcrumb.ItemsSource = new[] { ForkLoc.T("ext.nav.system"), Loc.T("settings.tab.drivers") };
            SubPageBreadcrumb.Visibility = Visibility.Visible;
        }
        else if (_activeRoute == "developer" && !_ctx.UiPrefs.Current.ShowDeveloperOptionsInSidebar)
        {
            SubPageBreadcrumb.ItemsSource = new[] { Loc.T("settings.tab.about"), "Developer Options" };
            SubPageBreadcrumb.Visibility = Visibility.Visible;
        }
        else
        {
            SubPageBreadcrumb.Visibility = Visibility.Collapsed;
        }

        SettingsPageView view = _activeRoute switch
        {
            "home" => HomePage.Build(_ctx, _homeCustomizeMode, on => _homeCustomizeMode = on, Navigate, Rebuild),
            "battery" => GeneralAndFeaturesPages.BuildBattery(this, _ctx, Rebuild),
            "perf" => PerfAndDisplayPages.BuildPerformance(_ctx, _perfEditingAc, ac => _perfEditingAc = ac, Rebuild),
            "display" => PerfAndDisplayPages.BuildDisplay(_ctx, _displayEditingAc, ac => _displayEditingAc = ac, Rebuild),
            "touchpad" => TouchpadAndKeysPages.BuildTouchpad(_ctx, Rebuild, this),
            "keys" => TouchpadAndKeysPages.BuildKeys(_ctx, Rebuild, this),
            "personalization" => GeneralAndFeaturesPages.BuildPersonalization(_ctx, Rebuild),
            "osd" => OsdSettingsPage.Build(_ctx),
            "system" => SystemHubPage.Build(_ctx, Navigate, Rebuild),
            "drivers" => DriversPage.Build(_ctx, Rebuild, showHeader: false),
            "developer" => DeveloperPage.Build(_ctx, Rebuild, PopulateNavigationItems),
            "about" => AboutPage.Build(_ctx, Rebuild, Navigate),
            _ => HomePage.Build(_ctx, _homeCustomizeMode, on => _homeCustomizeMode = on, Navigate, Rebuild),
        };

        _activePageCleanup = view.Cleanup;
        PageContainer.Children.Clear();
        PageContainer.Children.Add(view.Content);

        if (animateEntrance)
            PlayPageEntrance(PageContainer);

        if (preserveScroll && oldOffset > 0)
            DispatcherQueue.TryEnqueue(() => PageScroller.ChangeView(null, oldOffset, null, disableAnimation: true));
        else
            PageScroller.ChangeView(null, 0, null, disableAnimation: true);
    }

    private static void PlayPageEntrance(UIElement target)
    {
        if (target.RenderTransform is not CompositeTransform ct)
        {
            ct = new CompositeTransform();
            target.RenderTransform = ct;
        }
        ct.TranslateY = 12;
        target.Opacity = 0;

        var ease = new ExponentialEase { Exponent = 4.5, EasingMode = EasingMode.EaseOut };
        var sb = new Storyboard();

        var slide = new DoubleAnimation { From = 12, To = 0, Duration = new Duration(TimeSpan.FromMilliseconds(165)), EasingFunction = ease };
        Storyboard.SetTarget(slide, ct);
        Storyboard.SetTargetProperty(slide, "TranslateY");
        sb.Children.Add(slide);

        var fade = new DoubleAnimation { From = 0, To = 1, Duration = new Duration(TimeSpan.FromMilliseconds(125)), EasingFunction = ease };
        Storyboard.SetTarget(fade, target);
        Storyboard.SetTargetProperty(fade, "Opacity");
        sb.Children.Add(fade);

        sb.Begin();
    }
}

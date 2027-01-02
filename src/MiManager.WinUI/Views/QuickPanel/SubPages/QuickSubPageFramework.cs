using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MiManager.WinUI.Helpers;

namespace MiManager.WinUI.Views.QuickPanel.SubPages;

internal sealed class QuickSubPageContext
{
    private readonly Func<bool> _isCurrent;

    public QuickPanelPalette Palette { get; }
    public QuickPanelViewModel ViewModel { get; }
    public DispatcherQueue Dispatcher { get; }
    public Action<string> OpenSettingsRoute { get; }
    public Action HideAndLaunchQuickShare { get; }
    public CancellationToken SessionToken { get; }

    public QuickSubPageContext(
        QuickPanelPalette palette,
        QuickPanelViewModel viewModel,
        DispatcherQueue dispatcher,
        Action<string> openSettingsRoute,
        Action hideAndLaunchQuickShare,
        CancellationToken sessionToken,
        Func<bool> isCurrent)
    {
        Palette = palette;
        ViewModel = viewModel;
        Dispatcher = dispatcher;
        OpenSettingsRoute = openSettingsRoute;
        HideAndLaunchQuickShare = hideAndLaunchQuickShare;
        SessionToken = sessionToken;
        _isCurrent = isCurrent;
    }

    public bool IsSessionCurrent => !SessionToken.IsCancellationRequested && _isCurrent();

    /// <summary>Posts a UI continuation only if this sub-page navigation session is still active.</summary>
    public void EnqueueIfCurrent(Action action)
    {
        if (!IsSessionCurrent) return;
        Dispatcher.TryEnqueue(() =>
        {
            if (IsSessionCurrent)
                action();
        });
    }
}

internal sealed record QuickSubPageView(
    UIElement Content,
    Action UpdateInPlace,
    IDisposable Cleanup);

internal interface IQuickSubPage
{
    string Id { get; }
    string GetTitle(QuickPanelViewModel vm);
    bool IsAvailable(QuickPanelViewModel vm);
    string GetStructuralKey(QuickPanelViewModel vm);
    QuickSubPageView Build(QuickSubPageContext ctx);
}

internal sealed class QuickSubPageRegistry
{
    private readonly Dictionary<string, IQuickSubPage> _pages = new(StringComparer.OrdinalIgnoreCase);

    public QuickSubPageRegistry(IEnumerable<IQuickSubPage> pages)
    {
        foreach (var page in pages)
            _pages[page.Id] = page;
    }

    public IQuickSubPage? Find(string? subPageId) =>
        subPageId is not null && _pages.TryGetValue(subPageId, out var page) ? page : null;

    public bool IsAvailable(string? subPageId, QuickPanelViewModel vm) =>
        Find(subPageId)?.IsAvailable(vm) == true;
}

internal enum QuickSubPageSyncResult
{
    Inactive,
    ClosedUnavailable,
    Rebuilt,
    UpdatedInPlace,
}

internal sealed class QuickSubPageSessionHost
{
    private readonly QuickSubPageRegistry _registry;
    private readonly QuickPanelPalette _palette;
    private readonly QuickPanelViewModel _vm;
    private readonly DispatcherQueue _dispatcher;
    private readonly Action<string> _openSettingsRoute;
    private readonly Action _hideAndLaunchQuickShare;

    private IQuickSubPage? _activePage;
    private QuickSubPageView? _activeView;
    private CancellationTokenSource? _activeCts;
    private string? _activeStructuralKey;
    private int _sessionSeq;

    public string? ActiveId => _activePage?.Id;

    public QuickSubPageSessionHost(
        QuickSubPageRegistry registry,
        QuickPanelPalette palette,
        QuickPanelViewModel vm,
        DispatcherQueue dispatcher,
        Action<string> openSettingsRoute,
        Action hideAndLaunchQuickShare)
    {
        _registry = registry;
        _palette = palette;
        _vm = vm;
        _dispatcher = dispatcher;
        _openSettingsRoute = openSettingsRoute;
        _hideAndLaunchQuickShare = hideAndLaunchQuickShare;
    }

    public bool Build(string subPageId, StackPanel host)
    {
        DisposeActive(clearHost: host);

        var page = _registry.Find(subPageId);
        if (page is null || !page.IsAvailable(_vm))
            return false;

        int seq = Volatile.Read(ref _sessionSeq);
        var cts = new CancellationTokenSource();
        var ctx = new QuickSubPageContext(
            _palette,
            _vm,
            _dispatcher,
            _openSettingsRoute,
            _hideAndLaunchQuickShare,
            cts.Token,
            () => Volatile.Read(ref _sessionSeq) == seq && ReferenceEquals(_activePage, page));

        _activePage = page;
        _activeCts = cts;
        _activeStructuralKey = page.GetStructuralKey(_vm);

        var view = page.Build(ctx);
        _activeView = view;
        host.Children.Add(view.Content);
        return true;
    }

    public QuickSubPageSyncResult SyncActive(StackPanel host, bool forceRebuild = false)
    {
        var page = _activePage;
        if (page is null)
            return QuickSubPageSyncResult.Inactive;

        if (!page.IsAvailable(_vm))
        {
            DisposeActive(clearHost: host);
            return QuickSubPageSyncResult.ClosedUnavailable;
        }

        string nextKey = page.GetStructuralKey(_vm);
        if (forceRebuild || !string.Equals(nextKey, _activeStructuralKey, StringComparison.Ordinal))
        {
            return Build(page.Id, host)
                ? QuickSubPageSyncResult.Rebuilt
                : QuickSubPageSyncResult.ClosedUnavailable;
        }

        _activeView?.UpdateInPlace();
        return QuickSubPageSyncResult.UpdatedInPlace;
    }

    public void DisposeActive(StackPanel? clearHost = null)
    {
        Interlocked.Increment(ref _sessionSeq);
        _activePage = null;
        _activeStructuralKey = null;

        var cts = _activeCts;
        _activeCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
            cts.Dispose();
        }

        var view = _activeView;
        _activeView = null;
        view?.Cleanup.Dispose();

        clearHost?.Children.Clear();
    }
}

/// <summary>
/// Shared single-layer UI builders for Quick Settings sub-pages, enforcing uniform typography,
/// spacing, silent toggle syncing, auto-clearable error banners, and transparent nested chips.
/// </summary>
internal static class QuickSubPageUi
{
    public static readonly FontFamily BodyFont = new("Segoe UI Variable Text, Segoe UI");

    public static Border WrapCard(QuickPanelPalette palette, UIElement child) => new()
    {
        Padding = new Thickness(12, 10, 12, 10),
        CornerRadius = new CornerRadius(6),
        Background = palette.InactivePillBg,
        BorderBrush = palette.InactivePillBorder,
        BorderThickness = new Thickness(1),
        Child = child,
    };

    public static TextBlock SectionHeader(QuickPanelPalette palette, string text) => new()
    {
        Text = text,
        FontFamily = BodyFont,
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        Foreground = palette.SecondaryText,
    };

    public static TextBlock InfoCaption(QuickPanelPalette palette, string text) => new()
    {
        Text = text,
        FontFamily = BodyFont,
        FontSize = 11.5,
        Foreground = palette.SecondaryText,
        TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>
    /// Creates a standardized toggle card with a built-in <c>suppressSync</c> guard so programmatic
    /// state refreshes never fire <c>onUserToggled</c> back into the hardware backend.
    /// </summary>
    public static (Border Card, Action<bool, bool> SetState) ToggleRow(
        QuickPanelPalette palette,
        string title,
        bool initialValue,
        bool isEnabled,
        Action<bool> onUserToggled)
    {
        bool suppress = false;

        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            ColumnSpacing = 8,
        };

        var label = new TextBlock
        {
            Text = title,
            FontFamily = BodyFont,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = palette.PrimaryText,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        row.Children.Add(label);

        var toggle = new ToggleSwitch
        {
            IsOn = initialValue,
            IsEnabled = isEnabled,
            MinWidth = 0,
            OnContent = "",
            OffContent = "",
            VerticalAlignment = VerticalAlignment.Center,
        };
        toggle.Toggled += (_, _) =>
        {
            if (suppress) return;
            onUserToggled(toggle.IsOn);
        };
        AutomationProperties.SetName(toggle, title);
        Grid.SetColumn(toggle, 1);
        row.Children.Add(toggle);

        void SetState(bool isOn, bool enabled)
        {
            toggle.IsEnabled = enabled;
            if (toggle.IsOn == isOn) return;
            suppress = true;
            try { toggle.IsOn = isOn; }
            finally { suppress = false; }
        }

        return (WrapCard(palette, row), SetState);
    }

    /// <summary>
    /// Builds a single-layer card containing a responsive grid of chips whose inactive state is
    /// <c>Transparent</c> (separated by <see cref="QuickPanelPalette.SplitDivider"/>) to avoid nested fills.
    /// </summary>
    public static (Border Card, Action UpdateStates) ChipGrid<T>(
        QuickPanelPalette palette,
        string header,
        IReadOnlyList<T> items,
        Func<T, string> formatLabel,
        Func<T, bool> isSelected,
        Func<T, bool> isEnabled,
        Action<T> onPicked)
    {
        var wrap = new StackPanel { Spacing = 8 };
        wrap.Children.Add(SectionHeader(palette, header));

        var grid = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        int cols = Math.Min(3, Math.Max(1, items.Count));
        for (int c = 0; c < cols; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int rows = (int)Math.Ceiling(items.Count / (double)cols);
        for (int r = 0; r < rows; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var buttons = new List<(T Item, Button Btn)>(items.Count);

        void ApplyChipState(Button btn, bool active, bool enabled)
        {
            btn.IsEnabled = enabled;
            var fg = active ? palette.AccentForeground : palette.PrimaryText;
            btn.Background = active ? palette.Accent : palette.Transparent;
            btn.BorderBrush = active ? palette.AccentPillBorder : palette.SplitDivider;
            btn.Foreground = fg;
            if (btn.Content is TextBlock tb)
                tb.Foreground = fg;
            palette.ApplyPillButtonStates(btn, active, enabled);
            AutomationProperties.SetItemStatus(btn, active ? "Selected" : "");
        }

        void UpdateStates()
        {
            foreach (var (item, btn) in buttons)
                ApplyChipState(btn, isSelected(item), isEnabled(item));
        }

        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            string label = formatLabel(item);
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Height = 36,
                Padding = new Thickness(4, 0, 4, 0),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Content = new TextBlock
                {
                    Text = label,
                    FontFamily = BodyFont,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
            };
            QuickPanelMotion.AttachPressSquash(btn, 0.96f);
            ApplyChipState(btn, isSelected(item), isEnabled(item));
            btn.Click += (_, _) =>
            {
                onPicked(item);
                UpdateStates();
            };
            AutomationProperties.SetName(btn, $"{header} {label}");
            buttons.Add((item, btn));
            Grid.SetRow(btn, i / cols);
            Grid.SetColumn(btn, i % cols);
            grid.Children.Add(btn);
        }

        wrap.Children.Add(grid);
        return (WrapCard(palette, wrap), UpdateStates);
    }

    public static (Button Button, Action<bool, string?> UpdateState) RadioOptionRow(
        QuickPanelPalette palette,
        string name,
        string? subtitle,
        bool selected,
        Action onSelect)
    {
        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            ColumnSpacing = 8,
        };

        var txt = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        txt.Children.Add(new TextBlock
        {
            Text = name,
            FontFamily = BodyFont,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = palette.PrimaryText,
        });
        var subBlock = new TextBlock
        {
            Text = subtitle ?? "",
            FontFamily = BodyFont,
            FontSize = 11,
            Foreground = palette.SecondaryText,
            Visibility = string.IsNullOrWhiteSpace(subtitle) ? Visibility.Collapsed : Visibility.Visible,
        };
        txt.Children.Add(subBlock);
        row.Children.Add(txt);

        var check = new FontIcon
        {
            Glyph = "\uE73E",
            FontSize = 13,
            Foreground = palette.Accent,
            Visibility = selected ? Visibility.Visible : Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(check, 1);
        row.Children.Add(check);

        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 10, 12, 10),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Content = row,
        };
        QuickPanelMotion.AttachPressSquash(btn, 0.97f);

        void UpdateState(bool isSelected, string? nextSubtitle)
        {
            btn.Background = isSelected ? palette.AccentFill : palette.InactivePillBg;
            btn.BorderBrush = isSelected ? palette.Accent : palette.InactivePillBorder;
            check.Visibility = isSelected ? Visibility.Visible : Visibility.Collapsed;
            bool hasSub = !string.IsNullOrWhiteSpace(nextSubtitle);
            subBlock.Text = hasSub ? nextSubtitle! : "";
            subBlock.Visibility = hasSub ? Visibility.Visible : Visibility.Collapsed;
            palette.ApplyPillButtonStates(btn, active: false, isEnabled: true);
            AutomationProperties.SetItemStatus(btn, isSelected ? "Selected" : "");
        }

        UpdateState(selected, subtitle);
        btn.Click += (_, _) => onSelect();
        AutomationProperties.SetName(btn, name);
        return (btn, UpdateState);
    }

    public static (Border Card, Action<string> Show, Action Clear) ErrorBanner(QuickPanelPalette palette)
    {
        var text = new TextBlock
        {
            FontFamily = BodyFont,
            FontSize = 11.5,
            Foreground = palette.PrimaryText,
            TextWrapping = TextWrapping.Wrap,
        };
        var card = new Border
        {
            Visibility = Visibility.Collapsed,
            Padding = new Thickness(10, 8, 10, 8),
            CornerRadius = new CornerRadius(6),
            Background = palette.DangerFill,
            BorderBrush = palette.DangerBorder,
            BorderThickness = new Thickness(1),
            Child = text,
        };

        void Show(string message)
        {
            text.Text = message;
            card.Visibility = Visibility.Visible;
        }

        void Clear()
        {
            text.Text = "";
            card.Visibility = Visibility.Collapsed;
        }

        return (card, Show, Clear);
    }

    public static Button ActionButton(
        QuickPanelPalette palette,
        string label,
        FluentRegularIcon icon,
        Action onClick)
    {
        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 36,
            Margin = new Thickness(0, 4, 0, 0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Background = palette.Accent,
            BorderBrush = palette.AccentPillBorder,
            Foreground = palette.AccentForeground,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    FluentIcons.CreateRegularIcon(icon, 15, palette.AccentForeground),
                    new TextBlock
                    {
                        Text = label,
                        FontFamily = BodyFont,
                        FontSize = 12.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = palette.AccentForeground,
                    },
                },
            },
        };
        palette.ApplyPillButtonStates(btn, active: true, isEnabled: true);
        QuickPanelMotion.AttachPressSquash(btn, 0.965f);
        btn.Click += (_, _) => onClick();
        AutomationProperties.SetName(btn, label);
        return btn;
    }

    public static Button SettingsFooterButton(
        QuickPanelPalette palette,
        string label,
        string route,
        Action<string> openSettingsRoute)
    {
        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 8, 10, 8),
            CornerRadius = new CornerRadius(6),
            Background = palette.Transparent,
            BorderThickness = new Thickness(0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    FluentIcons.CreateRegularIcon(FluentRegularIcon.Settings, 14, palette.SecondaryText),
                    new TextBlock
                    {
                        Text = label,
                        FontFamily = BodyFont,
                        FontSize = 12,
                        Foreground = palette.PrimaryText,
                        Opacity = 0.9,
                    },
                },
            },
        };
        palette.ApplySubtleButtonStates(btn);
        btn.Click += (_, _) => openSettingsRoute(route);
        AutomationProperties.SetName(btn, label);
        return btn;
    }

    public sealed class ActionDisposable(Action onDispose) : IDisposable
    {
        private Action? _onDispose = onDispose;

        public void Dispose() => Interlocked.Exchange(ref _onDispose, null)?.Invoke();
    }
}

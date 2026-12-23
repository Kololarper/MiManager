using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using XiControl.Contracts;
using XiControl.Extensions;
using XiControl.Host;
using XiControl.Localization;
using XiControl.Services;
using XiControl.SystemIntegration;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Controls.Reorder;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;
using XiControl.Wmi;

namespace XiControl.WinUI.Views.Settings.Pages;

/// <summary>
/// Mi Manager 0.2.0 Windows 11 Settings <c>Home</c> dashboard:
/// - Live Device Hero Card (Mi Manager icon, live telemetry strip, mode/battery status, Quick Settings &amp; Monitor actions)
/// - Dynamic Contextual Recommendations based on device configuration and state
/// - Visual Drag-and-Drop Dashboard Customisation directly on cards (drag to reorder, × to remove, drag/click chips to add)
/// - Optional upstream Oksion/XiControl release &amp; update card
/// - Responsive 2-column to 1-column layout
/// </summary>
internal static class HomePage
{
    private sealed record CardMeta(string Id, string TitleKey, FluentRegularIcon Icon);

    private static readonly CardMeta[] AllCardCatalog =
    [
        new("recommendations", "ext.home.suggestions", FluentRegularIcon.Lightbulb),
        new("power_controls", "ext.home.power", FluentRegularIcon.Gauge),
        new("quick_links", "ext.home.recommended", FluentRegularIcon.Apps),
        new("personalization", "ext.home.personalize", FluentRegularIcon.PaintBrush),
        new("upstream_releases", "ext.home.system", FluentRegularIcon.ArrowSync),
    ];

    private static readonly string[] DefaultCardIds =
    [
        "recommendations",
        "power_controls",
        "quick_links",
        "personalization",
        "upstream_releases",
    ];

    private static Border BuildHomeDragGhost(string cardId, Windows.UI.Color accentColor, bool isDark)
    {
        var meta = AllCardCatalog.FirstOrDefault(c => c.Id == cardId);
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                FluentIcons.CreateRegularIcon(meta?.Icon ?? FluentRegularIcon.Apps, 15),
                new TextBlock
                {
                    Text = meta is not null ? ForkLoc.T(meta.TitleKey) : cardId,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };

        var ghost = new Border
        {
            Padding = new Thickness(14, 9, 16, 9),
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(242, 38, 38, 42)
                : Windows.UI.Color.FromArgb(246, 252, 252, 255)),
            BorderBrush = new SolidColorBrush(accentColor),
            BorderThickness = new Thickness(1.5),
            Opacity = 0.94,
            Child = row,
        };
        ghost.Measure(new Windows.Foundation.Size(340, 80));
        return ghost;
    }

    public static SettingsPageView Build(
        SettingsContext ctx,
        bool customizeMode,
        Action<bool> setCustomizeMode,
        Action<string> navigate,
        Action rebuild)
    {
        var uiPrefs = ctx.UiPrefs;
        var cleanupActions = new List<Action>();
        int disposed = 0;

        var rootGrid = new Grid();
        var stack = Win11Ui.CreatePageStack(ForkLoc.T("ext.nav.home"), showHeader: false);
        var dragOverlay = new Canvas { IsHitTestVisible = false };
        var bentoContainers = new List<Border>();

        void SyncCardSurfaces()
        {
            if (Volatile.Read(ref disposed) != 0) return;
            bool dark = ThemeService.ResolveAppIsDark(uiPrefs.Current.AppTheme);
            var bg = new SolidColorBrush(dark
                ? Windows.UI.Color.FromArgb(14, 255, 255, 255)
                : Windows.UI.Color.FromArgb(185, 255, 255, 255));
            var border = new SolidColorBrush(dark
                ? Windows.UI.Color.FromArgb(20, 255, 255, 255)
                : Windows.UI.Color.FromArgb(18, 0, 0, 0));

            foreach (var b in bentoContainers)
            {
                b.Background = bg;
                b.BorderBrush = border;
                b.BorderThickness = new Thickness(1);
            }
        }

        // Top Page Title Row + Customize Dashboard Button
        var titleGrid = new Grid
        {
            Margin = new Thickness(0, 0, 0, 10),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        titleGrid.Children.Add(new TextBlock
        {
            Text = ForkLoc.T("ext.nav.home"),
            FontSize = 28,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var custBtn = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    FluentIcons.CreateRegularIcon(customizeMode ? FluentRegularIcon.Checkmark : FluentRegularIcon.Edit, 14),
                    new TextBlock { Text = ForkLoc.T(customizeMode ? "ext.home.customize.done" : "ext.home.customize"), FontSize = 12.5 },
                },
            },
            VerticalAlignment = VerticalAlignment.Center,
        };
        custBtn.Click += (_, _) =>
        {
            setCustomizeMode(!customizeMode);
            rebuild();
        };
        Grid.SetColumn(custBtn, 1);
        titleGrid.Children.Add(custBtn);
        stack.Children.Add(titleGrid);

        // 1. Live Device Hero Banner
        var initialSnap = ctx.Store.Current;
        bool online = initialSnap.State.IsAcOnline;
        string heroBattText = initialSnap.State.BatteryPercent is int pct ? $"{pct}%" : "—";
        if (online) heroBattText += $" · {Loc.T("osd.charging")}";

        var quickBtn = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    FluentIcons.CreateRegularIcon(FluentRegularIcon.PanelBottom, 14),
                    new TextBlock { Text = ForkLoc.T("ext.home.quickpanel"), FontSize = 12.5 },
                },
            },
        };
        quickBtn.Click += (_, _) => ctx.Navigator.ToggleQuickPanel();

        var monitorBtn = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    FluentIcons.CreateRegularIcon(FluentRegularIcon.Pulse, 14),
                    new TextBlock { Text = ForkLoc.T("ext.home.monitor"), FontSize = 12.5 },
                },
            },
        };
        monitorBtn.Click += (_, _) => ctx.Navigator.ToggleMonitor();

        var heroActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        heroActions.Children.Add(quickBtn);
        heroActions.Children.Add(monitorBtn);

        var heroModelText = new TextBlock
        {
            Text = initialSnap.Capabilities.DeviceModelLine ?? "Xiaomi Laptop",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var heroSubText = new TextBlock
        {
            Text = initialSnap.Capabilities.BiosVersionLine is { } bios ? $"{bios}  ·  {heroBattText}" : heroBattText,
            FontSize = 12.5,
            Opacity = 0.78,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var heroTelemetryText = new TextBlock
        {
            Text = "CPU —  ·  RAM —  ·  PWR —  ·  TMP —",
            FontSize = 11.5,
            Opacity = 0.68,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "mi-manager.png");
        FrameworkElement heroBadge = File.Exists(iconPath)
            ? new Image { Source = new BitmapImage(new Uri(iconPath)), Width = 48, Height = 48 }
            : new Border
            {
                Width = 48,
                Height = 48,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(30, 0, 120, 212)),
                Child = FluentIcons.CreateRegularIcon(FluentRegularIcon.Laptop, 22),
            };

        var heroTextCol = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        heroTextCol.Children.Add(heroModelText);
        heroTextCol.Children.Add(heroSubText);
        heroTextCol.Children.Add(heroTelemetryText);

        var heroGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
            },
            ColumnSpacing = 16,
            RowSpacing = 10,
        };
        Grid.SetColumn(heroBadge, 0); Grid.SetRow(heroBadge, 0);
        Grid.SetColumn(heroTextCol, 1); Grid.SetRow(heroTextCol, 0);
        Grid.SetColumn(heroActions, 2); Grid.SetRow(heroActions, 0);
        heroGrid.Children.Add(heroBadge);
        heroGrid.Children.Add(heroTextCol);
        heroGrid.Children.Add(heroActions);

        var heroCard = new Border
        {
            Padding = new Thickness(20, 16, 20, 16),
            Margin = new Thickness(0, 0, 0, 10),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = heroGrid,
        };
        bentoContainers.Add(heroCard);
        stack.Children.Add(heroCard);

        // Live device telemetry updater via IHardwareBackend (ref-counted; drops to 0 Hz on HideToTray or navigation)
        _ = ctx.Backend.ExecuteAsync(new RefreshHardwareStateCommand(SyncCareFromFirmware: false));

        void ApplyHeroTelemetry(TelemetrySample snap)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            var cur = ctx.Store.Current;
            bool isOn = cur.State.IsAcOnline;
            string pStr = !float.IsNaN(snap.BatteryWatts) ? $"{MathF.Abs(snap.BatteryWatts):0.0}W" : "—";
            string cStr = !float.IsNaN(snap.CpuPercent) ? $"{Math.Clamp(snap.CpuPercent, 0, 100):0}%" : "—";
            string rStr = !float.IsNaN(snap.RamPercent) ? $"{Math.Clamp(snap.RamPercent, 0, 100):0}%" : "—";
            string tStr = !float.IsNaN(snap.TempCelsius) ? $"{MathF.Round(snap.TempCelsius):0}°C" : "—";
            int watts = isOn ? snap.AdapterWatts : 0;
            PerfMode? mode = cur.State.ActivePerfMode;

            stack.DispatcherQueue.TryEnqueue(() =>
            {
                if (Volatile.Read(ref disposed) != 0) return;
                try
                {
                    var latest = ctx.Store.Current;
                    var parts = new List<string>(3);
                    if (latest.Capabilities.BiosVersionLine is { } biosLine) parts.Add(biosLine);
                    if (mode is PerfMode pm && PerfModeInfo.LocalizationKey(pm) is string mk) parts.Add(Loc.T(mk));
                    string batt = latest.State.BatteryPercent is int pct2 ? $"{pct2}%" : "—";
                    if (isOn) batt += watts > 0 ? $" · {Loc.T("osd.charger.watts", watts)}" : $" · {Loc.T("osd.charging")}";
                    parts.Add(batt);
                    heroSubText.Text = string.Join("  ·  ", parts);
                    heroTelemetryText.Text = $"CPU {cStr}  ·  RAM {rStr}  ·  PWR {pStr}  ·  TMP {tStr}";
                }
                catch { /* page unloaded */ }
            });
        }

        var telemetrySubscription = ctx.Backend.SubscribeTelemetry(
            "HomePage",
            TelemetryFields.HomeDashboard,
            TimeSpan.FromMilliseconds(2000),
            ApplyHeroTelemetry);

        // 2. Active Card Order + Responsive Bento Grid + Pointer-Driven Drag Controller
        var activeCards = ResolveCardOrder(uiPrefs.Current);
        bool isDark = ThemeService.ResolveAppIsDark(uiPrefs.Current.AppTheme);
        var accentCol = ThemeService.GetWindowsAccentColor(isDark);

        var bentoCol0 = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        var bentoCol1 = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        int cardRows = Math.Max(1, activeCards.Count);
        var bento = new Grid
        {
            ColumnSpacing = 12,
            RowSpacing = 12,
            Background = new SolidColorBrush(Colors.Transparent),
            ColumnDefinitions = { bentoCol0, bentoCol1 },
        };
        for (int r = 0; r < cardRows; r++)
            bento.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var cardTargets = new List<(string Id, Border Visual)>();
        Border? customizeStrip = null;
        Border? insertBar = null;
        SolidColorBrush? accentBrush = null;
        SolidColorBrush? accentFill = null;
        SolidColorBrush? dangerBorderBrush = null;
        SolidColorBrush? dangerFillBrush = null;

        void RemoveInsertBar()
        {
            if (insertBar is not null)
            {
                dragOverlay.Children.Remove(insertBar);
                insertBar = null;
            }
        }

        CanvasReorderController? reorderCtrl = null;
        if (customizeMode)
        {
            reorderCtrl = new CanvasReorderController
            {
                OverlayCanvas = dragOverlay,
                TargetPaddingDip = 6.0,
                BuildGhost = id => BuildHomeDragGhost(id, accentCol, isDark),
                GetTargets = () => [.. cardTargets.Select(c => new CanvasReorderTarget(c.Id, c.Visual, SplitHorizontally: false))],
                GetRemoveZone = () => activeCards.Count > 1 ? customizeStrip : null,
                GetTailZone = () => bento,
                ApplyHoverVisuals = hit =>
                {
                    SyncCardSurfaces();
                    RemoveInsertBar();

                    accentBrush ??= new SolidColorBrush(accentCol);
                    accentFill ??= new SolidColorBrush(Windows.UI.Color.FromArgb(isDark ? (byte)28 : (byte)24, accentCol.R, accentCol.G, accentCol.B));
                    dangerBorderBrush ??= new SolidColorBrush(Windows.UI.Color.FromArgb(220, 224, 72, 72));
                    dangerFillBrush ??= new SolidColorBrush(Windows.UI.Color.FromArgb(isDark ? (byte)36 : (byte)26, 224, 72, 72));

                    if (hit.Kind == ReorderHitKind.RemoveZone && customizeStrip is not null)
                    {
                        customizeStrip.BorderBrush = dangerBorderBrush;
                        customizeStrip.BorderThickness = new Thickness(2);
                        customizeStrip.Background = dangerFillBrush;
                    }
                    else if (hit.Kind == ReorderHitKind.Target && hit.TargetId is { } dstId)
                    {
                        var match = cardTargets.FirstOrDefault(c => string.Equals(c.Id, dstId, StringComparison.OrdinalIgnoreCase));
                        if (match.Visual is not null)
                        {
                            match.Visual.BorderBrush = accentBrush;
                            match.Visual.BorderThickness = new Thickness(2);
                            match.Visual.Background = accentFill;
                        }

                        if (hit.TargetBounds.Width > 0)
                        {
                            insertBar = new Border
                            {
                                Width = hit.TargetBounds.Width,
                                Height = 3,
                                CornerRadius = new CornerRadius(1.5),
                                Background = accentBrush,
                            };
                            Canvas.SetLeft(insertBar, hit.TargetBounds.X);
                            Canvas.SetTop(insertBar, hit.InsertAfter ? hit.TargetBounds.Bottom + 3 : Math.Max(0, hit.TargetBounds.Y - 6));
                            dragOverlay.Children.Add(insertBar);
                        }
                    }
                    else if (hit.Kind == ReorderHitKind.TailZone && cardTargets.Count > 0 && reorderCtrl is not null)
                    {
                        var lastRect = reorderCtrl.GetBoundsInOverlay(cardTargets[^1].Visual);
                        if (lastRect.Width > 0)
                        {
                            insertBar = new Border
                            {
                                Width = lastRect.Width,
                                Height = 3,
                                CornerRadius = new CornerRadius(1.5),
                                Background = accentBrush,
                            };
                            Canvas.SetLeft(insertBar, lastRect.X);
                            Canvas.SetTop(insertBar, lastRect.Bottom + 4);
                            dragOverlay.Children.Add(insertBar);
                        }
                    }
                },
                CommitDrop = (srcId, isAdd, hit) =>
                {
                    if (CanvasReorderEngine.TryApplyDrop(activeCards, srcId, isAdd, hit, minRemainingCount: 1))
                    {
                        SaveCards(uiPrefs, activeCards);
                        rebuild();
                    }
                },
            };

            customizeStrip = BuildDragCustomizeStrip(uiPrefs, activeCards, rebuild, bentoContainers, isDark, reorderCtrl);
            stack.Children.Add(customizeStrip);
        }

        var renderedCards = new List<Border>();
        foreach (string cardId in activeCards)
        {
            (Border Box, UIElement? Shield) result = cardId switch
            {
                "recommendations" => BuildRecommendationsCard(ctx, navigate, rebuild, cardId, activeCards, customizeMode, () => Volatile.Read(ref disposed) != 0),
                "power_controls" => BuildPowerCard(ctx, navigate, rebuild, cardId, activeCards, customizeMode, cleanupActions, () => Volatile.Read(ref disposed) != 0),
                "quick_links" => BuildQuickLinksCard(navigate, rebuild, cardId, activeCards, uiPrefs, customizeMode),
                "personalization" => BuildPersonalizationCard(ctx, navigate, rebuild, cardId, activeCards, customizeMode),
                "upstream_releases" => BuildUpstreamUpdatesCard(ctx, navigate, rebuild, cardId, activeCards, customizeMode),
                _ => default,
            };
            if (result.Box is null) continue;

            if (customizeMode && reorderCtrl is not null)
            {
                cardTargets.Add((cardId, result.Box));
                reorderCtrl.Attach(result.Shield ?? result.Box, cardId, isAdd: false, visualToDim: result.Box);
            }

            bentoContainers.Add(result.Box);
            renderedCards.Add(result.Box);
            bento.Children.Add(result.Box);
        }
        stack.Children.Add(bento);

        bool? wasNarrow = null;
        void ApplyResponsiveLayout(double width)
        {
            if (width <= 1) return;
            bool narrow = width < 680;
            if (wasNarrow == narrow) return;
            wasNarrow = narrow;

            if (narrow)
            {
                Grid.SetRow(heroActions, 1);
                Grid.SetColumn(heroActions, 0);
                Grid.SetColumnSpan(heroActions, 3);
                heroActions.HorizontalAlignment = HorizontalAlignment.Left;

                bento.ColumnSpacing = 0;
                bentoCol1.Width = new GridLength(0);
                for (int i = 0; i < renderedCards.Count; i++)
                {
                    Grid.SetRow(renderedCards[i], i);
                    Grid.SetColumn(renderedCards[i], 0);
                }
            }
            else
            {
                Grid.SetRow(heroActions, 0);
                Grid.SetColumn(heroActions, 2);
                Grid.SetColumnSpan(heroActions, 1);
                heroActions.HorizontalAlignment = HorizontalAlignment.Right;

                bento.ColumnSpacing = 12;
                bentoCol1.Width = new GridLength(1, GridUnitType.Star);
                for (int i = 0; i < renderedCards.Count; i++)
                {
                    Grid.SetRow(renderedCards[i], i / 2);
                    Grid.SetColumn(renderedCards[i], i % 2);
                }
            }
        }
        stack.SizeChanged += (_, e) => ApplyResponsiveLayout(e.NewSize.Width);

        SyncCardSurfaces();
        void OnThemeChanged() => stack.DispatcherQueue.TryEnqueue(SyncCardSurfaces);
        ThemeService.AppThemeChanged += OnThemeChanged;

        var pageCleanup = new DisposableAction(() =>
        {
            Interlocked.Exchange(ref disposed, 1);
            ThemeService.AppThemeChanged -= OnThemeChanged;
            telemetrySubscription.Dispose();
            reorderCtrl?.Cancel();
            RemoveInsertBar();
            foreach (var actCleanup in cleanupActions)
            {
                try { actCleanup(); } catch { /* ignore */ }
            }
        });

        stack.Unloaded += (_, _) => pageCleanup.Dispose();

        rootGrid.Children.Add(stack);
        rootGrid.Children.Add(dragOverlay);
        return new SettingsPageView(rootGrid, pageCleanup);
    }

    private static Border BuildDragCustomizeStrip(
        UiPreferencesService uiPrefs,
        List<string> active,
        Action rebuild,
        List<Border> containers,
        bool isDark,
        CanvasReorderController? reorderCtrl)
    {
        var inner = new StackPanel { Spacing = 8 };

        var topRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            ColumnSpacing = 12,
        };
        topRow.Children.Add(new TextBlock
        {
            Text = ForkLoc.T("ext.home.drag.hint"),
            FontSize = 12.5,
            Opacity = 0.80,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var resetBtn = new Button { Content = ForkLoc.T("ext.home.reset"), FontSize = 12 };
        resetBtn.Click += (_, _) =>
        {
            SaveCards(uiPrefs, [.. DefaultCardIds]);
            rebuild();
        };
        Grid.SetColumn(resetBtn, 1);
        topRow.Children.Add(resetBtn);
        inner.Children.Add(topRow);

        var available = AllCardCatalog.Where(c => !active.Contains(c.Id, StringComparer.OrdinalIgnoreCase)).ToList();
        if (available.Count > 0)
        {
            var chipsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            chipsRow.Children.Add(new TextBlock
            {
                Text = ForkLoc.T("ext.home.cards.add") + ":",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.82,
            });
            var chipNormalBg = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(24, 255, 255, 255)
                : Windows.UI.Color.FromArgb(220, 255, 255, 255));
            var chipHoverBg = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(40, 255, 255, 255)
                : Windows.UI.Color.FromArgb(245, 244, 244, 248));
            var chipBorder = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(42, 255, 255, 255)
                : Windows.UI.Color.FromArgb(28, 0, 0, 0));

            foreach (var meta in available)
            {
                string id = meta.Id;
                var chip = new Border
                {
                    Padding = new Thickness(10, 6, 10, 6),
                    CornerRadius = new CornerRadius(5),
                    Background = chipNormalBg,
                    BorderBrush = chipBorder,
                    BorderThickness = new Thickness(1),
                    Child = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        Children =
                        {
                            FluentIcons.CreateRegularIcon(meta.Icon, 13),
                            new TextBlock { Text = "+ " + ForkLoc.T(meta.TitleKey), FontSize = 12 },
                        },
                    },
                };
                chip.PointerEntered += (_, _) => chip.Background = chipHoverBg;
                chip.PointerExited += (_, _) => chip.Background = chipNormalBg;

                reorderCtrl?.Attach(chip, id, isAdd: true, visualToDim: chip, onClickWithoutDrag: () =>
                {
                    if (!active.Contains(id, StringComparer.OrdinalIgnoreCase))
                    {
                        active.Add(id);
                        SaveCards(uiPrefs, active);
                        rebuild();
                    }
                });
                chipsRow.Children.Add(chip);
            }

            inner.Children.Add(new ScrollViewer
            {
                HorizontalScrollMode = ScrollMode.Enabled,
                VerticalScrollMode = ScrollMode.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = chipsRow,
            });
        }

        var box = new Border
        {
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, 0, 0, 10),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = inner,
        };
        containers.Add(box);
        return box;
    }

    private static List<string> ResolveCardOrder(UiPreferencesSnapshot prefs)
    {
        if (prefs.HomeCards is { Length: > 0 } saved)
        {
            var valid = new HashSet<string>(AllCardCatalog.Select(c => c.Id), StringComparer.OrdinalIgnoreCase);
            var list = saved.Where(id => valid.Contains(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (list.Count > 0) return list;
        }
        return [.. DefaultCardIds];
    }

    private static void SaveCards(UiPreferencesService uiPrefs, List<string> cards) =>
        uiPrefs.SetHomeCards(cards);

    private static (Border Box, UIElement? Shield) BuildRecommendationsCard(
        SettingsContext ctx, Action<string> navigate, Action rebuild,
        string cardId, List<string> activeCards,
        bool customizeMode, Func<bool> isDisposed)
    {
        var snap = ctx.Store.Current;
        var cfg = snap.Config;
        var st = snap.State;
        var prefs = ctx.UiPrefs.Current;
        bool online = st.IsAcOnline;

        bool miUnused = string.Equals(cfg.MiDoubleAction ?? "none", "none", StringComparison.OrdinalIgnoreCase)
            && string.Equals(cfg.MiHoldAction ?? "none", "none", StringComparison.OrdinalIgnoreCase);
        bool qpDefault = prefs.QuickPanelModules is null or { Length: 0 };

        var updateState = ctx.Updates.GetMiManagerState();
        var upd = updateState.Release;
        bool hasUpdate = updateState.Status == UpdateStatus.Available && upd is not null;

        RecommendationContext MakeContext(int? brightnessPct, bool autoStart) => new(
            ChargeCare: cfg.ChargeCareEnabled,
            CarePercent: cfg.CareLimitPercent,
            Online: online,
            BrightnessPercent: brightnessPct,
            BrightnessCapEnabled: cfg.BrightnessCapEnabled,
            EnergySaverEcoSync: cfg.EnergySaverEcoSync,
            CurrentMode: st.ActivePerfMode,
            AutoStart: autoStart,
            TouchpadFeature: cfg.TouchpadFeatureEnabled,
            TouchpadEdgeSliders: cfg.TouchpadEdgeSlidersEnabled,
            MiButtonUnused: miUnused,
            QuickPanelDefault: qpDefault,
            UpdateTag: hasUpdate ? upd!.Tag : null,
            UpdateUrl: hasUpdate ? upd!.Url : null);

        var itemsHost = new StackPanel { Spacing = 4 };
        string? renderedIdsKey = null;

        void PopulateRecommendations(RecommendationContext rctx)
        {
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var recommendations = ctx.UiPrefs.EvaluateRecommendations(rctx, nowMs);
            string nextKey = string.Join(",", recommendations.Select(r => r.Id)) + "|" + ctx.UiPrefs.HasActiveRecommendationDismissals(nowMs);
            if (nextKey == renderedIdsKey) return;
            renderedIdsKey = nextKey;

            itemsHost.Children.Clear();
            foreach (var rec in recommendations)
            {
                string title = rec.ActionKind == "url" && rctx.UpdateTag is not null
                    ? "Mi Manager " + rctx.UpdateTag
                    : ForkLoc.T(rec.TitleKey);
                string desc = rec.ActionKind == "url" && rctx.UpdateTag is not null
                    ? string.Format(ForkLoc.T(rec.DescKey), rctx.UpdateTag)
                    : ForkLoc.T(rec.DescKey);

                Action onClick = rec.ActionKind switch
                {
                    "enable_care" => () => { _ = ctx.Backend.ExecuteAsync(new ToggleChargeCareCommand()); rebuild(); },
                    "open_quicksettings" => () => ctx.Navigator.ToggleQuickPanel(),
                    "url" => () => { if (!string.IsNullOrEmpty(rec.Arg)) DesktopLaunchService.OpenUrl(rec.Arg); },
                    _ => () => { if (!string.IsNullOrEmpty(rec.Arg)) navigate(rec.Arg); },
                };

                var navCard = Win11Ui.NavCard(title, desc, MapRecommendationIcon(rec), onClick);

                var weekItem = new MenuFlyoutItem
                {
                    Text = ForkLoc.T("ext.home.rec.dismiss.week"),
                    Icon = FluentIcons.CreateRegularIcon(FluentRegularIcon.Clock, 16),
                };
                weekItem.Click += (_, _) =>
                {
                    ctx.UiPrefs.DismissRecommendationForOneWeek(rec.Id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                    rebuild();
                };

                var foreverItem = new MenuFlyoutItem
                {
                    Text = ForkLoc.T("ext.home.rec.dismiss.forever"),
                    Icon = FluentIcons.CreateRegularIcon(FluentRegularIcon.Dismiss, 16),
                };
                foreverItem.Click += (_, _) =>
                {
                    ctx.UiPrefs.DismissRecommendationPermanently(rec.Id);
                    rebuild();
                };

                var flyout = new MenuFlyout { Items = { weekItem, foreverItem } };
                var moreBtn = new Button
                {
                    Width = 30,
                    Height = 30,
                    Padding = new Thickness(0),
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(4),
                    VerticalAlignment = VerticalAlignment.Center,
                    Flyout = flyout,
                    Opacity = 0.68,
                    Content = FluentIcons.CreateRegularIcon(FluentRegularIcon.MoreHorizontal, 14),
                };
                ToolTipService.SetToolTip(moreBtn, ForkLoc.T("ext.home.rec.more"));

                var row = new Grid
                {
                    ColumnSpacing = 4,
                    ColumnDefinitions =
                    {
                        new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                        new ColumnDefinition { Width = GridLength.Auto },
                    },
                };
                Grid.SetColumn(navCard, 0);
                Grid.SetColumn(moreBtn, 1);
                row.Children.Add(navCard);
                row.Children.Add(moreBtn);
                itemsHost.Children.Add(row);
            }

            if (itemsHost.Children.Count == 0)
                itemsHost.Children.Add(Win11Ui.Caption(ForkLoc.T("ext.home.suggestions.allgood")));

            if (ctx.UiPrefs.HasActiveRecommendationDismissals(nowMs))
            {
                var resetBtn = new Button
                {
                    Content = ForkLoc.T("ext.home.rec.reset"),
                    FontSize = 11.5,
                    Padding = new Thickness(8, 3, 8, 3),
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Opacity = 0.78,
                    HorizontalAlignment = HorizontalAlignment.Right,
                };
                resetBtn.Click += (_, _) =>
                {
                    ctx.UiPrefs.ResetRecommendationDismissals();
                    rebuild();
                };
                itemsHost.Children.Add(resetBtn);
            }
        }

        PopulateRecommendations(MakeContext(st.ScreenBrightnessPercent, st.IsAutoStartEnabled));
        _ = isDisposed;

        return WrapBento(ForkLoc.T("ext.home.suggestions"), ForkLoc.T("ext.home.suggestions.desc"), FluentRegularIcon.Lightbulb,
            [itemsHost], cardId, activeCards, ctx.UiPrefs, rebuild, customizeMode);
    }

    private static FluentRegularIcon MapRecommendationIcon(RecommendationItem rec) => rec.Id switch
    {
        "care_enable" or "care_limit_ac" => FluentRegularIcon.BatteryCheckmark,
        "thermal_battery" => FluentRegularIcon.Gauge,
        "brightness_battery" => FluentRegularIcon.BrightnessHigh,
        "energy_saver_sync" => FluentRegularIcon.BatterySaver,
        "mi_button_setup" => FluentRegularIcon.Keyboard,
        "quick_settings_custom" => FluentRegularIcon.Settings,
        "touchpad_edges" => FluentRegularIcon.SlideSize,
        "autostart_enable" => FluentRegularIcon.Power,
        _ when rec.Id.StartsWith("update_", StringComparison.OrdinalIgnoreCase) => FluentRegularIcon.ArrowSync,
        _ => FluentRegularIcon.Lightbulb,
    };

    private static (Border Box, UIElement? Shield) BuildPowerCard(
        SettingsContext ctx, Action<string> navigate, Action rebuild,
        string cardId, List<string> activeCards,
        bool customizeMode, List<Action> cleanupActions, Func<bool> isDisposed)
    {
        var snap = ctx.Store.Current;
        var cfg = snap.Config;
        var visibleModes = snap.State.VisiblePerfModes;

        var modeCombo = new ComboBox { MinWidth = 144 };
        foreach (var m in visibleModes)
            modeCombo.Items.Add(Loc.T(PerfModeInfo.LocalizationKey(m) ?? "mode.auto"));

        bool suppressModeChange = false;
        if (snap.State.ActivePerfMode is PerfMode cachedMode)
        {
            int idx = visibleModes.IndexOf(cachedMode);
            if (idx >= 0) modeCombo.SelectedIndex = idx;
        }
        modeCombo.SelectionChanged += (_, _) =>
        {
            if (suppressModeChange || modeCombo.SelectedIndex < 0 || modeCombo.SelectedIndex >= visibleModes.Length) return;
            _ = ctx.Backend.ExecuteAsync(new SetPerfModeCommand(visibleModes[modeCombo.SelectedIndex]));
        };

        bool suppressCare = false;
        var careSwitch = Win11Ui.Switch(cfg.ChargeCareEnabled, on =>
        {
            if (!suppressCare && on != ctx.Store.Current.Config.ChargeCareEnabled)
                _ = ctx.Backend.ExecuteAsync(new SetChargeCareCommand(on));
        });
        bool suppressEs = false;
        var esSwitch = Win11Ui.Switch(snap.State.IsEnergySaverActive, on =>
        {
            if (!suppressEs)
                _ = ctx.Backend.ExecuteAsync(new SetEnergySaverCommand(on));
        });

        void OnStoreChanged(BackendSnapshot next, SnapshotChangeFlags flags)
        {
            if (isDisposed()) return;
            try
            {
                if (next.State.ActivePerfMode is PerfMode cur)
                {
                    suppressModeChange = true;
                    int idx = visibleModes.IndexOf(cur);
                    if (idx >= 0 && modeCombo.SelectedIndex != idx)
                        modeCombo.SelectedIndex = idx;
                    suppressModeChange = false;
                }
                suppressCare = true;
                if (careSwitch.Tag is Action<bool> setCare) setCare(next.Config.ChargeCareEnabled);
                else careSwitch.IsOn = next.Config.ChargeCareEnabled;
                suppressCare = false;

                suppressEs = true;
                if (esSwitch.Tag is Action<bool> setEs) setEs(next.State.IsEnergySaverActive);
                else esSwitch.IsOn = next.State.IsEnergySaverActive;
                suppressEs = false;
            }
            catch { /* unloaded */ }
            finally { suppressModeChange = false; suppressCare = false; suppressEs = false; }
        }
        ctx.Store.Changed += OnStoreChanged;
        cleanupActions.Add(() => ctx.Store.Changed -= OnStoreChanged);

        return WrapBento(ForkLoc.T("ext.home.power"), ForkLoc.T("ext.home.power.desc"), FluentRegularIcon.Gauge,
        [
            Win11Ui.Card(ForkLoc.T("ext.home.mode"), null, modeCombo, FluentRegularIcon.Gauge),
            Win11Ui.Card($"{ForkLoc.T("ext.home.care")} ({cfg.CareLimitPercent}%)", null, careSwitch, FluentRegularIcon.BatteryCheckmark),
            Win11Ui.Card(ForkLoc.T("ext.perf.energysaver.label"), null, esSwitch, FluentRegularIcon.BatterySaver),
            Win11Ui.NavCard(Loc.T("settings.tab.perf"), Loc.T("settings.perf.sub"), FluentRegularIcon.TopSpeed, () => navigate("perf")),
        ], cardId, activeCards, ctx.UiPrefs, rebuild, customizeMode);
    }

    private static (Border Box, UIElement? Shield) BuildQuickLinksCard(
        Action<string> navigate, Action rebuild,
        string cardId, List<string> activeCards, UiPreferencesService uiPrefs, bool customizeMode) =>
        WrapBento(ForkLoc.T("ext.home.recommended"), ForkLoc.T("ext.home.recommended.desc"), FluentRegularIcon.Apps,
        [
            Win11Ui.NavCard(Loc.T("settings.tab.battery"), Loc.T("settings.battery.care.limit"), FluentRegularIcon.BatteryCharge, () => navigate("battery")),
            Win11Ui.NavCard(Loc.T("settings.tab.display"), Loc.T("settings.bright.cap"), FluentRegularIcon.Laptop, () => navigate("display")),
            Win11Ui.NavCard(Loc.T("settings.tab.touchpad"), Loc.T("settings.touchpad.edges"), FluentRegularIcon.TapSingle, () => navigate("touchpad")),
            Win11Ui.NavCard(Loc.T("settings.tab.keys"), Loc.T("settings.keys.mi"), FluentRegularIcon.Keyboard, () => navigate("keys")),
        ], cardId, activeCards, uiPrefs, rebuild, customizeMode);

    private static (Border Box, UIElement? Shield) BuildPersonalizationCard(
        SettingsContext ctx, Action<string> navigate, Action rebuild,
        string cardId, List<string> activeCards, bool customizeMode)
    {
        var cfg = ctx.Store.Current.Config;
        var prefs = ctx.UiPrefs.Current;

        string[] appThemeValues = ["system", "dark", "light"];
        var appThemeCombo = new ComboBox { MinWidth = 144 };
        appThemeCombo.Items.Add(Loc.T("theme.system"));
        appThemeCombo.Items.Add(Loc.T("theme.dark"));
        appThemeCombo.Items.Add(Loc.T("theme.light"));
        int curAppTheme = Array.IndexOf(appThemeValues, (prefs.AppTheme ?? "system").ToLowerInvariant());
        appThemeCombo.SelectedIndex = curAppTheme < 0 ? 0 : curAppTheme;
        appThemeCombo.SelectionChanged += (_, _) =>
        {
            if (appThemeCombo.SelectedIndex >= 0)
            {
                ctx.UiPrefs.SetAppTheme(appThemeValues[appThemeCombo.SelectedIndex]);
                ThemeService.NotifyAppThemeChanged();
            }
        };

        string?[] flyoutThemeValues = [null, "light", "system"];
        var flyoutThemeCombo = new ComboBox { MinWidth = 144 };
        flyoutThemeCombo.Items.Add(Loc.T("theme.dark"));
        flyoutThemeCombo.Items.Add(Loc.T("theme.light"));
        flyoutThemeCombo.Items.Add(Loc.T("theme.system"));
        flyoutThemeCombo.SelectedIndex = Math.Max(0, Array.IndexOf(flyoutThemeValues, cfg.FlyoutTheme));
        flyoutThemeCombo.SelectionChanged += (_, _) =>
        {
            if (flyoutThemeCombo.SelectedIndex >= 0)
                _ = ctx.Backend.ExecuteAsync(new SetFlyoutThemeCommand(flyoutThemeValues[flyoutThemeCombo.SelectedIndex]));
        };

        return WrapBento(ForkLoc.T("ext.home.personalize"), ForkLoc.T("ext.home.personalize.desc"), FluentRegularIcon.PaintBrush,
        [
            Win11Ui.Card(ForkLoc.T("ext.settings.apptheme"), null, appThemeCombo, FluentRegularIcon.DarkTheme),
            Win11Ui.Card(Loc.T("settings.flyout.theme"), null, flyoutThemeCombo, FluentRegularIcon.Color),
            Win11Ui.NavCard(ForkLoc.T("ext.nav.personalization"), ForkLoc.T("ext.nav.personalization.sub"), FluentRegularIcon.Globe, () => navigate("personalization")),
        ], cardId, activeCards, ctx.UiPrefs, rebuild, customizeMode);
    }

    private static (Border Box, UIElement? Shield) BuildUpstreamUpdatesCard(
        SettingsContext ctx, Action<string> navigate, Action rebuild,
        string cardId, List<string> activeCards, bool customizeMode)
    {
        var upstreamState = ctx.Updates.GetUpstreamState();
        var upd = upstreamState.Release;
        var updStatus = upstreamState.Status;
        bool checking = updStatus == UpstreamReleaseStatus.Checking;
        bool hasRelease = updStatus == UpstreamReleaseStatus.Loaded && upd is not null;

        string updBadge = updStatus switch
        {
            UpstreamReleaseStatus.Loaded when upd is not null => upd.Tag,
            UpstreamReleaseStatus.Checking => "…",
            UpstreamReleaseStatus.Failed => Loc.T("settings.updates.failed"),
            _ => Loc.T("settings.about.updates"),
        };

        var checkBtn = new Button
        {
            Content = hasRelease
                ? Loc.T("settings.updates.open")
                : Loc.T("settings.updates.now"),
            IsEnabled = !checking,
        };
        checkBtn.Click += (_, _) =>
        {
            if (hasRelease && upd is not null)
                DesktopLaunchService.OpenUrl(upd.Url);
            else if (updStatus == UpstreamReleaseStatus.OfflineDisabled)
                DesktopLaunchService.OpenUrl("https://github.com/Oksion/XiControl/releases");
            else
            {
                _ = Task.Run(async () =>
                {
                    var task = ctx.Updates.CheckUpstreamReleaseAsync();
                    checkBtn.DispatcherQueue.TryEnqueue(() => rebuild());
                    await task.ConfigureAwait(false);
                    checkBtn.DispatcherQueue.TryEnqueue(() => rebuild());
                });
            }
        };

        string ver = typeof(HomePage).Assembly.GetName().Version is { } v
            ? (v.Revision > 0 ? v.ToString(4) : v.ToString(3))
            : "0.8.3";

        return WrapBento(ForkLoc.T("ext.home.system"), ForkLoc.T("ext.home.system.desc"), FluentRegularIcon.ArrowSync,
        [
            Win11Ui.Card("Oksion/XiControl", updBadge, checkBtn, FluentRegularIcon.ArrowSync),
            Win11Ui.NavCard(Loc.T("settings.tab.drivers"), Loc.T("settings.drivers.sub"), FluentRegularIcon.WrenchScrewdriver, () => navigate("drivers")),
            Win11Ui.NavCard(Loc.T("settings.tab.about"), $"Mi Manager {ver} · GPL-3.0", FluentRegularIcon.Info, () => navigate("about")),
        ], cardId, activeCards, ctx.UiPrefs, rebuild, customizeMode);
    }

    private static (Border Box, UIElement? Shield) WrapBento(
        string title, string subtitle, FluentRegularIcon bentoIcon, IEnumerable<UIElement> body,
        string cardId, List<string> activeCards, UiPreferencesService uiPrefs, Action rebuild, bool customizeMode)
    {
        var hdrGrid = new Grid
        {
            Margin = new Thickness(0, 0, 0, 10),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            ColumnSpacing = 12,
        };

        var icon = FluentIcons.CreateRegularIcon(bentoIcon, 20);
        hdrGrid.Children.Add(icon);

        var titleStack = new StackPanel
        {
            Spacing = 1,
            Children =
            {
                new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold },
                new TextBlock { Text = subtitle, FontSize = 12, Opacity = 0.70, TextWrapping = TextWrapping.Wrap },
            },
        };
        Grid.SetColumn(titleStack, 1);
        hdrGrid.Children.Add(titleStack);

        var inner = new StackPanel { Spacing = 4 };
        inner.Children.Add(hdrGrid);
        foreach (var el in body)
            inner.Children.Add(el);

        if (!customizeMode)
        {
            var standardBox = new Border
            {
                Padding = new Thickness(18, 16, 18, 16),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Child = inner,
            };
            return (standardBox, null);
        }

        var grip = FluentIcons.CreateRegularIcon(FluentRegularIcon.ReOrderDotsVertical, 16, opacity: 0.65);
        grip.Margin = new Thickness(0, 0, 32, 0);
        Grid.SetColumn(grip, 2);
        hdrGrid.Children.Add(grip);

        // Shield covers card body & header so inner toggles/combos never steal drag pointers;
        // rmBtn sits ABOVE the shield so clicking × always removes immediately.
        var shield = new Border { Background = new SolidColorBrush(Colors.Transparent) };
        var rmBtn = new Button
        {
            Width = 28,
            Height = 28,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -4, -4, 0),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            IsEnabled = activeCards.Count > 1,
            Content = FluentIcons.CreateRegularIcon(FluentRegularIcon.Dismiss, 12, opacity: activeCards.Count > 1 ? 0.85 : 0.3),
        };
        rmBtn.Click += (_, _) =>
        {
            if (activeCards.Count <= 1) return;
            activeCards.Remove(cardId);
            SaveCards(uiPrefs, activeCards);
            rebuild();
        };

        var cardGrid = new Grid();
        cardGrid.Children.Add(inner);
        cardGrid.Children.Add(shield);
        cardGrid.Children.Add(rmBtn);

        var editBox = new Border
        {
            Padding = new Thickness(18, 16, 18, 16),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = cardGrid,
        };
        return (editBox, shield);
    }
}

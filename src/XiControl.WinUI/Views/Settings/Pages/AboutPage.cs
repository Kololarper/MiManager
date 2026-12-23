using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.Services;
using XiControl.SystemIntegration;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Settings.Pages;

internal static class AboutPage
{
    private const string UpstreamRepoUrl = "https://github.com/Oksion/XiControl";
    private const string UpstreamLicenseUrl = "https://github.com/Oksion/XiControl/blob/main/LICENSE";
    private const string UpstreamReleasesUrl = "https://github.com/Oksion/XiControl/releases";

    public static UIElement Build(SettingsContext ctx, Action rebuild, Action<string>? navigate = null)
    {
        var caps = ctx.Store.Current.Capabilities;
        var stack = Win11Ui.CreatePageStack(Loc.T("settings.tab.about"), ForkLoc.T("ext.app.tagline"));

        // App Identity & Version Card
        string ver = AppVersion();
        var updateState = ctx.Updates.GetMiManagerState();
        var upd = updateState.Release;
        var status = updateState.Status;

        UIElement updateRight;
        string? updateNote = null;
        if (!ctx.Updates.IsMiManagerFeedConfigured)
        {
            updateRight = Win11Ui.ValueText(ForkLoc.T("ext.about.updates.unconfigured"));
        }
        else if (status == UpdateStatus.Available && upd is not null)
        {
            updateNote = Loc.T("settings.updates.available", upd.Tag);
            var openBtn = new Button { Content = Loc.T("settings.updates.open") };
            openBtn.Click += (_, _) => DesktopLaunchService.OpenUrl(upd.Url);
            updateRight = openBtn;
        }
        else
        {
            updateNote = status switch
            {
                UpdateStatus.DevBuild when upd is not null => Loc.T("settings.updates.dev", upd.Tag),
                UpdateStatus.UpToDate => Loc.T("settings.updates.uptodate"),
                UpdateStatus.Failed => Loc.T("settings.updates.failed"),
                _ => null,
            };
            var checkNow = new Button { Content = Loc.T("settings.updates.now") };
            checkNow.Click += (_, _) =>
            {
                _ = Task.Run(async () =>
                {
                    await ctx.Updates.CheckMiManagerUpdatesAsync(force: true).ConfigureAwait(false);
                    stack.DispatcherQueue.TryEnqueue(() => rebuild());
                });
            };
            updateRight = checkNow;
        }

        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "mi-manager.png");
        var versionCard = Win11Ui.Card(
            $"Mi Manager  {ver}",
            "GPL-3.0 · WinUI 3" + (updateNote is not null ? $"  ·  {updateNote}" : ""),
            updateRight,
            FluentRegularIcon.Info);
        if (File.Exists(iconPath))
            versionCard.SetCustomIcon(new Image { Source = new BitmapImage(new Uri(iconPath)), Width = 32, Height = 32 });
        stack.Children.Add(versionCard);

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
        noticesBtn.Click += (_, _) => OpenThirdPartyNotices();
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

    private static void OpenThirdPartyNotices()
    {
        string noticesPath = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.md");
        if (File.Exists(noticesPath))
        {
            DesktopLaunchService.OpenTextFile(noticesPath);
            return;
        }
        DesktopLaunchService.OpenUrl("https://github.com/microsoft/fluentui-system-icons/blob/main/LICENSE");
    }

    private static string AppVersion()
    {
        try { return FileVersionInfo.GetVersionInfo(Environment.ProcessPath!).ProductVersion?.Split('+')[0] ?? "0.8.3"; }
        catch { return "0.8.3"; }
    }
}

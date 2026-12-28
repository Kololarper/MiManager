using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using XiControl.Contracts;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.Services;
using XiControl.SystemIntegration;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Settings.Pages;

internal static class DriversPage
{
    private const string OemDocsUrl = "https://github.com/Oksion/XiControl/blob/main/docs/17-oem-services.md";
    private static readonly HashSet<string> QueriedOemServices = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object QueriedLock = new();

    public static SettingsPageView Build(SettingsContext ctx, Action rebuild, bool showHeader = true)
    {
        var stack = Win11Ui.CreatePageStack(Loc.T("settings.tab.drivers"), Loc.T("settings.drivers.sub"), showHeader);
        if (!showHeader)
            stack.Children.Add(Win11Ui.Caption(Loc.T("settings.drivers.sub")));

        var dq = stack.DispatcherQueue;
        int disposed = 0;

        stack.Children.Add(Win11Ui.Caption(ForkLoc.T("ext.drivers.privacy")));

        var r = ctx.Drivers.Current;
        bool running = r.Status == DriverCheckStatus.Running;
        var checkBtn = new Button
        {
            Content = Loc.T(running ? "settings.drivers.status.running" : "settings.drivers.check.btn"),
            IsEnabled = !running,
        };
        checkBtn.Click += (_, _) =>
        {
            _ = Task.Run(async () =>
            {
                await ctx.Drivers.CheckDriversAsync(ct => ctx.Backend.ReadFirmwareVersionsAsync(ct)).ConfigureAwait(false);
            });
        };
        var checkCard = Win11Ui.Card(Loc.T("settings.drivers.check"), FormatStatusText(r), checkBtn, FluentRegularIcon.WrenchScrewdriver);
        stack.Children.Add(checkCard);
        stack.Children.Add(Win11Ui.ExternalLinkCard(
            ForkLoc.T("ext.winsettings.update.title"),
            ForkLoc.T("ext.winsettings.update.desc"),
            FluentRegularIcon.ArrowSync,
            () => DesktopLaunchService.OpenWindowsSettings("ms-settings:windowsupdate")));

        // Xiaomi OEM Windows Services
        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.drivers.oem.group")));
        AddOemServiceCard(stack, ctx, rebuild, OemDriverCatalogService.DeviceServiceName, "ext.drivers.oem.");
        AddOemServiceCard(stack, ctx, rebuild, OemDriverCatalogService.BaseServiceName, "ext.drivers.oem.base.");

        var moreBtn = new Button { Content = Loc.T("settings.drivers.oem.more"), Margin = new Thickness(0, 6, 0, 8) };
        moreBtn.Click += (_, _) => DesktopLaunchService.OpenUrl(OemDocsUrl);
        stack.Children.Add(moreBtn);

        if (r.Status is DriverCheckStatus.Ok or DriverCheckStatus.NoMatch or DriverCheckStatus.NoCatalog
            || (r.Status == DriverCheckStatus.Running && r.CheckedAt != default))
        {
            AddDriverResults(stack, r);
        }

        string lastOemKey = FormatOemKey(ctx.Store.Current.State.OemServices);
        long lastRevision = ctx.Store.Current.Revision;

        void OnDriversChanged(DriverCheckResult next)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            dq.TryEnqueue(() =>
            {
                if (Volatile.Read(ref disposed) != 0) return;
                bool isRun = next.Status == DriverCheckStatus.Running;
                checkBtn.Content = Loc.T(isRun ? "settings.drivers.status.running" : "settings.drivers.check.btn");
                checkBtn.IsEnabled = !isRun;
                checkCard.SetDescription(FormatStatusText(next));
                if (next.Status is DriverCheckStatus.Ok or DriverCheckStatus.NoMatch or DriverCheckStatus.NoCatalog or DriverCheckStatus.Failed)
                    rebuild();
            });
        }

        void OnStoreChanged(BackendSnapshot next, SnapshotChangeFlags flags)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            if ((flags & (SnapshotChangeFlags.State | SnapshotChangeFlags.Capabilities)) == 0) return;
            dq.TryEnqueue(() =>
            {
                if (Volatile.Read(ref disposed) != 0) return;
                bool justConnected = lastRevision == 0 && next.Revision > 0;
                lastRevision = next.Revision;
                string oemKey = FormatOemKey(next.State.OemServices);
                bool becameConnected = next.Revision > 0 && next.State.OemServices.Length == 0 && !string.IsNullOrEmpty(lastOemKey);
                if (!string.Equals(oemKey, lastOemKey, StringComparison.Ordinal) || becameConnected)
                {
                    lastOemKey = oemKey;
                    rebuild();
                }
                else if (justConnected && next.State.OemServices.Length == 0)
                {
                    lock (QueriedLock) QueriedOemServices.Clear();
                    rebuild();
                }
            });
        }

        ctx.Drivers.Changed += OnDriversChanged;
        ctx.Store.Changed += OnStoreChanged;

        return new SettingsPageView(stack, new DisposableAction(() =>
        {
            Interlocked.Exchange(ref disposed, 1);
            ctx.Drivers.Changed -= OnDriversChanged;
            ctx.Store.Changed -= OnStoreChanged;
        }));

        static string FormatOemKey(System.Collections.Immutable.ImmutableArray<OemServiceSnapshot> list) =>
            string.Join("|", list.Select(s => $"{s.ServiceName}:{s.State}:{s.StartType}:{s.PendingTargetState}:{s.LastError}"));
    }

    internal static string FormatStatusText(DriverCheckResult r)
    {
        string at = r.CheckedAt == default ? "" : r.CheckedAt.ToString("t", CultureInfo.CurrentCulture);
        return r.Status switch
        {
            DriverCheckStatus.NotChecked => Loc.T("settings.drivers.status.never"),
            DriverCheckStatus.Running => Loc.T("settings.drivers.status.running"),
            DriverCheckStatus.Failed => Loc.T("settings.drivers.status.failed"),
            DriverCheckStatus.NoCatalog => Loc.T("settings.drivers.status.nocatalog", r.Product ?? "—"),
            DriverCheckStatus.NoMatch => Loc.T("settings.drivers.status.nomatch", r.Product ?? "—"),
            _ when r.Failed > 0 => Loc.T("settings.drivers.status.partial", at, r.Failed),
            _ => Loc.T("settings.drivers.status.done", at),
        };
    }

    private static void AddOemServiceCard(StackPanel stack, SettingsContext ctx, Action rebuild, string name, string prefix)
    {
        var cached = ctx.Store.Current.State.OemServices.FirstOrDefault(s =>
            string.Equals(s.ServiceName, name, StringComparison.OrdinalIgnoreCase));

        if (cached is null)
        {
            bool shouldQuery;
            lock (QueriedLock)
                shouldQuery = QueriedOemServices.Add(name);

            if (shouldQuery)
            {
                var dq = stack.DispatcherQueue;
                _ = Task.Run(async () =>
                {
                    var svc = await ctx.Backend.GetOemServiceAsync(name).ConfigureAwait(false);
                    if (svc.State == OemServiceState.Unknown)
                    {
                        lock (QueriedLock) QueriedOemServices.Remove(name);
                    }
                    else
                    {
                        dq.TryEnqueue(() => rebuild());
                    }
                });
            }
            cached = new OemServiceSnapshot(name, OemServiceState.Unknown, OemStartType.Unknown, null, null);
        }

        string desc;
        UIElement ctl;
        switch (cached.State)
        {
            case OemServiceState.NotInstalled:
                desc = ForkLoc.T(prefix + "missing");
                ctl = Win11Ui.ValueText(Loc.T("settings.drivers.oem.v.missing"));
                break;
            case OemServiceState.NoAccess:
                desc = Loc.T("settings.drivers.oem.noaccess");
                ctl = Win11Ui.ValueText(Loc.T("settings.drivers.oem.v.noaccess"));
                break;
            case OemServiceState.Unknown:
                desc = Loc.T("settings.drivers.oem.unknown");
                ctl = Win11Ui.ValueText(Loc.T("settings.drivers.oem.v.unknown"));
                break;
            case OemServiceState.Disabled:
                desc = ForkLoc.T(prefix + "off");
                ctl = TwoStepConfirmButton(Loc.T("settings.drivers.oem.enable"), Loc.T("settings.drivers.oem.enable.confirm"), () =>
                {
                    _ = ctx.Backend.ExecuteAsync(new SetOemServiceStateCommand(name, true));
                });
                break;
            default:
                string st = Loc.T(cached.State == OemServiceState.Running ? "settings.drivers.oem.state.running" : "settings.drivers.oem.state.stopped");
                string start = Loc.T(cached.StartType switch
                {
                    OemStartType.Auto => "settings.drivers.oem.start.auto",
                    OemStartType.DelayedAuto => "settings.drivers.oem.start.delayed",
                    OemStartType.Manual => "settings.drivers.oem.start.manual",
                    OemStartType.Disabled => "settings.drivers.oem.start.disabled",
                    _ => "settings.drivers.oem.start.unknown",
                });
                desc = $"{ForkLoc.T(prefix + "desc")}\n{Loc.T("settings.drivers.oem.status", st, start)}";
                ctl = TwoStepConfirmButton(Loc.T("settings.drivers.oem.disable"), Loc.T("settings.drivers.oem.disable.confirm"), () =>
                {
                    _ = ctx.Backend.ExecuteAsync(new SetOemServiceStateCommand(name, false));
                });
                break;
        }

        if (cached.PendingTargetState is { } on && cached.State is not (OemServiceState.NotInstalled or OemServiceState.NoAccess or OemServiceState.Unknown))
        {
            ctl = new Button
            {
                Content = Loc.T(on ? "settings.drivers.oem.busy.on" : "settings.drivers.oem.busy.off"),
                IsEnabled = false,
            };
        }

        stack.Children.Add(Win11Ui.Card("Xiaomi " + name, desc, ctl, FluentRegularIcon.Settings));
        if (cached.LastError == OemServiceResult.AccessDenied)
            stack.Children.Add(Win11Ui.Note(Loc.T("settings.drivers.oem.err.denied"), InfoBarSeverity.Error));
        else if (cached.LastError == OemServiceResult.Failed)
            stack.Children.Add(Win11Ui.Note(Loc.T("settings.drivers.oem.err.failed"), InfoBarSeverity.Error));
    }

    private static void AddDriverResults(StackPanel stack, DriverCheckResult r)
    {
        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.drivers.bios.group")));
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.drivers.bios.installed"), null, Win11Ui.ValueText(r.BiosCurrent ?? "—")));

        string offer = !r.BiosChecked ? Loc.T("settings.drivers.bios.unknown")
            : r.BiosOffer is { } b ? Loc.T("settings.drivers.bios.available", b.FileName)
            : Loc.T("settings.drivers.bios.none");
        stack.Children.Add(Win11Ui.Card(Loc.T("settings.drivers.bios.offer"), null, Win11Ui.ValueText(offer)));

        var offered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (r.BiosOffer is { } bios)
        {
            stack.Children.Add(Win11Ui.Note(ForkLoc.T("ext.drivers.bios.warn"), InfoBarSeverity.Warning));
            stack.Children.Add(Win11Ui.Card(Loc.T("settings.drivers.bios.package"), PackageText(bios), DownloadControl(bios, offered)));
        }

        if (r.Rows.Count == 0) return;
        var drivers = r.Rows.Where(x => !OemDriverCatalogService.IsFirmwareModule(x.Module)).ToList();

        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.drivers.updates.group")));
        var updates = drivers.Where(x => x.State == DriverState.Update).ToList();
        if (updates.Count == 0)
        {
            stack.Children.Add(Win11Ui.Note(Loc.T("settings.drivers.updates.none"), InfoBarSeverity.Success));
        }
        else
        {
            stack.Children.Add(Win11Ui.Note(ForkLoc.T("ext.drivers.updates.warn"), InfoBarSeverity.Warning));
            foreach (var u in updates)
            {
                string desc = Loc.T("settings.drivers.update.desc", u.Installed ?? "—", u.Catalog, PackageText(u.Package));
                stack.Children.Add(Win11Ui.Card(u.Device, desc, DownloadControl(u.Package, offered)));
            }
        }

        var firmware = r.Rows.Where(x => OemDriverCatalogService.IsFirmwareModule(x.Module)).ToList();
        if (firmware.Count > 0)
        {
            stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.drivers.firmware.group")));
            stack.Children.Add(Win11Ui.Note(ForkLoc.T("ext.drivers.firmware.warn"), InfoBarSeverity.Warning));
            foreach (var f in firmware)
            {
                string pkg = PackageText(f.Package);
                string verdict = f.State switch
                {
                    DriverState.Update => Loc.T("settings.drivers.update.desc", f.Installed ?? "—", f.Catalog, pkg),
                    DriverState.Same => Loc.T("settings.drivers.firmware.same", f.Catalog, pkg),
                    DriverState.Newer => Loc.T("settings.drivers.firmware.newer", f.Installed ?? "—", f.Catalog, pkg),
                    _ when f.Installed is { } cur => Loc.T("settings.drivers.firmware.side", cur, f.Catalog, pkg),
                    _ when f.Module == OemDriverCatalogService.PanelFirmwareModule => Loc.T("settings.drivers.firmware.unknown.panel", f.Catalog, pkg),
                    _ => Loc.T("settings.drivers.firmware.desc", f.Catalog, pkg),
                };
                if (f.Module == OemDriverCatalogService.TouchpadFirmwareModule &&
                    f.Catalog.Contains(OemDriverCatalogService.TouchpadPartSeparator, StringComparison.Ordinal))
                {
                    verdict += "\n" + Loc.T("settings.drivers.firmware.tp.parts");
                }

                UIElement right = f.State switch
                {
                    DriverState.Same => Win11Ui.ValueText(Loc.T("settings.drivers.firmware.v.same")),
                    DriverState.Newer => Win11Ui.ValueText(Loc.T("settings.drivers.firmware.v.newer")),
                    _ => DownloadControl(f.Package, offered),
                };
                stack.Children.Add(Win11Ui.Card(Loc.T("settings.drivers.firmware.title", ModuleName(f.Module)), verdict, right));
            }
        }

        stack.Children.Add(Win11Ui.SectionHeader(Loc.T("settings.drivers.summary.group")));
        foreach (var g in drivers.GroupBy(x => x.Module).OrderBy(g => ModuleName(g.Key), StringComparer.CurrentCulture))
        {
            var parts = new List<string>();
            int up = g.Count(x => x.State == DriverState.Update);
            int same = g.Count(x => x.State == DriverState.Same);
            int newer = g.Count(x => x.State == DriverState.Newer);
            if (up > 0) parts.Add(Loc.T("settings.drivers.summary.update", up));
            if (same > 0) parts.Add(Loc.T("settings.drivers.summary.same", same));
            if (newer > 0) parts.Add(Loc.T("settings.drivers.summary.newer", newer));
            var summaryText = Win11Ui.ValueText(string.Join(" · ", parts));
            if (up > 0 && Win11Ui.TryGetThemeBrush("AccentTextFillColorPrimaryBrush") is Microsoft.UI.Xaml.Media.Brush accentBrush)
                summaryText.Foreground = accentBrush;
            stack.Children.Add(Win11Ui.Card(ModuleName(g.Key), g.First().Device, summaryText));
        }
        if (drivers.Any(x => x.State == DriverState.Newer))
            stack.Children.Add(Win11Ui.Caption(Loc.T("settings.drivers.summary.note")));
    }

    private static UIElement DownloadControl(OemPackage? p, HashSet<string> offered)
    {
        if (p?.Url is not { } url)
            return Win11Ui.ValueText(Loc.T("settings.drivers.nolink"));
        if (!offered.Add(url))
            return Win11Ui.ValueText(Loc.T("settings.drivers.samepackage"));
        return TwoStepConfirmButton(Loc.T("settings.drivers.download"), Loc.T("settings.drivers.download.confirm"), () => DesktopLaunchService.OpenUrl(url));
    }

    private static Button TwoStepConfirmButton(string label, string confirmLabel, Action confirmed)
    {
        bool armed = false;
        var btn = new Button { Content = label };
        btn.Click += (_, _) =>
        {
            if (!armed)
            {
                armed = true;
                btn.Content = confirmLabel;
                return;
            }
            armed = false;
            btn.Content = label;
            confirmed();
        };
        btn.LostFocus += (_, _) =>
        {
            if (armed) { armed = false; btn.Content = label; }
        };
        return btn;
    }

    private static string ModuleName(string code)
    {
        string key = "settings.drivers.mod." + code;
        string name = Loc.T(key);
        return name == key ? code : name;
    }

    private static string PackageText(OemPackage? p) =>
        p is null ? "—" : Loc.T("settings.drivers.package", p.FileName, Math.Max(0.1, Math.Round(p.Size / 1048576.0, 1)));
}

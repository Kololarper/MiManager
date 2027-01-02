using System.Text.RegularExpressions;
using FluentAssertions;
using MiManager.Extensions;
using Xunit;

namespace MiManager.Tests;

public sealed class Phase3ArchitectureTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "MiManager.Core", "MiManager.Core.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root containing src/MiManager.Core/MiManager.Core.csproj.");
    }

    private static string StripComments(string source)
    {
        var withoutBlock = Regex.Replace(source, @"/\*[\s\S]*?\*/", " ");
        return Regex.Replace(withoutBlock, @"//[^\r\n]*", " ");
    }

    [Fact]
    public void CanvasReorderEngine_DragThreshold_RequiresSixDipMovement()
    {
        var start = new ReorderPoint(100, 100);

        CanvasReorderEngine.HasExceededDragThreshold(start, new ReorderPoint(100, 100)).Should().BeFalse();
        CanvasReorderEngine.HasExceededDragThreshold(start, new ReorderPoint(105.9, 100)).Should().BeFalse();
        CanvasReorderEngine.HasExceededDragThreshold(start, new ReorderPoint(103, 104)).Should().BeFalse(); // distance = 5

        CanvasReorderEngine.HasExceededDragThreshold(start, new ReorderPoint(106, 100)).Should().BeTrue();
        CanvasReorderEngine.HasExceededDragThreshold(start, new ReorderPoint(100, 106)).Should().BeTrue();
        CanvasReorderEngine.HasExceededDragThreshold(start, new ReorderPoint(104.5, 104.5)).Should().BeTrue();
    }

    [Fact]
    public void CanvasReorderEngine_EvaluateHitTest_HandlesHorizontalTiles_VerticalCards_SelfHover_RemoveZone_AndTail()
    {
        var targets = new[]
        {
            new ReorderTargetSlot("tileA", new ReorderRect(10, 10, 100, 60), SplitHorizontally: true),
            new ReorderTargetSlot("cardB", new ReorderRect(10, 90, 200, 80), SplitHorizontally: false),
        };
        var removeZone = new ReorderRect(0, 200, 300, 100);
        var tailZone = new ReorderRect(0, 0, 300, 195);

        // Horizontal split on compact tile
        var hitBeforeA = CanvasReorderEngine.EvaluateHitTest(new ReorderPoint(40, 40), "tileX", isAdd: false, targets, removeZone, tailZone);
        hitBeforeA.Kind.Should().Be(ReorderHitKind.Target);
        hitBeforeA.TargetId.Should().Be("tileA");
        hitBeforeA.InsertAfter.Should().BeFalse();

        var hitAfterA = CanvasReorderEngine.EvaluateHitTest(new ReorderPoint(80, 40), "tileX", isAdd: false, targets, removeZone, tailZone);
        hitAfterA.Kind.Should().Be(ReorderHitKind.Target);
        hitAfterA.TargetId.Should().Be("tileA");
        hitAfterA.InsertAfter.Should().BeTrue();

        // Hit-slop padding (4 DIPs outside bottom edge of tileA)
        var hitPadded = CanvasReorderEngine.EvaluateHitTest(new ReorderPoint(50, 73), "tileX", isAdd: false, targets, removeZone, tailZone, targetPaddingDip: 4.0);
        hitPadded.Kind.Should().Be(ReorderHitKind.Target);
        hitPadded.TargetId.Should().Be("tileA");

        // Vertical split on Bento card / block module
        var hitTopB = CanvasReorderEngine.EvaluateHitTest(new ReorderPoint(100, 110), "tileX", isAdd: false, targets, removeZone, tailZone);
        hitTopB.Kind.Should().Be(ReorderHitKind.Target);
        hitTopB.TargetId.Should().Be("cardB");
        hitTopB.InsertAfter.Should().BeFalse();

        var hitBottomB = CanvasReorderEngine.EvaluateHitTest(new ReorderPoint(100, 150), "tileX", isAdd: false, targets, removeZone, tailZone);
        hitBottomB.Kind.Should().Be(ReorderHitKind.Target);
        hitBottomB.TargetId.Should().Be("cardB");
        hitBottomB.InsertAfter.Should().BeTrue();

        // Self-hover must return None (NOT fall through to TailZone)
        var selfHit = CanvasReorderEngine.EvaluateHitTest(new ReorderPoint(50, 40), "TILEA", isAdd: false, targets, removeZone, tailZone);
        selfHit.Kind.Should().Be(ReorderHitKind.None);

        // Remove zone applies only to existing items (!isAdd)
        CanvasReorderEngine.EvaluateHitTest(new ReorderPoint(100, 240), "tileA", isAdd: false, targets, removeZone, tailZone)
            .Kind.Should().Be(ReorderHitKind.RemoveZone);
        CanvasReorderEngine.EvaluateHitTest(new ReorderPoint(100, 240), "newItem", isAdd: true, targets, removeZone, tailZone)
            .Kind.Should().Be(ReorderHitKind.None);

        // Tail zone fallback inside container outside targets
        CanvasReorderEngine.EvaluateHitTest(new ReorderPoint(250, 40), "tileX", isAdd: false, targets, removeZone, tailZone)
            .Kind.Should().Be(ReorderHitKind.TailZone);
    }

    [Fact]
    public void CanvasReorderEngine_TryApplyDrop_ReordersInsertsAppendsRemoves_AndPreservesMinimumOneItem()
    {
        // Forward reorder (move a after c)
        var list = new List<string> { "a", "b", "c", "d" };
        CanvasReorderEngine.TryApplyDrop(list, "a", isAdd: false, new ReorderHitDecision(ReorderHitKind.Target, "c", InsertAfter: true)).Should().BeTrue();
        list.Should().Equal("b", "c", "a", "d");

        // Backward reorder (move d before b)
        CanvasReorderEngine.TryApplyDrop(list, "d", isAdd: false, new ReorderHitDecision(ReorderHitKind.Target, "b", InsertAfter: false)).Should().BeTrue();
        list.Should().Equal("d", "b", "c", "a");

        // Add new item before c
        CanvasReorderEngine.TryApplyDrop(list, "x", isAdd: true, new ReorderHitDecision(ReorderHitKind.Target, "c", InsertAfter: false)).Should().BeTrue();
        list.Should().Equal("d", "b", "x", "c", "a");

        // Case-insensitive duplicate add rejected
        CanvasReorderEngine.TryApplyDrop(list, "X", isAdd: true, new ReorderHitDecision(ReorderHitKind.Target, "b", InsertAfter: false)).Should().BeFalse();
        CanvasReorderEngine.TryApplyDrop(list, "B", isAdd: true, new ReorderHitDecision(ReorderHitKind.TailZone)).Should().BeFalse();

        // Tail move & add
        CanvasReorderEngine.TryApplyDrop(list, "d", isAdd: false, new ReorderHitDecision(ReorderHitKind.TailZone)).Should().BeTrue();
        list.Should().Equal("b", "x", "c", "a", "d");
        CanvasReorderEngine.TryApplyDrop(list, "d", isAdd: false, new ReorderHitDecision(ReorderHitKind.TailZone)).Should().BeFalse();
        CanvasReorderEngine.TryApplyDrop(list, "z", isAdd: true, new ReorderHitDecision(ReorderHitKind.TailZone)).Should().BeTrue();
        list.Should().Equal("b", "x", "c", "a", "d", "z");

        // Remove down to minRemainingCount = 1, then refuse removing the last item
        var single = new List<string> { "only", "two" };
        CanvasReorderEngine.TryApplyDrop(single, "two", isAdd: false, new ReorderHitDecision(ReorderHitKind.RemoveZone), minRemainingCount: 1).Should().BeTrue();
        single.Should().Equal("only");
        CanvasReorderEngine.TryApplyDrop(single, "only", isAdd: false, new ReorderHitDecision(ReorderHitKind.RemoveZone), minRemainingCount: 1).Should().BeFalse();
        single.Should().Equal("only");
    }

    [Fact]
    public async Task IdleReclamationTimer_FiresAfterDelay_CancelsCleanlyOnWake_AndIsolatesGenerations()
    {
        int fired = 0;
        using var timer = new IdleReclamationTimer(TimeSpan.FromMilliseconds(150), () => Interlocked.Increment(ref fired));

        timer.IsArmed.Should().BeFalse();
        timer.Arm();
        timer.IsArmed.Should().BeTrue();
        await Task.Delay(30);
        timer.Cancel();
        timer.IsArmed.Should().BeFalse();

        await Task.Delay(220);
        Volatile.Read(ref fired).Should().Be(0);

        // Rapid Arm -> Cancel -> Arm fires exactly once for the latest generation.
        timer.Arm();
        timer.Cancel();
        timer.Arm();

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (DateTime.UtcNow < deadline && Volatile.Read(ref fired) == 0)
            await Task.Delay(10);

        await Task.Delay(100);
        Volatile.Read(ref fired).Should().Be(1);
        timer.IsArmed.Should().BeFalse();

        // Dispose prevents pending execution.
        timer.Arm();
        timer.Dispose();
        timer.IsArmed.Should().BeFalse();
        await Task.Delay(100);
        Volatile.Read(ref fired).Should().Be(1);
    }

    [Fact]
    public void QuickPanelMonolith_IsDecomposedIntoFourFocusedClasses_UsingSharedCanvasReorderController()
    {
        string root = FindRepoRoot();
        string qpDir = Path.Combine(root, "src", "MiManager.WinUI", "Views", "QuickPanel");
        string qpWindowPath = Path.Combine(qpDir, "QuickPanelWindow.xaml.cs");

        File.Exists(qpWindowPath).Should().BeTrue();
        File.Exists(Path.Combine(qpDir, "QuickPanelPalette.cs")).Should().BeTrue();
        File.Exists(Path.Combine(qpDir, "QuickPanelViewModel.cs")).Should().BeTrue();
        File.Exists(Path.Combine(qpDir, "QuickPanelModuleRenderer.cs")).Should().BeTrue();

        int qpWindowLines = File.ReadAllLines(qpWindowPath).Length;
        qpWindowLines.Should().BeLessThan(750);

        string qpWindowSrc = File.ReadAllText(qpWindowPath);
        qpWindowSrc.Should().Contain("CanvasReorderController");

        string homeSrc = File.ReadAllText(Path.Combine(root, "src", "MiManager.WinUI", "Views", "Settings", "Pages", "HomePage.cs"));
        homeSrc.Should().NotContain("class DragController");
    }

    [Fact]
    public void SettingsPages_SystemAndAboutMonolithIsSplit_AndGuiFeatureModulesHaveZeroSiblingCoupling()
    {
        string root = FindRepoRoot();
        string winUiDir = Path.Combine(root, "src", "MiManager.WinUI");
        string pagesDir = Path.Combine(winUiDir, "Views", "Settings", "Pages");

        File.Exists(Path.Combine(pagesDir, "SystemAndAboutPages.cs")).Should().BeFalse();
        File.Exists(Path.Combine(pagesDir, "GeneralAndFeaturesPages.cs")).Should().BeFalse();
        File.Exists(Path.Combine(pagesDir, "PerfAndDisplayPages.cs")).Should().BeFalse();
        File.Exists(Path.Combine(pagesDir, "TouchpadAndKeysPages.cs")).Should().BeFalse();
        File.Exists(Path.Combine(pagesDir, "PersonalizationPage.cs")).Should().BeTrue();
        File.Exists(Path.Combine(pagesDir, "BatteryPage.cs")).Should().BeTrue();
        File.Exists(Path.Combine(pagesDir, "PerformancePage.cs")).Should().BeTrue();
        File.Exists(Path.Combine(pagesDir, "DisplayPage.cs")).Should().BeTrue();
        File.Exists(Path.Combine(pagesDir, "TouchpadPage.cs")).Should().BeTrue();
        File.Exists(Path.Combine(pagesDir, "KeysPage.cs")).Should().BeTrue();
        File.Exists(Path.Combine(pagesDir, "SystemHubPage.cs")).Should().BeTrue();
        File.Exists(Path.Combine(pagesDir, "OsdSettingsPage.cs")).Should().BeTrue();
        File.Exists(Path.Combine(pagesDir, "DriversPage.cs")).Should().BeTrue();
        File.Exists(Path.Combine(pagesDir, "AboutPage.cs")).Should().BeTrue();

        // Confirm zero App.Shell static back-references remain anywhere in WinUI.
        var appShellViolations = new List<string>();
        foreach (string file in Directory.EnumerateFiles(winUiDir, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                continue;

            string code = StripComments(File.ReadAllText(file));
            if (Regex.IsMatch(code, @"\bApp\.Shell\b"))
                appShellViolations.Add(Path.GetRelativePath(winUiDir, file));
        }
        appShellViolations.Should().BeEmpty();

        // Confirm each GUI feature module has zero using imports of sibling feature modules.
        var modules = new (string Dir, string OwnNamespace)[]
        {
            (Path.Combine(winUiDir, "Tray"), "MiManager.WinUI.Tray"),
            (Path.Combine(winUiDir, "Views", "Osd"), "MiManager.WinUI.Views.Osd"),
            (Path.Combine(winUiDir, "Views", "QuickPanel"), "MiManager.WinUI.Views.QuickPanel"),
            (Path.Combine(winUiDir, "Views", "Monitor"), "MiManager.WinUI.Views.Monitor"),
            (Path.Combine(winUiDir, "Views", "Settings"), "MiManager.WinUI.Views.Settings"),
        };

        var siblingViolations = new List<string>();
        foreach (var (dir, ownNs) in modules)
        {
            var forbiddenNs = modules.Select(m => m.OwnNamespace).Where(ns => ns != ownNs).ToArray();
            foreach (string file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
            {
                string code = StripComments(File.ReadAllText(file));
                foreach (Match m in Regex.Matches(code, @"\busing\s+([A-Za-z0-9_.]+)\s*;"))
                {
                    string ns = m.Groups[1].Value;
                    if (forbiddenNs.Any(f => ns == f || ns.StartsWith(f + ".", StringComparison.Ordinal)))
                        siblingViolations.Add($"{Path.GetRelativePath(winUiDir, file)}: forbidden sibling using '{ns}'");
                }
            }
        }
        siblingViolations.Should().BeEmpty();
    }

    [Fact]
    public void WinUiShell_WiresSixtySecondSettingsWindowReclamation_GuardedByKeepAliveOsdWindow()
    {
        string root = FindRepoRoot();
        string shellSrc = File.ReadAllText(Path.Combine(root, "src", "MiManager.WinUI", "WinUiShell.cs"));
        string settingsSrc = File.ReadAllText(Path.Combine(root, "src", "MiManager.WinUI", "Views", "Settings", "SettingsWindow.xaml.cs"));

        shellSrc.Should().Contain("IdleReclamationTimer");
        shellSrc.Should().Contain("TimeSpan.FromSeconds(60)");
        shellSrc.Should().Contain("_osdManager is null");
        shellSrc.Should().Contain("CloseForReclamation()");
        shellSrc.Should().Contain("ClearColorSourceCache()");

        settingsSrc.Should().Contain("public void CloseForReclamation()");
        settingsSrc.Should().Contain("HiddenToTray");
        settingsSrc.Should().Contain("ShownFromTray");
    }
}

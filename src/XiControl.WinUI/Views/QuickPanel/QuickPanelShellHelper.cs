using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace XiControl.WinUI.Views.QuickPanel;

/// <summary>
/// Handles keyboard grid focus movement, <c>Ctrl+Arrow</c> module reordering, and
/// GPU-composited transitions between Quick Settings' Normal, Sub-Page, and Edit layers.
/// </summary>
internal static class QuickPanelShellHelper
{
    public static void AttachBoundsClip(params FrameworkElement[] elements)
    {
        foreach (var el in elements)
        {
            var captured = el;
            void UpdateClip() => captured.Clip = new RectangleGeometry
            {
                Rect = new Rect(0, 0, Math.Max(0, captured.ActualWidth), Math.Max(0, captured.ActualHeight)),
            };
            captured.SizeChanged += (_, _) => UpdateClip();
            captured.Loaded += (_, _) => UpdateClip();
        }
    }

    public static void ResetLayerInstant(UIElement el, bool visible)
    {
        el.Opacity = 1.0;
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(el, true);
        var vis = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(el);
        vis.StopAnimation("Opacity");
        vis.StopAnimation("Translation");
        vis.Properties.InsertVector3("Translation", System.Numerics.Vector3.Zero);
        vis.Opacity = visible ? 1f : 0f;
        el.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        el.IsHitTestVisible = visible;
    }

    public static void CrossSlideLayers(
        UIElement outgoing,
        UIElement incoming,
        float slideDistance,
        double durationMs,
        Func<bool> isStillCurrent,
        Action? onIncomingReady = null)
    {
        incoming.Opacity = 1.0;
        outgoing.Opacity = 1.0;
        incoming.Visibility = Visibility.Visible;
        incoming.IsHitTestVisible = false;
        outgoing.IsHitTestVisible = false;

        var outVis = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(outgoing);
        float outStartOp = outVis.Opacity > 0.01f ? Math.Clamp(outVis.Opacity, 0f, 1f) : 1f;

        QuickPanelMotion.AnimateSlideAndFade(
            outgoing, 0f, -slideDistance, outStartOp, 0f, durationMs, easeOut: true,
            onCompleted: () =>
            {
                if (!isStillCurrent()) return;
                outgoing.Visibility = Visibility.Collapsed;
            });

        QuickPanelMotion.AnimateSlideAndFade(
            incoming, slideDistance, 0f, 0f, 1f, durationMs, easeOut: true,
            onCompleted: () =>
            {
                if (!isStillCurrent()) return;
                incoming.IsHitTestVisible = true;
                onIncomingReady?.Invoke();
            });
    }

    /// <summary>
    /// Fades out the outgoing layer completely, applies an optional atomic resize while hidden
    /// (preventing single-frame layer twitch and double-vision overlap), then fades in the incoming layer.
    /// </summary>
    public static void FadeSwitchLayers(
        UIElement outgoing,
        UIElement incoming,
        Action applyResizeAndResetScroll,
        Func<bool> isStillCurrent,
        double outMs = 85,
        double inMs = 135)
    {
        incoming.Opacity = 1.0;
        outgoing.Opacity = 1.0;
        incoming.Visibility = Visibility.Collapsed;
        incoming.IsHitTestVisible = false;
        outgoing.IsHitTestVisible = false;

        var outVis = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(outgoing);
        float outStartOp = outVis.Opacity > 0.01f ? Math.Clamp(outVis.Opacity, 0f, 1f) : 1f;

        QuickPanelMotion.AnimateSlideAndFade(
            outgoing, 0f, 0f, outStartOp, 0f, outMs, easeOut: false,
            onCompleted: () =>
            {
                if (!isStillCurrent()) return;
                outgoing.Visibility = Visibility.Collapsed;

                var inVis = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(incoming);
                inVis.StopAnimation("Opacity");
                inVis.Opacity = 0f;
                incoming.Visibility = Visibility.Visible;
                applyResizeAndResetScroll();

                QuickPanelMotion.AnimateSlideAndFade(
                    incoming, 0f, 0f, 0f, 1f, inMs, easeOut: true,
                    onCompleted: () =>
                    {
                        if (!isStillCurrent()) return;
                        incoming.IsHitTestVisible = true;
                    });
            });
    }

    public static bool TryReorderFocusedModule(
        XamlRoot? xamlRoot,
        VirtualKey key,
        QuickPanelViewModel vm,
        QuickPanelModuleRenderer renderer,
        Action rebuildAndMorph)
    {
        if (xamlRoot is null || FocusManager.GetFocusedElement(xamlRoot) is not FrameworkElement focused)
            return false;
        if (focused.Tag is not string modId || string.IsNullOrEmpty(modId))
            return false;

        var ids = vm.GetEnabledModuleIds();
        int idx = ids.FindIndex(id => string.Equals(id, modId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return false;

        int delta = DeltaForArrow(key);
        int nextIdx = Math.Clamp(idx + delta, 0, ids.Count - 1);
        if (nextIdx == idx) return false;

        ids.RemoveAt(idx);
        ids.Insert(nextIdx, modId);
        vm.SaveEnabledModuleIds(ids);
        rebuildAndMorph();
        renderer.FocusModule(modId);
        return true;
    }

    public static bool TryMoveFocusInGrid(
        XamlRoot? xamlRoot,
        VirtualKey key,
        QuickPanelViewModel vm,
        QuickPanelModuleRenderer renderer)
    {
        if (xamlRoot is null || FocusManager.GetFocusedElement(xamlRoot) is not FrameworkElement focused)
            return false;
        if (focused.Tag is not string modId || string.IsNullOrEmpty(modId))
            return false;

        var ids = vm.GetEnabledModuleIds();
        int idx = ids.FindIndex(id => string.Equals(id, modId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return false;

        var def = QuickSettingsModules.Find(modId);
        if (def is null || def.Kind != QuickModuleKind.Toggle)
            return false;

        int targetIdx = idx + DeltaForArrow(key);
        if (targetIdx < 0 || targetIdx >= ids.Count) return false;
        return renderer.FocusModule(ids[targetIdx]);
    }

    public static void UpdateSubPageChrome(
        Microsoft.UI.Xaml.Controls.TextBlock titleText,
        Microsoft.UI.Xaml.Controls.Button backButton,
        string title,
        Microsoft.UI.Xaml.Media.Brush foreground)
    {
        titleText.Text = title;
        titleText.Foreground = foreground;
        string backTip = XiControl.Extensions.ForkLoc.T("ext.nav.back");
        Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(backButton, backTip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(backButton, backTip);
    }

    public static bool SyncActiveSubPage(
        string subPageId,
        SubPages.QuickPanelSubPages subPages,
        QuickPanelViewModel vm,
        QuickPanelPalette palette,
        Microsoft.UI.Xaml.Controls.TextBlock titleText,
        Microsoft.UI.Xaml.Controls.Button backButton,
        Microsoft.UI.Xaml.Controls.ScrollViewer scroller,
        Microsoft.UI.Xaml.Controls.StackPanel host,
        bool forceRebuild,
        bool preserveScroll,
        Func<bool> isStillCurrent,
        Action updateFooter)
    {
        double oldOffset = preserveScroll ? scroller.VerticalOffset : 0;
        UpdateSubPageChrome(titleText, backButton, subPages.GetTitle(subPageId, vm), palette.PrimaryText);
        var result = subPages.SyncActive(host, forceRebuild);
        if (result == SubPages.QuickSubPageSyncResult.ClosedUnavailable)
            return false;
        if (result == SubPages.QuickSubPageSyncResult.Rebuilt && preserveScroll && oldOffset > 0)
        {
            scroller.DispatcherQueue.TryEnqueue(() =>
            {
                if (isStillCurrent())
                    scroller.ChangeView(null, oldOffset, null, disableAnimation: true);
            });
        }
        updateFooter();
        return true;
    }

    private static int DeltaForArrow(VirtualKey key) => key switch
    {
        VirtualKey.Left => -1,
        VirtualKey.Right => 1,
        VirtualKey.Up => -3,
        VirtualKey.Down => 3,
        _ => 0,
    };
}

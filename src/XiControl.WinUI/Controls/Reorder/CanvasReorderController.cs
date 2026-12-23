using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using XiControl.Extensions;

namespace XiControl.WinUI.Controls.Reorder;

internal readonly record struct CanvasReorderTarget(string Id, FrameworkElement BoundsElement, bool SplitHorizontally);

/// <summary>
/// Shared pointer-capture drag-and-drop reorder controller used by both Quick Settings
/// edit mode and the Settings Homepage Bento dashboard customisation surface.
/// All hit-test math and list mutation rules delegate to <see cref="CanvasReorderEngine"/>.
/// </summary>
internal sealed class CanvasReorderController
{
    public required Canvas OverlayCanvas { get; init; }
    public double TargetPaddingDip { get; init; } = 4.0;
    public Func<bool>? IsDragAllowed { get; init; }
    public required Func<string, FrameworkElement> BuildGhost { get; init; }
    public required Func<IReadOnlyList<CanvasReorderTarget>> GetTargets { get; init; }
    public Func<FrameworkElement?>? GetTargetsContainer { get; init; }
    public Func<FrameworkElement?>? GetRemoveZone { get; init; }
    public Func<FrameworkElement?>? GetTailZone { get; init; }
    public Action<ReorderHitDecision>? ApplyHoverVisuals { get; init; }
    public required Action<string, bool, ReorderHitDecision> CommitDrop { get; init; }

    private string? _srcId;
    private bool _srcIsAdd;
    private UIElement? _srcVisual;
    private UIElement? _captureEl;
    private ReorderPoint _startPt;
    private bool _dragActive;
    private FrameworkElement? _ghost;
    private ReorderHitDecision _lastHit = ReorderHitDecision.None;

    public bool IsDragging => _dragActive;
    public long LastDragEndedTick { get; private set; }

    public void Attach(
        UIElement captureTarget,
        string itemId,
        bool isAdd,
        UIElement visualToDim,
        Action? onClickWithoutDrag = null)
    {
        captureTarget.PointerPressed += (_, e) =>
        {
            if (IsDragAllowed?.Invoke() == false) return;
            var pt = e.GetCurrentPoint(OverlayCanvas);
            if (!pt.Properties.IsLeftButtonPressed) return;

            Cancel();
            _srcId = itemId;
            _srcIsAdd = isAdd;
            _srcVisual = visualToDim;
            _captureEl = captureTarget;
            _startPt = new ReorderPoint(pt.Position.X, pt.Position.Y);
            _dragActive = false;
            captureTarget.CapturePointer(e.Pointer);
            e.Handled = true;
        };

        captureTarget.PointerMoved += (_, e) =>
        {
            if (_captureEl != captureTarget || _srcId is null) return;
            var p = e.GetCurrentPoint(OverlayCanvas).Position;
            var cur = new ReorderPoint(p.X, p.Y);

            if (!_dragActive)
            {
                if (!CanvasReorderEngine.HasExceededDragThreshold(_startPt, cur))
                    return;

                _dragActive = true;
                if (_srcVisual is not null)
                    _srcVisual.Opacity = 0.35;

                _ghost = BuildGhost(itemId);
                OverlayCanvas.Children.Add(_ghost);
            }

            if (_ghost is not null)
            {
                double gw = _ghost.DesiredSize.Width > 0 ? _ghost.DesiredSize.Width : 160;
                double gh = _ghost.DesiredSize.Height > 0 ? _ghost.DesiredSize.Height : 38;
                Canvas.SetLeft(_ghost, cur.X - gw * 0.5);
                Canvas.SetTop(_ghost, cur.Y - gh * 0.5);
            }

            UpdateHitTest(cur);
            e.Handled = true;
        };

        captureTarget.PointerReleased += (_, e) =>
        {
            if (_captureEl != captureTarget) return;

            bool wasActive = _dragActive;
            string? srcId = _srcId;
            bool srcIsAdd = _srcIsAdd;
            ReorderHitDecision hit = _lastHit;

            // Clear capture element BEFORE releasing so PointerCaptureLost doesn't double-clean after commit.
            _captureEl = null;
            try { captureTarget.ReleasePointerCapture(e.Pointer); } catch { /* ignore */ }
            Cancel();

            if (!wasActive)
            {
                onClickWithoutDrag?.Invoke();
                return;
            }

            if (srcId is not null && IsDragAllowed?.Invoke() != false)
            {
                CommitDrop(srcId, srcIsAdd, hit);
                e.Handled = true;
            }
        };

        captureTarget.PointerCaptureLost += (_, _) =>
        {
            if (_captureEl == captureTarget)
                Cancel();
        };
    }

    public ReorderRect GetBoundsInOverlay(FrameworkElement el)
    {
        var pt = el.TransformToVisual(OverlayCanvas).TransformPoint(new Windows.Foundation.Point(0, 0));
        return new ReorderRect(pt.X, pt.Y, el.ActualWidth, el.ActualHeight);
    }

    public void Cancel()
    {
        if (_captureEl is not null)
        {
            var el = _captureEl;
            _captureEl = null;
            try { el.ReleasePointerCaptures(); } catch { /* ignore */ }
        }
        if (_srcVisual is not null)
        {
            _srcVisual.Opacity = 1.0;
            _srcVisual = null;
        }
        if (_ghost is not null)
        {
            OverlayCanvas.Children.Remove(_ghost);
            _ghost = null;
        }
        if (_dragActive)
            LastDragEndedTick = Environment.TickCount64;

        _srcId = null;
        _srcIsAdd = false;
        _dragActive = false;
        _lastHit = ReorderHitDecision.None;
        ApplyHoverVisuals?.Invoke(ReorderHitDecision.None);
    }

    private void UpdateHitTest(ReorderPoint cursor)
    {
        if (_srcId is null) return;

        ReorderRect? removeRect = null;
        if (GetRemoveZone?.Invoke() is { } remEl)
            removeRect = GetBoundsInOverlay(remEl);

        ReorderRect? targetsContainerRect = null;
        if (GetTargetsContainer?.Invoke() is { } containerEl)
            targetsContainerRect = GetBoundsInOverlay(containerEl);

        ReorderRect? tailRect = null;
        if (GetTailZone?.Invoke() is { } tailEl)
            tailRect = GetBoundsInOverlay(tailEl);

        var rawTargets = GetTargets();
        var slots = new ReorderTargetSlot[rawTargets.Count];
        for (int i = 0; i < rawTargets.Count; i++)
        {
            var t = rawTargets[i];
            slots[i] = new ReorderTargetSlot(t.Id, GetBoundsInOverlay(t.BoundsElement), t.SplitHorizontally);
        }

        var nextHit = CanvasReorderEngine.EvaluateHitTest(
            cursor,
            _srcId,
            _srcIsAdd,
            slots,
            removeRect,
            tailRect,
            TargetPaddingDip,
            targetsContainerRect);

        if (nextHit == _lastHit)
            return;

        _lastHit = nextHit;
        ApplyHoverVisuals?.Invoke(nextHit);
    }
}

using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using MiManager.Extensions;

namespace MiManager.WinUI.Controls.Reorder;

internal readonly record struct CanvasReorderTarget(
    string Id,
    FrameworkElement BoundsElement,
    bool SplitHorizontally,
    FrameworkElement? VisualElement = null);

/// <summary>
/// GPU-composited Windows 11-style drag-and-drop reorder controller shared by
/// Quick Settings (both Edit mode and Normal-mode long-press direct drag) and the Settings Homepage Bento dashboard.
/// - Drives sibling displacements and settle glide via <see cref="SpringVector3NaturalMotionAnimation"/> off the UI thread.
/// - Lifts a pixel-exact <see cref="RenderTargetBitmap"/> capture of the real full tile onto <see cref="OverlayCanvas"/>.
/// - Supports optional <see cref="LongPressDelayMs"/> so clickable tiles toggle on tap and lift on hold (Win11 24H2 behavior).
/// - Uses sticky nearest-slot hysteresis while properly cancelling stale dwell timers when returning over the source slot.
/// </summary>
internal sealed class CanvasReorderController
{
    private const double DwellDelayMs = 115;
    private const float LiftScale = 1.04f;
    private const float LiftDurationMs = 120f;
    private const float SettleDurationMs = 155f;

    public required Canvas OverlayCanvas { get; init; }
    public double TargetPaddingDip { get; init; } = 4.0;
    public double ColGapDip { get; init; } = 10.0;
    public double RowGapDip { get; init; } = 12.0;
    public double SectionGapDip { get; init; } = 12.0;
    public double LongPressDelayMs { get; init; }
    public Func<bool>? IsDragAllowed { get; init; }
    public required Func<string, FrameworkElement> BuildGhost { get; init; }
    public required Func<IReadOnlyList<CanvasReorderTarget>> GetTargets { get; init; }
    public Func<FrameworkElement?>? GetTargetsContainer { get; init; }
    public Func<FrameworkElement?>? GetViewportClipElement { get; init; }
    public Func<FrameworkElement?>? GetRemoveZone { get; init; }
    public Func<FrameworkElement?>? GetTailZone { get; init; }
    public Func<string, (bool IsCompact, double HeightDip)>? GetAddItemSize { get; init; }
    public Action<ReorderHitDecision>? ApplyHoverVisuals { get; init; }
    public Action? OnDragEnded { get; init; }
    public required Action<string, bool, ReorderHitDecision> CommitDrop { get; init; }

    private string? _srcId;
    private bool _srcIsAdd;
    private FrameworkElement? _srcVisual;
    private UIElement? _captureEl;
    private Pointer? _pendingPointer;
    private ReorderPoint _startPt;
    private ReorderPoint _lastPt;
    private double _grabOffsetX;
    private double _grabOffsetY;
    private double _ghostW;
    private double _ghostH;
    private bool _dragActive;
    private bool _settling;
    private bool _pendingLongPress;
    private int _dragSeq;
    private FrameworkElement? _floatingVisual;
    private ReorderHitDecision _lastHit = ReorderHitDecision.None;
    private ReorderHitDecision _stickySlotHit = ReorderHitDecision.None;
    private ReorderHitDecision _pendingDwellHit = ReorderHitDecision.None;
    private DispatcherQueueTimer? _dwellTimer;
    private DispatcherQueueTimer? _longPressTimer;
    private CompositionScopedBatch? _settleBatch;

    private IReadOnlyList<CanvasReorderTarget>? _restTargets;
    private ReorderTargetSlot[]? _restSlots;
    private readonly List<Visual> _animatedSiblingVisuals = [];

    public bool IsDragging => _dragActive || _settling;
    public long LastDragEndedTick { get; private set; }
    public bool WasRecentDrag(long windowMs = 280) =>
        _dragActive || _settling || (LastDragEndedTick > 0 && Environment.TickCount64 - LastDragEndedTick < windowMs);

    public void Attach(
        UIElement captureTarget,
        string itemId,
        bool isAdd,
        UIElement visualToDim,
        Action? onClickWithoutDrag = null,
        bool handledEventsToo = false)
    {
        void OnPressed(object sender, PointerRoutedEventArgs e)
        {
            if (_settling || IsDragAllowed?.Invoke() == false) return;
            var pt = e.GetCurrentPoint(OverlayCanvas);
            if (!pt.Properties.IsLeftButtonPressed) return;

            Cancel();
            _srcId = itemId;
            _srcIsAdd = isAdd;
            _srcVisual = visualToDim as FrameworkElement;
            _captureEl = captureTarget;
            _pendingPointer = e.Pointer;
            _startPt = _lastPt = new ReorderPoint(pt.Position.X, pt.Position.Y);
            _dragActive = false;

            if (LongPressDelayMs > 0 && !isAdd)
            {
                _pendingLongPress = true;
                EnsureLongPressTimer();
                _longPressTimer!.Interval = TimeSpan.FromMilliseconds(LongPressDelayMs);
                _longPressTimer.Stop();
                _longPressTimer.Start();
            }
            else
            {
                _pendingLongPress = false;
                try { captureTarget.CapturePointer(e.Pointer); } catch { /* ignore */ }
                e.Handled = true;
            }
        }

        void OnMoved(object sender, PointerRoutedEventArgs e)
        {
            if (_captureEl != captureTarget || _srcId is null) return;
            var p = e.GetCurrentPoint(OverlayCanvas).Position;
            var cur = new ReorderPoint(p.X, p.Y);
            _lastPt = cur;

            if (_pendingLongPress && !_dragActive)
            {
                if (CanvasReorderEngine.HasExceededDragThreshold(_startPt, cur))
                    Cancel();
                return;
            }

            if (!_dragActive)
            {
                if (!CanvasReorderEngine.HasExceededDragThreshold(_startPt, cur))
                    return;

                BeginDrag(itemId, isAdd, cur);
            }

            PositionFloatingVisual(cur);
            UpdateHitTest(cur);
            e.Handled = true;
        }

        void OnReleased(object sender, PointerRoutedEventArgs e)
        {
            if (_captureEl != captureTarget) return;

            bool wasActive = _dragActive;
            bool wasLongPressPending = _pendingLongPress;
            string? srcId = _srcId;
            bool srcIsAdd = _srcIsAdd;
            ReorderHitDecision hit = _lastHit.Kind != ReorderHitKind.None ? _lastHit : _stickySlotHit;
            FrameworkElement? floating = _floatingVisual;
            var restTargets = _restTargets;
            var restSlots = _restSlots;
            int seq = _dragSeq;

            _pendingLongPress = false;
            StopLongPressTimer();
            _pendingPointer = null;
            _captureEl = null;
            if (!wasLongPressPending)
            {
                try { captureTarget.ReleasePointerCapture(e.Pointer); } catch { /* ignore */ }
            }

            if (!wasActive)
            {
                Cancel();
                if (!wasLongPressPending)
                    onClickWithoutDrag?.Invoke();
                return;
            }

            if (srcId is null || IsDragAllowed?.Invoke() == false)
            {
                Cancel();
                return;
            }

            if (!srcIsAdd && floating is not null && hit.Kind != ReorderHitKind.RemoveZone
                && restTargets is not null && restSlots is not null)
            {
                var (toLeft, toTop) = ComputeSettlePosition(srcId, hit, restTargets, restSlots);
                BeginSettleAndCommit(seq, floating, toLeft, toTop, () =>
                {
                    if (seq != _dragSeq) return;
                    ResetAllState();
                    CommitDrop(srcId, srcIsAdd, hit);
                });
                e.Handled = true;
                return;
            }

            Cancel();
            CommitDrop(srcId, srcIsAdd, hit);
            e.Handled = true;
        }

        void OnCanceledOrLost(object sender, PointerRoutedEventArgs e)
        {
            if (_captureEl == captureTarget)
                Cancel();
        }

        if (handledEventsToo)
        {
            captureTarget.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPressed), handledEventsToo: true);
            captureTarget.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnMoved), handledEventsToo: true);
            captureTarget.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnReleased), handledEventsToo: true);
            captureTarget.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(OnCanceledOrLost), handledEventsToo: true);
            captureTarget.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnCanceledOrLost), handledEventsToo: true);
        }
        else
        {
            captureTarget.PointerPressed += OnPressed;
            captureTarget.PointerMoved += OnMoved;
            captureTarget.PointerReleased += OnReleased;
            captureTarget.PointerCaptureLost += OnCanceledOrLost;
        }
    }

    private void EnsureLongPressTimer()
    {
        if (_longPressTimer is not null) return;
        _longPressTimer = OverlayCanvas.DispatcherQueue.CreateTimer();
        _longPressTimer.IsRepeating = false;
        _longPressTimer.Tick += (_, _) =>
        {
            if (!_pendingLongPress || _dragActive || _settling || _srcId is null || _captureEl is null)
                return;
            if (IsDragAllowed?.Invoke() == false)
            {
                Cancel();
                return;
            }

            _pendingLongPress = false;
            if (_pendingPointer is not null)
            {
                try { _captureEl.CapturePointer(_pendingPointer); } catch { /* ignore */ }
            }
            BeginDrag(_srcId, _srcIsAdd, _lastPt);
        };
    }

    private void StopLongPressTimer()
    {
        _pendingLongPress = false;
        try { _longPressTimer?.Stop(); } catch { /* ignore */ }
    }

    private void BeginDrag(string itemId, bool isAdd, ReorderPoint cur)
    {
        _dragActive = true;
        int seq = ++_dragSeq;
        _lastHit = ReorderHitDecision.None;
        _stickySlotHit = ReorderHitDecision.None;

        StopAndResetSiblingTransforms();
        SnapshotRestingTargets();

        if (!isAdd && _srcVisual is not null && _srcVisual.ActualWidth > 0 && _srcVisual.ActualHeight > 0)
        {
            var srcRect = GetBoundsInOverlay(_srcVisual);
            _ghostW = srcRect.Width;
            _ghostH = srcRect.Height;
            _grabOffsetX = Math.Clamp(_startPt.X - srcRect.X, 0, _ghostW);
            _grabOffsetY = Math.Clamp(_startPt.Y - srcRect.Y, 0, _ghostH);

            var captureSource = _srcVisual;
            _ = CaptureRealTileAsync(seq, itemId, captureSource, _ghostW, _ghostH, cur);
        }
        else
        {
            if (_srcVisual is not null)
                _srcVisual.Opacity = 0.25;

            var ghost = BuildGhost(itemId);
            _ghostW = ghost.DesiredSize.Width > 0 ? ghost.DesiredSize.Width : 160;
            _ghostH = ghost.DesiredSize.Height > 0 ? ghost.DesiredSize.Height : 44;
            _grabOffsetX = _ghostW * 0.5;
            _grabOffsetY = _ghostH * 0.5;
            MountFloatingVisual(ghost, cur, startScale: 0.92f);
        }
    }

    private async Task CaptureRealTileAsync(int seq, string itemId, FrameworkElement target, double widthDip, double heightDip, ReorderPoint fallbackCur)
    {
        try
        {
            var rtb = new RenderTargetBitmap();
            await rtb.RenderAsync(target);

            if (seq != _dragSeq || !_dragActive || _settling)
                return;

            var img = new Image
            {
                Source = rtb,
                Width = widthDip,
                Height = heightDip,
                Stretch = Stretch.Fill,
                IsHitTestVisible = false,
            };

            target.Opacity = 0.0;
            MountFloatingVisualAt(img, _lastPt.X - _grabOffsetX, _lastPt.Y - _grabOffsetY, startScale: 1.0f);
        }
        catch
        {
            if (seq == _dragSeq && _dragActive && _floatingVisual is null)
            {
                target.Opacity = 0.20;
                var fallback = BuildGhost(itemId);
                _ghostW = fallback.DesiredSize.Width > 0 ? fallback.DesiredSize.Width : 160;
                _ghostH = fallback.DesiredSize.Height > 0 ? fallback.DesiredSize.Height : 44;
                _grabOffsetX = _ghostW * 0.5;
                _grabOffsetY = _ghostH * 0.5;
                MountFloatingVisual(fallback, fallbackCur, startScale: 0.92f);
            }
        }
    }

    private void MountFloatingVisual(FrameworkElement visual, ReorderPoint cur, float startScale) =>
        MountFloatingVisualAt(visual, cur.X - _grabOffsetX, cur.Y - _grabOffsetY, startScale);

    private void MountFloatingVisualAt(FrameworkElement visual, double left, double top, float startScale)
    {
        visual.Opacity = 0.96;
        visual.IsHitTestVisible = false;
        Canvas.SetLeft(visual, 0);
        Canvas.SetTop(visual, 0);

        ElementCompositionPreview.SetIsTranslationEnabled(visual, true);
        var vis = ElementCompositionPreview.GetElementVisual(visual);
        vis.CenterPoint = new Vector3((float)(_ghostW * 0.5), (float)(_ghostH * 0.5), 0f);
        vis.Properties.InsertVector3("Translation", new Vector3((float)left, (float)top, 0f));
        vis.Scale = new Vector3(startScale, startScale, 1f);

        _floatingVisual = visual;
        OverlayCanvas.Children.Add(visual);

        var c = vis.Compositor;
        var lift = c.CreateVector3KeyFrameAnimation();
        lift.InsertKeyFrame(1f, new Vector3(LiftScale, LiftScale, 1f), c.CreateCubicBezierEasingFunction(new Vector2(0f, 0f), new Vector2(0f, 1f)));
        lift.Duration = TimeSpan.FromMilliseconds(LiftDurationMs);
        vis.StartAnimation("Scale", lift);
    }

    private void PositionFloatingVisual(ReorderPoint cur)
    {
        if (_floatingVisual is null) return;
        var vis = ElementCompositionPreview.GetElementVisual(_floatingVisual);
        vis.Properties.InsertVector3("Translation", new Vector3((float)(cur.X - _grabOffsetX), (float)(cur.Y - _grabOffsetY), 0f));
    }

    private (double Left, double Top) ComputeSettlePosition(
        string srcId,
        ReorderHitDecision hit,
        IReadOnlyList<CanvasReorderTarget> restTargets,
        ReorderTargetSlot[] restSlots)
    {
        StopDwellTimer();

        var ids = restTargets.Select(t => t.Id).ToList();
        int srcIdx = ids.FindIndex(id => string.Equals(id, srcId, StringComparison.OrdinalIgnoreCase));
        if (srcIdx < 0) return (0, 0);

        var previewIds = new List<string>(ids);
        CanvasReorderEngine.TryApplyDrop(previewIds, srcId, isAdd: false, hit, minRemainingCount: 1);
        var sim = SimulateLayout(previewIds, restTargets, restSlots);
        if (sim.TryGetValue(srcId, out var pos))
            return (pos.X, pos.Y);

        return (restSlots[srcIdx].Bounds.X, restSlots[srcIdx].Bounds.Y);
    }

    private void BeginSettleAndCommit(int seq, FrameworkElement floating, double toLeft, double toTop, Action onDone)
    {
        _settling = true;
        LastDragEndedTick = Environment.TickCount64;
        ApplyHoverVisuals?.Invoke(ReorderHitDecision.None);

        var vis = ElementCompositionPreview.GetElementVisual(floating);
        var c = vis.Compositor;

        var batch = c.CreateScopedBatch(CompositionBatchTypes.Animation);
        _settleBatch = batch;

        var spring = c.CreateSpringVector3Animation();
        spring.DampingRatio = 0.85f;
        spring.Period = TimeSpan.FromMilliseconds(40);
        spring.FinalValue = new Vector3((float)toLeft, (float)toTop, 0f);
        vis.StartAnimation("Translation", spring);

        var scaleAnim = c.CreateVector3KeyFrameAnimation();
        scaleAnim.InsertKeyFrame(1f, new Vector3(1f, 1f, 1f), c.CreateCubicBezierEasingFunction(new Vector2(0f, 0f), new Vector2(0f, 1f)));
        scaleAnim.Duration = TimeSpan.FromMilliseconds(SettleDurationMs);
        vis.StartAnimation("Scale", scaleAnim);

        batch.End();
        batch.Completed += (_, _) =>
        {
            if (seq != _dragSeq) return;
            _settleBatch = null;
            _settling = false;
            onDone();
        };
    }

    public ReorderRect GetBoundsInOverlay(FrameworkElement el)
    {
        var pt = el.TransformToVisual(OverlayCanvas).TransformPoint(new Windows.Foundation.Point(0, 0));
        return new ReorderRect(pt.X, pt.Y, el.ActualWidth, el.ActualHeight);
    }

    public void Cancel()
    {
        ++_dragSeq;
        StopLongPressTimer();
        _pendingPointer = null;
        _settleBatch = null;
        if (_captureEl is not null)
        {
            var el = _captureEl;
            _captureEl = null;
            try { el.ReleasePointerCaptures(); } catch { /* ignore */ }
        }
        ResetAllState();
    }

    private void ResetAllState()
    {
        StopDwellTimer();
        StopAndResetSiblingTransforms();

        if (_srcVisual is not null)
        {
            _srcVisual.Opacity = 1.0;
            _srcVisual = null;
        }
        if (_floatingVisual is not null)
        {
            OverlayCanvas.Children.Remove(_floatingVisual);
            _floatingVisual = null;
        }
        bool wasDragOrSettle = _dragActive || _settling;
        if (wasDragOrSettle)
            LastDragEndedTick = Environment.TickCount64;

        _restTargets = null;
        _restSlots = null;
        _srcId = null;
        _srcIsAdd = false;
        _dragActive = false;
        _settling = false;
        _lastHit = ReorderHitDecision.None;
        _stickySlotHit = ReorderHitDecision.None;
        ApplyHoverVisuals?.Invoke(ReorderHitDecision.None);
        if (wasDragOrSettle)
            OnDragEnded?.Invoke();
    }

    private void SnapshotRestingTargets()
    {
        var raw = GetTargets();
        _restTargets = raw;
        var slots = new ReorderTargetSlot[raw.Count];
        for (int i = 0; i < raw.Count; i++)
        {
            var t = raw[i];
            slots[i] = new ReorderTargetSlot(t.Id, GetBoundsInOverlay(t.BoundsElement), t.SplitHorizontally);
        }
        _restSlots = slots;
    }

    private static bool IsCursorInsideSourceSlot(
        ReorderPoint cursor,
        string srcId,
        ReorderTargetSlot[] slots,
        double paddingDip)
    {
        for (int i = 0; i < slots.Length; i++)
        {
            if (string.Equals(slots[i].Id, srcId, StringComparison.OrdinalIgnoreCase))
                return slots[i].Bounds.Inflate(paddingDip).Contains(cursor);
        }
        return false;
    }

    private void UpdateHitTest(ReorderPoint cursor)
    {
        if (_srcId is null) return;

        ReorderRect? removeRect = null;
        if (GetRemoveZone?.Invoke() is { } remEl)
            removeRect = GetBoundsInOverlay(remEl);

        ReorderRect? viewportRect = null;
        if (GetViewportClipElement?.Invoke() is { } vpEl)
            viewportRect = GetBoundsInOverlay(vpEl);

        ReorderRect? targetsContainerRect = null;
        if (GetTargetsContainer?.Invoke() is { } containerEl)
            targetsContainerRect = IntersectRects(GetBoundsInOverlay(containerEl), viewportRect);

        ReorderRect? tailRect = null;
        if (GetTailZone?.Invoke() is { } tailEl)
            tailRect = IntersectRects(GetBoundsInOverlay(tailEl), viewportRect);

        // If the cursor is outside the visible scroll viewport (except remove zone), ignore scrolled-off targets.
        if (viewportRect is { } vp && !vp.Contains(cursor) && (removeRect is not { } rz || !rz.Contains(cursor)))
        {
            StopDwellTimer();
            return;
        }

        if (_restSlots is null)
            SnapshotRestingTargets();

        var nextHit = CanvasReorderEngine.EvaluateHitTest(
            cursor,
            _srcId,
            _srcIsAdd,
            _restSlots!,
            removeRect,
            tailRect,
            TargetPaddingDip,
            targetsContainerRect);

        // Sticky nearest-slot hysteresis over gaps, BUT cancel stale dwell timers when returning over the source slot!
        if (nextHit.Kind == ReorderHitKind.None)
        {
            if (!_srcIsAdd && _restSlots is not null && IsCursorInsideSourceSlot(cursor, _srcId, _restSlots, TargetPaddingDip))
                StopDwellTimer();
            return;
        }

        if (nextHit == _lastHit)
            return;

        if (nextHit.Kind == ReorderHitKind.RemoveZone)
        {
            StopDwellTimer();
            _lastHit = nextHit;
            ApplyPushAsideDisplacements(nextHit);
            ApplyHoverVisuals?.Invoke(nextHit);
            return;
        }

        if (nextHit == _pendingDwellHit && _dwellTimer is { IsRunning: true })
            return;

        _pendingDwellHit = nextHit;
        EnsureDwellTimer();
        _dwellTimer!.Stop();
        _dwellTimer.Start();
    }

    private void EnsureDwellTimer()
    {
        if (_dwellTimer is not null) return;
        _dwellTimer = OverlayCanvas.DispatcherQueue.CreateTimer();
        _dwellTimer.Interval = TimeSpan.FromMilliseconds(DwellDelayMs);
        _dwellTimer.IsRepeating = false;
        _dwellTimer.Tick += (_, _) =>
        {
            if (!_dragActive || _settling) return;
            var hit = _pendingDwellHit;
            if (hit.Kind == ReorderHitKind.None || hit == _lastHit) return;
            _lastHit = hit;
            if (hit.Kind is ReorderHitKind.Target or ReorderHitKind.TailZone)
                _stickySlotHit = hit;
            ApplyPushAsideDisplacements(hit);
            ApplyHoverVisuals?.Invoke(hit);
        };
    }

    private void StopDwellTimer()
    {
        _pendingDwellHit = ReorderHitDecision.None;
        try { _dwellTimer?.Stop(); } catch { /* ignore */ }
    }

    private void ApplyPushAsideDisplacements(ReorderHitDecision hit)
    {
        if (_restTargets is null || _restSlots is null || _srcId is null)
            return;

        int n = _restTargets.Count;
        if (n == 0) return;

        var ids = _restTargets.Select(t => t.Id).ToList();
        int srcIdx = ids.FindIndex(id => string.Equals(id, _srcId, StringComparison.OrdinalIgnoreCase));

        if (hit.Kind == ReorderHitKind.RemoveZone)
        {
            for (int i = 0; i < n; i++)
            {
                if (i == srcIdx) continue;
                AnimateElementOffset(_restTargets[i].VisualElement ?? _restTargets[i].BoundsElement, 0, 0);
            }
            return;
        }

        var previewIds = new List<string>(ids);
        if (!CanvasReorderEngine.TryApplyDrop(previewIds, _srcId, _srcIsAdd, hit, minRemainingCount: 1))
            return;

        var sim = SimulateLayout(previewIds, _restTargets, _restSlots);
        for (int i = 0; i < n; i++)
        {
            if (i == srcIdx) continue;

            var t = _restTargets[i];
            var moveEl = t.VisualElement ?? t.BoundsElement;
            if (sim.TryGetValue(t.Id, out var dstPos))
            {
                double dx = dstPos.X - _restSlots[i].Bounds.X;
                double dy = dstPos.Y - _restSlots[i].Bounds.Y;
                AnimateElementOffset(moveEl, dx, dy);
            }
            else
            {
                AnimateElementOffset(moveEl, 0, 0);
            }
        }
    }

    private Dictionary<string, (double X, double Y)> SimulateLayout(
        IReadOnlyList<string> orderedIds,
        IReadOnlyList<CanvasReorderTarget> restTargets,
        ReorderTargetSlot[] restSlots)
    {
        var result = new Dictionary<string, (double X, double Y)>(orderedIds.Count, StringComparer.OrdinalIgnoreCase);
        if (restTargets.Count == 0) return result;

        var meta = new Dictionary<string, (bool IsCompact, double W, double H)>(StringComparer.OrdinalIgnoreCase);
        double minX = double.MaxValue;
        double minY = double.MaxValue;
        double colW = 0;
        double compactH = 0;
        double fullW = 0;

        for (int i = 0; i < restTargets.Count; i++)
        {
            var t = restTargets[i];
            var b = restSlots[i].Bounds;
            meta[t.Id] = (t.SplitHorizontally, b.Width, b.Height);
            if (b.X < minX) minX = b.X;
            if (b.Y < minY) minY = b.Y;
            if (t.SplitHorizontally)
            {
                if (colW <= 0) colW = b.Width;
                if (b.Height > compactH) compactH = b.Height;
            }
            else if (b.Width > fullW)
            {
                fullW = b.Width;
            }
        }

        // Reserve real space for incoming drawer items (_srcIsAdd == true) so siblings slide aside cleanly.
        if (_srcIsAdd && _srcId is not null && !meta.ContainsKey(_srcId))
        {
            var (addCompact, addH) = GetAddItemSize?.Invoke(_srcId) ?? (true, compactH > 0 ? compactH : 84.0);
            if (addCompact && colW <= 0)
                colW = fullW > 0 ? Math.Max(60, (fullW - ColGapDip * 2) / 3.0) : 96.0;
            if (addCompact && addH > compactH)
                compactH = addH;
            meta[_srcId] = (addCompact, addCompact ? colW : fullW, addH);
        }

        // Homepage Bento fallback: all targets are vertical non-compact cards
        bool anyCompact = meta.Values.Any(m => m.IsCompact);
        if (!anyCompact)
        {
            double y = minY;
            foreach (string id in orderedIds)
            {
                if (!meta.TryGetValue(id, out var m)) continue;
                result[id] = (minX, y);
                y += m.H + SectionGapDip;
            }
            return result;
        }

        double curY = minY;
        int col = 0;
        bool inToggleGrid = false;

        foreach (string id in orderedIds)
        {
            if (!meta.TryGetValue(id, out var m))
                continue;

            if (m.IsCompact)
            {
                if (!inToggleGrid)
                {
                    inToggleGrid = true;
                    col = 0;
                }
                else if (col >= 3)
                {
                    col = 0;
                    curY += compactH + RowGapDip;
                }

                double x = minX + col * (colW + ColGapDip);
                result[id] = (x, curY);
                col++;
            }
            else
            {
                if (inToggleGrid)
                {
                    curY += compactH + SectionGapDip;
                    inToggleGrid = false;
                    col = 0;
                }
                result[id] = (minX, curY);
                curY += m.H + SectionGapDip;
            }
        }

        return result;
    }

    private static ReorderRect IntersectRects(ReorderRect a, ReorderRect? b)
    {
        if (b is not { } clip) return a;
        double left = Math.Max(a.X, clip.X);
        double top = Math.Max(a.Y, clip.Y);
        double right = Math.Min(a.Right, clip.Right);
        double bottom = Math.Min(a.Bottom, clip.Bottom);
        return right > left && bottom > top
            ? new ReorderRect(left, top, right - left, bottom - top)
            : new ReorderRect(0, 0, 0, 0);
    }

    private void AnimateElementOffset(FrameworkElement el, double toX, double toY)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(el, true);
        var vis = ElementCompositionPreview.GetElementVisual(el);
        var c = vis.Compositor;

        if (!_animatedSiblingVisuals.Contains(vis))
            _animatedSiblingVisuals.Add(vis);

        var spring = c.CreateSpringVector3Animation();
        spring.DampingRatio = 0.78f;
        spring.Period = TimeSpan.FromMilliseconds(45);
        spring.FinalValue = new Vector3((float)toX, (float)toY, 0f);
        vis.StartAnimation("Translation", spring);
    }

    private void StopAndResetSiblingTransforms()
    {
        for (int i = 0; i < _animatedSiblingVisuals.Count; i++)
        {
            var vis = _animatedSiblingVisuals[i];
            try
            {
                vis.StopAnimation("Translation");
                vis.Properties.InsertVector3("Translation", Vector3.Zero);
            }
            catch { /* ignore */ }
        }
        _animatedSiblingVisuals.Clear();
    }
}

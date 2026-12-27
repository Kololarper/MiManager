using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using XiControl.Extensions;

namespace XiControl.WinUI.Controls.Reorder;

internal readonly record struct CanvasReorderTarget(
    string Id,
    FrameworkElement BoundsElement,
    bool SplitHorizontally,
    FrameworkElement? VisualElement = null);

/// <summary>
/// Clean, glitch-free Windows 11-style drag-and-drop reorder controller shared by
/// Quick Settings edit mode and the Settings Homepage Bento dashboard.
/// - Lifts a pixel-exact <see cref="RenderTargetBitmap"/> capture of the <b>real full tile</b>
///   onto the top-level <see cref="OverlayCanvas"/> (explicitly sized in DIPs for 125–200% DPI),
///   anchored at the exact click grab point with zero <c>ScrollViewer</c> clipping or <c>ZIndex</c> hacks.
/// - Uses sticky nearest-slot hysteresis so siblings never ping-pong across gaps.
/// - Respects geometry: compact 3-column toggles shift in X &amp; Y; full-width blocks shift strictly in Y.
/// - Stops every <see cref="Storyboard"/> before resetting transforms (<c>FillBehavior.HoldEnd</c> safe).
/// - Uses a tracked, cancel-safe settle animation whose destination matches <see cref="CanvasReorderEngine.TryApplyDrop"/>.
/// </summary>
internal sealed class CanvasReorderController
{
    private const double PushDurationMs = 175;
    private const double SettleDurationMs = 140;
    private const double DwellDelayMs = 115;
    private const double LiftScale = 1.04;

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
    private FrameworkElement? _srcVisual;
    private UIElement? _captureEl;
    private ReorderPoint _startPt;
    private double _grabOffsetX;
    private double _grabOffsetY;
    private double _ghostW;
    private double _ghostH;
    private bool _dragActive;
    private bool _settling;
    private int _dragSeq;
    private FrameworkElement? _floatingVisual;
    private ReorderHitDecision _lastHit = ReorderHitDecision.None;
    private ReorderHitDecision _stickySlotHit = ReorderHitDecision.None;
    private ReorderHitDecision _pendingDwellHit = ReorderHitDecision.None;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _dwellTimer;
    private Storyboard? _settleSb;

    private IReadOnlyList<CanvasReorderTarget>? _restTargets;
    private ReorderTargetSlot[]? _restSlots;
    private readonly Dictionary<FrameworkElement, Storyboard> _activeAnims = new();

    public bool IsDragging => _dragActive || _settling;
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
            if (_settling || IsDragAllowed?.Invoke() == false) return;
            var pt = e.GetCurrentPoint(OverlayCanvas);
            if (!pt.Properties.IsLeftButtonPressed) return;

            Cancel();
            _srcId = itemId;
            _srcIsAdd = isAdd;
            _srcVisual = visualToDim as FrameworkElement;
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

                BeginDrag(itemId, isAdd, cur);
            }

            PositionFloatingVisual(cur);
            UpdateHitTest(cur);
            e.Handled = true;
        };

        captureTarget.PointerReleased += (_, e) =>
        {
            if (_captureEl != captureTarget) return;

            bool wasActive = _dragActive;
            string? srcId = _srcId;
            bool srcIsAdd = _srcIsAdd;
            ReorderHitDecision hit = _lastHit.Kind != ReorderHitKind.None ? _lastHit : _stickySlotHit;
            FrameworkElement? floating = _floatingVisual;
            var restTargets = _restTargets;
            var restSlots = _restSlots;
            int seq = _dragSeq;

            // Clear capture element BEFORE releasing so PointerCaptureLost doesn't double-clean.
            _captureEl = null;
            try { captureTarget.ReleasePointerCapture(e.Pointer); } catch { /* ignore */ }

            if (!wasActive)
            {
                Cancel();
                onClickWithoutDrag?.Invoke();
                return;
            }

            if (srcId is null || IsDragAllowed?.Invoke() == false)
            {
                Cancel();
                return;
            }

            // Smoothly glide the lifted tile into the exact destination slot computed via TryApplyDrop.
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
        };

        captureTarget.PointerCaptureLost += (_, _) =>
        {
            if (_captureEl == captureTarget)
                Cancel();
        };
    }

    private void BeginDrag(string itemId, bool isAdd, ReorderPoint cur)
    {
        _dragActive = true;
        int seq = ++_dragSeq;
        _lastHit = ReorderHitDecision.None;
        _stickySlotHit = ReorderHitDecision.None;

        // Clear any leftover animations before snapshotting resting bounds.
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
            _ghostH = ghost.DesiredSize.Height > 0 ? ghost.DesiredSize.Height : 38;
            _grabOffsetX = _ghostW * 0.5;
            _grabOffsetY = _ghostH * 0.5;
            MountFloatingVisual(ghost, cur);
        }
    }

    private async Task CaptureRealTileAsync(int seq, string itemId, FrameworkElement target, double widthDip, double heightDip, ReorderPoint fallbackCur)
    {
        try
        {
            var rtb = new RenderTargetBitmap();
            // Capture BEFORE hiding the source slot so the image has full real tile pixels.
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
            MountFloatingVisualAt(img, fallbackCur.X - _grabOffsetX, fallbackCur.Y - _grabOffsetY);
        }
        catch
        {
            if (seq == _dragSeq && _dragActive && _floatingVisual is null)
            {
                target.Opacity = 0.20;
                var fallback = BuildGhost(itemId);
                MountFloatingVisual(fallback, fallbackCur);
            }
        }
    }

    private void MountFloatingVisual(FrameworkElement visual, ReorderPoint cur) =>
        MountFloatingVisualAt(visual, cur.X - _grabOffsetX, cur.Y - _grabOffsetY);

    private void MountFloatingVisualAt(FrameworkElement visual, double left, double top)
    {
        visual.Opacity = 0.96;
        visual.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        visual.RenderTransform = new ScaleTransform { ScaleX = LiftScale, ScaleY = LiftScale };
        visual.IsHitTestVisible = false;
        Canvas.SetLeft(visual, left);
        Canvas.SetTop(visual, top);
        _floatingVisual = visual;
        OverlayCanvas.Children.Add(visual);
    }

    private void PositionFloatingVisual(ReorderPoint cur)
    {
        if (_floatingVisual is null) return;
        Canvas.SetLeft(_floatingVisual, cur.X - _grabOffsetX);
        Canvas.SetTop(_floatingVisual, cur.Y - _grabOffsetY);
    }

    private (double Left, double Top) ComputeSettlePosition(
        string srcId,
        ReorderHitDecision hit,
        IReadOnlyList<CanvasReorderTarget> restTargets,
        ReorderTargetSlot[] restSlots)
    {
        int n = restTargets.Count;
        var ids = restTargets.Select(t => t.Id).ToList();
        int srcIdx = ids.FindIndex(id => string.Equals(id, srcId, StringComparison.OrdinalIgnoreCase));
        // Always clear pending dwell timer on drag finish/cancel.
        StopDwellTimer();

        if (srcIdx < 0) return (0, 0);

        // Use the EXACT same TryApplyDrop + SimulateLayout math so the tile glides to its true pixel position.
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

        double fromLeft = Canvas.GetLeft(floating);
        double fromTop = Canvas.GetTop(floating);

        var scale = floating.RenderTransform as ScaleTransform ?? new ScaleTransform { ScaleX = LiftScale, ScaleY = LiftScale };
        floating.RenderTransform = scale;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = new Duration(TimeSpan.FromMilliseconds(SettleDurationMs));

        var sb = new Storyboard();
        var animLeft = new DoubleAnimation { From = fromLeft, To = toLeft, Duration = dur, EasingFunction = ease, EnableDependentAnimation = true };
        Storyboard.SetTarget(animLeft, floating);
        Storyboard.SetTargetProperty(animLeft, "(Canvas.Left)");
        sb.Children.Add(animLeft);

        var animTop = new DoubleAnimation { From = fromTop, To = toTop, Duration = dur, EasingFunction = ease, EnableDependentAnimation = true };
        Storyboard.SetTarget(animTop, floating);
        Storyboard.SetTargetProperty(animTop, "(Canvas.Top)");
        sb.Children.Add(animTop);

        AddAnim(sb, scale, "ScaleX", 1.0, dur, ease);
        AddAnim(sb, scale, "ScaleY", 1.0, dur, ease);

        _settleSb = sb;
        sb.Completed += (_, _) =>
        {
            if (seq != _dragSeq) return;
            _settleSb = null;
            _settling = false;
            onDone();
        };
        sb.Begin();
    }

    private static void AddAnim(Storyboard sb, DependencyObject target, string property, double to, Duration dur, EasingFunctionBase ease)
    {
        var anim = new DoubleAnimation { To = to, Duration = dur, EasingFunction = ease };
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, property);
        sb.Children.Add(anim);
    }

    public ReorderRect GetBoundsInOverlay(FrameworkElement el)
    {
        var pt = el.TransformToVisual(OverlayCanvas).TransformPoint(new Windows.Foundation.Point(0, 0));
        return new ReorderRect(pt.X, pt.Y, el.ActualWidth, el.ActualHeight);
    }

    public void Cancel()
    {
        ++_dragSeq;
        if (_settleSb is not null)
        {
            try { _settleSb.Stop(); } catch { /* ignore */ }
            _settleSb = null;
        }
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
        if (_dragActive || _settling)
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

        // Sticky nearest-slot hysteresis: NEVER slam siblings back to (0, 0) when crossing a gap or old slot!
        if (nextHit.Kind == ReorderHitKind.None)
            return;

        if (nextHit == _lastHit)
            return;

        // Instant visual feedback for remove-zone highlight, but debounce sibling pushes
        // so sweeping quickly across the panel never causes jittery dance movements.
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

        // Simulate the REAL vertical + 3-column grid layout so NO element can EVER overlap another!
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

    /// <summary>
    /// Simulates Quick Settings' actual layout flow (consecutive compact toggles in 3-column rows,
    /// full-width modules stacked vertically) using the measured resting heights and spacing.
    /// Guarantees zero overlap when moving any tile above/below any slider or mode selector.
    /// </summary>
    private static Dictionary<string, (double X, double Y)> SimulateLayout(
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
                if (compactH <= 0) compactH = b.Height;
            }
        }

        const double colGap = 10;
        const double rowGap = 10;
        const double sectionGap = 12;

        // Homepage Bento fallback: all targets are vertical non-compact cards
        bool anyCompact = meta.Values.Any(m => m.IsCompact);
        if (!anyCompact)
        {
            double y = minY;
            foreach (string id in orderedIds)
            {
                if (!meta.TryGetValue(id, out var m)) continue;
                result[id] = (minX, y);
                y += m.H + sectionGap;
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
                    curY += compactH + rowGap;
                }

                double x = minX + col * (colW + colGap);
                result[id] = (x, curY);
                col++;
            }
            else
            {
                if (inToggleGrid)
                {
                    curY += compactH + sectionGap;
                    inToggleGrid = false;
                    col = 0;
                }
                result[id] = (minX, curY);
                curY += m.H + sectionGap;
            }
        }

        return result;
    }

    private void AnimateElementOffset(FrameworkElement el, double toX, double toY)
    {
        if (el.RenderTransform is not TranslateTransform tt)
        {
            tt = new TranslateTransform();
            el.RenderTransform = tt;
        }

        if (_activeAnims.TryGetValue(el, out var prev))
        {
            prev.Stop();
            _activeAnims.Remove(el);
        }

        if (Math.Abs(tt.X - toX) < 0.5 && Math.Abs(tt.Y - toY) < 0.5)
        {
            tt.X = toX;
            tt.Y = toY;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = new Duration(TimeSpan.FromMilliseconds(PushDurationMs));
        var sb = new Storyboard();
        AddAnim(sb, tt, "X", toX, dur, ease);
        AddAnim(sb, tt, "Y", toY, dur, ease);
        _activeAnims[el] = sb;
        sb.Begin();
    }

    private void StopAndResetSiblingTransforms()
    {
        // Always Stop() every Storyboard FIRST so FillBehavior.HoldEnd never overrides tt.X/Y = 0.
        foreach (var kv in _activeAnims)
        {
            try { kv.Value.Stop(); } catch { /* ignore */ }
        }
        _activeAnims.Clear();

        if (_restTargets is not null)
        {
            foreach (var t in _restTargets)
            {
                var moveEl = t.VisualElement ?? t.BoundsElement;
                if (moveEl.RenderTransform is TranslateTransform tt)
                {
                    tt.X = 0;
                    tt.Y = 0;
                }
            }
        }
    }
}

namespace XiControl.Extensions;

/// <summary>UI-framework-free 2D point in DIPs for drag-and-drop reorder geometry.</summary>
public readonly record struct ReorderPoint(double X, double Y);

/// <summary>UI-framework-free 2D rectangle in DIPs for drag-and-drop reorder geometry.</summary>
public readonly record struct ReorderRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public bool Contains(ReorderPoint pt) =>
        Width > 0 && Height > 0 &&
        pt.X >= X && pt.X <= Right &&
        pt.Y >= Y && pt.Y <= Bottom;

    public ReorderRect Inflate(double pad) =>
        new(X - pad, Y - pad, Math.Max(0, Width + pad * 2), Math.Max(0, Height + pad * 2));
}

/// <summary>Represents an active reorderable slot inside a drag-and-drop container.</summary>
public readonly record struct ReorderTargetSlot(string Id, ReorderRect Bounds, bool SplitHorizontally);

public enum ReorderHitKind
{
    None = 0,
    Target,
    RemoveZone,
    TailZone,
}

/// <summary>Result of evaluating pointer coordinates against reorder targets, remove zone, and tail zone.</summary>
public readonly record struct ReorderHitDecision(
    ReorderHitKind Kind,
    string? TargetId = null,
    bool InsertAfter = false,
    ReorderRect TargetBounds = default)
{
    public static ReorderHitDecision None => default;
}

/// <summary>
/// Pure, UI-framework-free drag-and-drop geometry and list-mutation engine shared by
/// Quick Settings customisation and Settings Homepage Bento card customisation.
/// </summary>
public static class CanvasReorderEngine
{
    public const double DefaultDragThresholdDip = 6.0;

    public static bool HasExceededDragThreshold(
        ReorderPoint start,
        ReorderPoint current,
        double thresholdDip = DefaultDragThresholdDip)
    {
        double dx = current.X - start.X;
        double dy = current.Y - start.Y;
        return dx * dx + dy * dy >= thresholdDip * thresholdDip;
    }

    public static ReorderHitDecision EvaluateHitTest(
        ReorderPoint cursor,
        string sourceId,
        bool isAdd,
        IReadOnlyList<ReorderTargetSlot> targets,
        ReorderRect? removeZone,
        ReorderRect? tailZone,
        double targetPaddingDip = 4.0,
        ReorderRect? targetsContainer = null)
    {
        if (!isAdd && removeZone is { } rz && rz.Contains(cursor))
            return new ReorderHitDecision(ReorderHitKind.RemoveZone);

        if (targetsContainer is null || targetsContainer.Value.Contains(cursor))
        {
            for (int i = 0; i < targets.Count; i++)
            {
                var slot = targets[i];
                if (slot.Bounds.Width <= 0 || slot.Bounds.Height <= 0)
                    continue;

                if (!slot.Bounds.Inflate(targetPaddingDip).Contains(cursor))
                    continue;

                if (!isAdd && string.Equals(slot.Id, sourceId, StringComparison.OrdinalIgnoreCase))
                    return ReorderHitDecision.None;

                bool after = slot.SplitHorizontally
                    ? cursor.X > slot.Bounds.X + slot.Bounds.Width * 0.5
                    : cursor.Y > slot.Bounds.Y + slot.Bounds.Height * 0.5;

                return new ReorderHitDecision(ReorderHitKind.Target, slot.Id, after, slot.Bounds);
            }
        }

        if (tailZone is { } tz && tz.Contains(cursor))
            return new ReorderHitDecision(ReorderHitKind.TailZone);

        return ReorderHitDecision.None;
    }

    public static bool TryApplyDrop(
        IList<string> activeIds,
        string sourceId,
        bool isAdd,
        ReorderHitDecision hit,
        int minRemainingCount = 1)
    {
        ArgumentNullException.ThrowIfNull(activeIds);
        if (string.IsNullOrWhiteSpace(sourceId))
            return false;

        switch (hit.Kind)
        {
            case ReorderHitKind.RemoveZone:
            {
                if (isAdd || activeIds.Count <= minRemainingCount)
                    return false;

                int srcIdx = IndexOfIgnoreCase(activeIds, sourceId);
                if (srcIdx < 0)
                    return false;

                activeIds.RemoveAt(srcIdx);
                return true;
            }

            case ReorderHitKind.Target:
            {
                if (hit.TargetId is not { } dstId)
                    return false;

                if (isAdd)
                {
                    if (IndexOfIgnoreCase(activeIds, sourceId) >= 0)
                        return false;

                    int dstIdx = IndexOfIgnoreCase(activeIds, dstId);
                    int insertIdx = dstIdx >= 0 ? (hit.InsertAfter ? dstIdx + 1 : dstIdx) : activeIds.Count;
                    activeIds.Insert(Math.Clamp(insertIdx, 0, activeIds.Count), sourceId);
                    return true;
                }

                if (string.Equals(sourceId, dstId, StringComparison.OrdinalIgnoreCase))
                    return false;

                int srcIdx = IndexOfIgnoreCase(activeIds, sourceId);
                if (srcIdx < 0)
                    return false;

                activeIds.RemoveAt(srcIdx);
                int newDstIdx = IndexOfIgnoreCase(activeIds, dstId);
                int newInsertIdx = newDstIdx >= 0 ? (hit.InsertAfter ? newDstIdx + 1 : newDstIdx) : activeIds.Count;
                activeIds.Insert(Math.Clamp(newInsertIdx, 0, activeIds.Count), sourceId);
                return true;
            }

            case ReorderHitKind.TailZone:
            {
                if (isAdd)
                {
                    if (IndexOfIgnoreCase(activeIds, sourceId) >= 0)
                        return false;

                    activeIds.Add(sourceId);
                    return true;
                }

                int srcIdx = IndexOfIgnoreCase(activeIds, sourceId);
                if (srcIdx < 0 || srcIdx == activeIds.Count - 1)
                    return false;

                activeIds.RemoveAt(srcIdx);
                activeIds.Add(sourceId);
                return true;
            }

            default:
                return false;
        }
    }

    private static int IndexOfIgnoreCase(IList<string> list, string target)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i], target, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }
}

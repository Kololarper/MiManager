namespace XiControl.Extensions;

/// <summary>
/// Pure monitor geometry helpers (clamp floating windows inside visible work areas after DPI/display changes).
/// </summary>
public static class DisplayGeometry
{
    public static (int X, int Y) ClampToWorkArea(
        int x,
        int y,
        int width,
        int height,
        int workLeft,
        int workTop,
        int workRight,
        int workBottom)
    {
        int availW = Math.Max(0, workRight - workLeft);
        int availH = Math.Max(0, workBottom - workTop);

        int maxX = availW >= width ? workRight - width : workLeft;
        int maxY = availH >= height ? workBottom - height : workTop;

        int clampedX = width >= availW ? workLeft : Math.Clamp(x, workLeft, maxX);
        int clampedY = height >= availH ? workTop : Math.Clamp(y, workTop, maxY);
        return (clampedX, clampedY);
    }

    /// <summary>
    /// Returns an XAML border thickness in DIPs whose rasterized physical pixel width is an exact
    /// integer at <paramref name="dpiScale"/>, preventing 1px border thickening during animated resizes.
    /// </summary>
    public static double BorderThicknessDipForScale(double dpiScale)
    {
        double scale = dpiScale > 0 ? dpiScale : 1.0;
        double physicalPx = Math.Max(1.0, Math.Round(scale, MidpointRounding.AwayFromZero));
        return physicalPx / scale;
    }

    /// <summary>
    /// Computes the top coordinate and pixel height for a bottom-anchored height transition,
    /// guaranteeing the invariant <c>Y + Height == anchorBottomY</c> on every animation frame.
    /// </summary>
    public static (int Y, int Height) ComputeBottomAnchoredFrame(
        int anchorBottomY,
        int fromHeightPx,
        int toHeightPx,
        double eased)
    {
        int nextH = Math.Max(1, (int)Math.Round(fromHeightPx + (toHeightPx - fromHeightPx) * eased));
        int nextY = anchorBottomY - nextH;
        return (nextY, nextH);
    }
}

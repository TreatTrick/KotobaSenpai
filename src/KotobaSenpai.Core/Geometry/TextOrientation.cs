namespace KotobaSenpai.Core.Geometry;

/// <summary>Writing direction of a recognized Japanese text line or word.</summary>
public enum TextOrientation
{
    /// <summary>Standard horizontal text read left-to-right, top-to-bottom.</summary>
    Horizontal = 0,

    /// <summary>Traditional vertical text read top-to-bottom within columns ordered right-to-left.</summary>
    Vertical = 1,
}

/// <summary>Pure geometric helpers parameterized by <see cref="TextOrientation"/>.</summary>
public static class TextFlowGeometry
{
    /// <summary>
    /// Signed spacing between two consecutive lines along the block progression axis:
    /// horizontal uses top-to-bottom (<c>next.Y - previous.Bottom</c>);
    /// vertical uses right-to-left (<c>previous.X - next.Right</c>).
    /// </summary>
    public static int GetGap(ScreenRect previous, ScreenRect next, TextOrientation orientation)
        => orientation == TextOrientation.Vertical
            ? previous.X - next.Right
            : next.Y - previous.Bottom;

    /// <summary>Primary cross-axis thickness of a line box (height for horizontal, width for vertical).</summary>
    public static int GetLineThickness(ScreenRect bounds, TextOrientation orientation)
        => orientation == TextOrientation.Vertical ? bounds.Width : bounds.Height;

    /// <summary>
    /// Slices <paramref name="bounds"/> proportionally along the primary reading axis
    /// (X for horizontal, Y for vertical). Degenerate ranges clamp safely to at least 1 pixel when bounds are valid.
    /// </summary>
    public static ScreenRect SliceBounds(
        ScreenRect bounds,
        int offset,
        int length,
        int totalLength,
        TextOrientation orientation)
    {
        if (totalLength <= 0 || length <= 0)
            return bounds;

        var start = Math.Clamp(offset, 0, totalLength);
        var finish = Math.Clamp(offset + length, start, totalLength);

        if (orientation == TextOrientation.Vertical)
        {
            var top = bounds.Y + (int)((long)bounds.Height * start / totalLength);
            var bottom = bounds.Y + (int)((long)bounds.Height * finish / totalLength);
            var height = Math.Max(1, bottom - top);
            return new ScreenRect(bounds.X, top, bounds.Width, height);
        }

        var left = bounds.X + (int)((long)bounds.Width * start / totalLength);
        var right = bounds.X + (int)((long)bounds.Width * finish / totalLength);
        var width = Math.Max(1, right - left);
        return new ScreenRect(left, bounds.Y, width, bounds.Height);
    }

    /// <summary>Returns whether two rectangles overlap horizontally along the X axis.</summary>
    public static bool OverlapsHorizontally(ScreenRect a, ScreenRect b)
        => a.X < b.Right && a.Right > b.X;

    /// <summary>Computes the horizontal overlap ratio relative to the narrower rectangle (0 when degenerate).</summary>
    public static double HorizontalOverlapRatio(ScreenRect a, ScreenRect b)
    {
        var minWidth = Math.Min(a.Width, b.Width);
        if (minWidth <= 0)
            return 0d;
        var intersection = Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X);
        return intersection <= 0 ? 0d : intersection / (double)minWidth;
    }
}

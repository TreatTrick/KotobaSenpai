using KotobaSenpai.Core.Geometry;

namespace KotobaSenpai.Core.Overlay;

/// <summary>
/// Highlight guide-line geometry the overlay draws on screen, in physical pixel coordinates.
/// For <see cref="TextOrientation.Horizontal"/> lines, <see cref="Width"/> is the horizontal span along X.
/// For <see cref="TextOrientation.Vertical"/> lines, <see cref="Width"/> is the vertical span along Y.
/// </summary>
public readonly record struct OverlayLine
{
    public OverlayLine(int x, int y, int width, int thickness = 2, TextOrientation orientation = TextOrientation.Horizontal)
    {
        if (width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (thickness <= 0)
            throw new ArgumentOutOfRangeException(nameof(thickness));

        X = x;
        Y = y;
        Width = width;
        Thickness = thickness;
        Orientation = orientation;
    }

    public int X { get; }
    public int Y { get; }
    public int Width { get; }
    public int Thickness { get; }
    public TextOrientation Orientation { get; }

    /// <summary>Span length along the line's primary reading axis.</summary>
    public int Length => Width;
}

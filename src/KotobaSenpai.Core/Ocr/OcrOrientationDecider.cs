using KotobaSenpai.Core.Geometry;

namespace KotobaSenpai.Core.Ocr;

/// <summary>Structured summary of a text-box orientation routing evaluation.</summary>
public readonly record struct OcrOrientationDecision(
    TextOrientation Orientation,
    int HorizontalBoxCount,
    long HorizontalArea,
    int VerticalBoxCount,
    long VerticalArea);

/// <summary>
/// Pure routing policy that decides whether a frame should be processed as horizontal or vertical text
/// from abstract detected bounding boxes, completely decoupled from any specific OCR engine.
/// </summary>
public static class OcrOrientationDecider
{
    public const float VerticalAspectRatioThreshold = 1.25f;

    /// <summary>
    /// Evaluates detected text boxes and chooses <see cref="TextOrientation.Vertical"/> when strongly vertical boxes
    /// dominate by total area, when no horizontal boxes exist, or when no valid boxes were detected at all (recall net).
    /// Ambiguous boxes with <c>1.0 &lt; height / width &lt;= 1.25</c> and degenerate rects are ignored.
    /// </summary>
    public static OcrOrientationDecision Evaluate(IReadOnlyList<ScreenRect> detectedBoxes)
    {
        ArgumentNullException.ThrowIfNull(detectedBoxes);

        var horizontalCount = 0;
        var verticalCount = 0;
        long horizontalArea = 0;
        long verticalArea = 0;

        for (var i = 0; i < detectedBoxes.Count; i++)
        {
            var box = detectedBoxes[i];
            if (box.Width <= 0 || box.Height <= 0)
                continue;

            var area = (long)box.Width * box.Height;
            if (box.Width >= box.Height)
            {
                horizontalCount++;
                horizontalArea += area;
            }
            else if (box.Height > box.Width * VerticalAspectRatioThreshold)
            {
                verticalCount++;
                verticalArea += area;
            }
        }

        var useVertical = (verticalCount > 0 && (horizontalCount == 0 || verticalArea > horizontalArea))
            || (horizontalCount == 0 && verticalCount == 0);
        return new OcrOrientationDecision(
            useVertical ? TextOrientation.Vertical : TextOrientation.Horizontal,
            horizontalCount,
            horizontalArea,
            verticalCount,
            verticalArea);
    }

    /// <summary>Decides the preferred reading orientation for <paramref name="detectedBoxes"/>.</summary>
    public static TextOrientation Decide(IReadOnlyList<ScreenRect> detectedBoxes)
        => Evaluate(detectedBoxes).Orientation;
}

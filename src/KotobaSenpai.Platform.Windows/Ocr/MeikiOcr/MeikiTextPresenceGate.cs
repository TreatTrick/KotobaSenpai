using KotobaSenpai.Core.Geometry;

namespace KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

/// <summary>
/// meikiocr-typed facade over <see cref="OcrTextPresenceFilter"/>, keeping existing box-index filtering semantics
/// without duplicating pixel-level logic.
/// </summary>
internal static class MeikiTextPresenceGate
{
    internal readonly record struct Thresholds(
        float MinMeanHorizontalGradient,
        float StrongEdgeDelta,
        float MinStrongEdgeRatio,
        int MinLuminanceRange,
        float MinOtsuVariance,
        int MinWideTransitions,
        int MinNarrowTransitions)
    {
        public Thresholds()
            : this(3.5f, 18.0f, 0.02f, 24, 80.0f, 4, 2)
        {
        }

        internal OcrTextPresenceFilter.Thresholds ToShared()
            => new(
                MinMeanHorizontalGradient,
                StrongEdgeDelta,
                MinStrongEdgeRatio,
                MinLuminanceRange,
                MinOtsuVariance,
                MinWideTransitions,
                MinNarrowTransitions);
    }

    internal static Thresholds DefaultThresholds { get; } = new();

    internal static List<int> FilterBoxes(
        ReadOnlySpan<byte> bgra32,
        int frameWidth,
        int frameHeight,
        IReadOnlyList<MeikiBox> boxes,
        IReadOnlyList<int> horizontalIndices,
        out int rejectedCount,
        Thresholds? thresholds = null)
    {
        var accepted = new List<int>(horizontalIndices.Count);
        rejectedCount = 0;

        foreach (var index in horizontalIndices)
        {
            if (HasTextPresence(bgra32, frameWidth, frameHeight, boxes[index], thresholds))
                accepted.Add(index);
            else
                rejectedCount++;
        }

        return accepted;
    }

    internal static bool HasTextPresence(
        ReadOnlySpan<byte> bgra32,
        int frameWidth,
        int frameHeight,
        MeikiBox box,
        Thresholds? thresholds = null)
    {
        var width = box.X2 - box.X1;
        var height = box.Y2 - box.Y1;
        if (width < 2 || height < 2)
            return false;

        var rect = new ScreenRect(box.X1, box.Y1, width, height);
        return OcrTextPresenceFilter.HasTextPresence(bgra32, frameWidth, frameHeight, rect, thresholds?.ToShared());
    }
}

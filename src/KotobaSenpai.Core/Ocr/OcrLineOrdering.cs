using KotobaSenpai.Core.Geometry;

namespace KotobaSenpai.Core.Ocr;

/// <summary>
/// Orders OCR lines and characters into natural Japanese reading order:
/// horizontal lines preserve their upstream order; vertical lines are sorted into columns from right to left,
/// with lines and characters ordered top to bottom inside each column.
/// </summary>
public static class OcrLineOrdering
{
    private const double ColumnOverlapThreshold = 0.35;

    /// <summary>
    /// Orders <paramref name="lines"/> for downstream segmentation and AI sentence stitching.
    /// Horizontal-only inputs are returned unchanged for zero regression.
    /// </summary>
    public static IReadOnlyList<OcrLine> OrderForReading(IReadOnlyList<OcrLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count == 0 || lines.All(line => line.Orientation == TextOrientation.Horizontal))
            return lines;

        var verticalLines = new List<OcrLine>();
        var horizontalLines = new List<OcrLine>();
        foreach (var line in lines)
        {
            if (line.Orientation == TextOrientation.Vertical)
                verticalLines.Add(SortVerticalCharacters(line));
            else
                horizontalLines.Add(line);
        }

        var orderedVertical = OrderVerticalColumns(verticalLines);
        if (horizontalLines.Count == 0)
            return orderedVertical;

        // Mixed-orientation frames keep vertical columns in RTL reading order followed by horizontal lines
        // in their original order so SentenceSegmenter never fuses incompatible orientations.
        var combined = new List<OcrLine>(orderedVertical.Count + horizontalLines.Count);
        combined.AddRange(orderedVertical);
        combined.AddRange(horizontalLines);
        return combined;
    }

    /// <summary>Sorts characters inside a vertical line top-to-bottom (ascending Y, tie-broken by X).</summary>
    public static OcrLine SortVerticalCharacters(OcrLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.Orientation != TextOrientation.Vertical || line.Words.Count <= 1)
            return line;

        var sorted = line.Words
            .OrderBy(word => word.FrameBounds.Y)
            .ThenBy(word => word.FrameBounds.X)
            .ToArray();
        return new OcrLine(sorted, line.Orientation);
    }

    private static IReadOnlyList<OcrLine> OrderVerticalColumns(List<OcrLine> verticalLines)
    {
        if (verticalLines.Count <= 1)
            return verticalLines;

        var columns = new List<VerticalColumn>();
        var emptyLines = new List<OcrLine>();
        foreach (var item in verticalLines
            .Select((line, index) => (Line: line, Index: index, Bounds: ComputeBounds(line))))
        {
            if (item.Bounds is not { } bounds)
            {
                emptyLines.Add(item.Line);
                continue;
            }
            columns.Add(new VerticalColumn(item.Line, bounds, item.Index));
        }

        // Cluster columns right-to-left using horizontal overlap against each column's representative anchor
        // so slightly jittered segments stay together without chaining across neighboring columns.
        var merged = new List<VerticalColumn>();
        foreach (var single in columns.OrderByDescending(c => c.AnchorBounds.Right).ThenBy(c => c.AnchorBounds.Y).ThenBy(c => c.MinIndex))
        {
            VerticalColumn? matched = null;
            double bestOverlap = 0;
            foreach (var column in merged)
            {
                var overlap = TextFlowGeometry.HorizontalOverlapRatio(column.AnchorBounds, single.AnchorBounds);
                if (overlap >= ColumnOverlapThreshold && overlap > bestOverlap)
                {
                    bestOverlap = overlap;
                    matched = column;
                }
            }

            if (matched is not null)
                matched.Add(single.Items[0].Line, single.AnchorBounds, single.MinIndex);
            else
                merged.Add(single);
        }

        var result = new List<OcrLine>(verticalLines.Count);
        foreach (var column in merged.OrderByDescending(col => col.MeanCenterX).ThenBy(col => col.MinIndex))
        {
            foreach (var entry in column.Items.OrderBy(item => item.Bounds.Y).ThenBy(item => item.Index))
                result.Add(entry.Line);
        }
        result.AddRange(emptyLines);
        return result;
    }

    private static ScreenRect? ComputeBounds(OcrLine line)
    {
        if (line.Words.Count == 0)
            return null;

        int x1 = int.MaxValue, y1 = int.MaxValue, x2 = int.MinValue, y2 = int.MinValue;
        foreach (var word in line.Words)
        {
            var b = word.FrameBounds;
            x1 = Math.Min(x1, b.X);
            y1 = Math.Min(y1, b.Y);
            x2 = Math.Max(x2, b.Right);
            y2 = Math.Max(y2, b.Bottom);
        }
        var width = x2 - x1;
        var height = y2 - y1;
        return width > 0 && height > 0 ? new ScreenRect(x1, y1, width, height) : null;
    }

    private sealed class VerticalColumn
    {
        private double _sumCenterX;

        public VerticalColumn(OcrLine line, ScreenRect bounds, int index)
        {
            Items.Add((line, bounds, index));
            AnchorBounds = bounds;
            _sumCenterX = bounds.X + bounds.Width / 2d;
            MinIndex = index;
        }

        public List<(OcrLine Line, ScreenRect Bounds, int Index)> Items { get; } = [];
        public ScreenRect AnchorBounds { get; }
        public int MinIndex { get; private set; }
        public double MeanCenterX => _sumCenterX / Items.Count;

        public void Add(OcrLine line, ScreenRect bounds, int index)
        {
            Items.Add((line, bounds, index));
            _sumCenterX += bounds.X + bounds.Width / 2d;
            MinIndex = Math.Min(MinIndex, index);
        }
    }
}

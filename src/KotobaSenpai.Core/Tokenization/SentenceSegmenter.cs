using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;

namespace KotobaSenpai.Core.Tokenization;

/// <summary>
/// Divides OCR lines into sentence segments. Adjacent lines are merged into one segment unless the previous line ends
/// with sentence-final punctuation, a new quoted dialogue begins after a closing quote, orientations differ, or there is
/// a paragraph/column gap. A wrapped sentence stays one segment so cross-line words are not split. Cross-segment token
/// references are forbidden to avoid joining unrelated blocks.
/// Closing quotation marks do not hide preceding sentence-final punctuation, including ASCII question/exclamation marks.
/// </summary>
public sealed class SentenceSegmenter
{
    private static readonly string SentenceFinalPunctuation = "。！？…‥．?!";
    private static readonly string ClosingQuotationMarks = "」』”’\"'";

    /// <summary>Gap factor treated as a paragraph/column break (relative to the previous line's cross-axis thickness).</summary>
    private const double ParagraphGapFactor = 1.5;

    public IReadOnlyList<SentenceSegment> Segment(IReadOnlyList<OcrLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var segments = new List<SentenceSegment>();
        var current = new List<int>();
        var previousBounds = default(LineBounds);

        for (int i = 0; i < lines.Count; i++)
        {
            var bounds = ComputeBounds(lines[i]);
            if (current.Count > 0 && ShouldBreak(previousBounds, lines[i - 1], bounds, lines[i]))
            {
                segments.Add(new SentenceSegment(current.ToArray()));
                current = new List<int>();
            }
            current.Add(i);
            previousBounds = bounds;
        }

        if (current.Count > 0)
            segments.Add(new SentenceSegment(current.ToArray()));
        return segments;
    }

    private static bool ShouldBreak(LineBounds previous, OcrLine previousLine, LineBounds next, OcrLine nextLine)
    {
        if (previousLine.Words.Count == 0
            || previousLine.Orientation != nextLine.Orientation
            || IsSentenceFinal(previousLine.Text)
            || StartsNewDialogue(previousLine.Text, nextLine.Text))
            return true;

        if (previous.Width <= 0 || previous.Height <= 0 || next.Width <= 0 || next.Height <= 0)
            return true;

        var orientation = previousLine.Orientation;
        var previousRect = previous.ToScreenRect();
        var nextRect = next.ToScreenRect();
        if (orientation == TextOrientation.Vertical
            && TextFlowGeometry.HorizontalOverlapRatio(previousRect, nextRect) >= 0.35)
        {
            var verticalGap = nextRect.Y - previousRect.Bottom;
            return verticalGap > Math.Max(1, previousRect.Width) * ParagraphGapFactor;
        }
        var gap = TextFlowGeometry.GetGap(previousRect, nextRect, orientation);
        var thickness = TextFlowGeometry.GetLineThickness(previousRect, orientation);
        return gap > Math.Max(1, thickness) * ParagraphGapFactor;
    }

    private static bool StartsNewDialogue(string previous, string next)
    {
        var ending = previous.TrimEnd().TrimEnd('、', '，', ',');
        var beginning = next.TrimStart();
        // Separate speakers even when the preceding dialogue has no terminal punctuation.
        return ending.Length > 0 && "」』".Contains(ending[^1])
            && beginning.Length > 0 && "「『".Contains(beginning[0]);
    }

    internal static bool IsSentenceFinal(string text)
    {
        var trimmed = text.TrimEnd();
        // OCR may return ASCII punctuation and keep the dialogue's closing quotation marks.
        while (trimmed.Length > 0 && ClosingQuotationMarks.Contains(trimmed[^1]))
            trimmed = trimmed[..^1].TrimEnd();
        if (trimmed.Length == 0)
            return true;
        var last = trimmed[^1];
        return SentenceFinalPunctuation.Contains(last);
    }

    private static LineBounds ComputeBounds(OcrLine line)
    {
        if (line.Words.Count == 0)
            return new LineBounds(0, 0, 0, 0);

        int x1 = int.MaxValue, y1 = int.MaxValue, x2 = int.MinValue, y2 = int.MinValue;
        foreach (var word in line.Words)
        {
            var b = word.FrameBounds;
            x1 = Math.Min(x1, b.X);
            y1 = Math.Min(y1, b.Y);
            x2 = Math.Max(x2, b.Right);
            y2 = Math.Max(y2, b.Bottom);
        }
        return new LineBounds(x1, y1, x2, y2);
    }

    private readonly record struct LineBounds(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Math.Max(0, Right - Left);
        public int Height => Math.Max(0, Bottom - Top);
        public ScreenRect ToScreenRect() => new(Left, Top, Width, Height);
    }
}

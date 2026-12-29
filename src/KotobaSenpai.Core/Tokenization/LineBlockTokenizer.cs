using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Geometry;
using System.Text;

namespace KotobaSenpai.Core.Tokenization;

/// <summary>
/// Tokenizes a block of OCR lines as one merged text so a word split across lines becomes a single token, then maps each
/// token's offset back to the original lines' character boxes. A cross-line token therefore carries one <see cref="LineSegment"/>
/// per line it spans. Shared by the overlay grouping and the LLM request builder so both see the same word boundaries.
/// </summary>
public static class LineBlockTokenizer
{
    /// <summary>One token and the character boxes it covers, split per line (a cross-line token has &gt;1 segment).</summary>
    public sealed record SplitToken(Token Token, IReadOnlyList<LineSegment> Segments);

    /// <summary>The boxes a token covers on a single line, including their offset within the token surface.</summary>
    public sealed record LineSegment(int LineIndex, IReadOnlyList<ScreenRect> Boxes)
    {
        public int SurfaceOffset { get; init; }

        public int SurfaceLength { get; init; }
    }

    public static IReadOnlyList<SplitToken> Tokenize(ITokenizer tokenizer, IReadOnlyList<OcrLine> lines)
    {
        ArgumentNullException.ThrowIfNull(tokenizer);
        ArgumentNullException.ThrowIfNull(lines);

        // Concatenate the lines into one text (no separator, so the tokenizer sees continuous text). Track each line's
        // start offset so a token's merged-text offset can be split back across lines.
        var merged = new StringBuilder();
        var lineStarts = new int[lines.Count + 1];
        var lineWordRanges = new (int Start, int End, ScreenRect Bounds)[lines.Count][];
        for (int i = 0; i < lines.Count; i++)
        {
            lineStarts[i] = merged.Length;
            merged.Append(lines[i].Text);

            var words = lines[i].Words;
            var ranges = new (int Start, int End, ScreenRect Bounds)[words.Count];
            var utf16Offset = 0;
            for (int w = 0; w < words.Count; w++)
            {
                var nextOffset = utf16Offset + words[w].Text.Length;
                ranges[w] = (utf16Offset, nextOffset, words[w].FrameBounds);
                utf16Offset = nextOffset;
            }
            lineWordRanges[i] = ranges;
        }
        lineStarts[lines.Count] = merged.Length;

        var result = new List<SplitToken>();
        foreach (var token in tokenizer.Tokenize(merged.ToString()))
        {
            int start = token.StartOffset, end = start + token.Surface.Length;
            var segments = new List<LineSegment>();
            for (int li = 0; li < lines.Count && start < end; li++)
            {
                int localStart = Math.Max(start, lineStarts[li]) - lineStarts[li];
                int localEnd = Math.Min(end, lineStarts[li + 1]) - lineStarts[li];
                if (localStart >= localEnd)
                    continue;
                // Match by UTF-16 span so non-BMP surrogate pairs (length 2) never shift later word boxes.
                var boxes = new List<ScreenRect>();
                foreach (var wordRange in lineWordRanges[li])
                {
                    if (wordRange.End <= localStart)
                        continue;
                    if (wordRange.Start >= localEnd)
                        break;
                    boxes.Add(wordRange.Bounds);
                }
                if (boxes.Count > 0)
                {
                    var surfaceOffset = Math.Max(start, lineStarts[li]) - token.StartOffset;
                    segments.Add(new LineSegment(li, boxes)
                    {
                        SurfaceOffset = surfaceOffset,
                        SurfaceLength = localEnd - localStart,
                    });
                }
            }
            if (segments.Count > 0)
                result.Add(new SplitToken(token, segments));
        }
        return result;
    }

    /// <summary>Returns one rect per line (the union of the subset tokens' boxes on that line), for a span's tokens.</summary>
    public static IReadOnlyList<ScreenRect> RectsForTokens(
        IReadOnlyList<SplitToken> splitTokens,
        IEnumerable<Token> tokenSubset)
    {
        var byToken = splitTokens.ToDictionary(st => st.Token);
        var byLine = tokenSubset
            .SelectMany(token => byToken[token].Segments)
            .GroupBy(segment => segment.LineIndex)
            .OrderBy(group => group.Key);
        return byLine
            .Select(group => Union(group.SelectMany(segment => segment.Boxes)))
            .ToArray();
    }

    private static ScreenRect Union(IEnumerable<ScreenRect> boxes)
    {
        int x1 = int.MaxValue, y1 = int.MaxValue, x2 = 0, y2 = 0;
        foreach (var b in boxes)
        {
            x1 = Math.Min(x1, b.X);
            y1 = Math.Min(y1, b.Y);
            x2 = Math.Max(x2, b.Right);
            y2 = Math.Max(y2, b.Bottom);
        }
        return new ScreenRect(x1, y1, x2 - x1, y2 - y1);
    }
}

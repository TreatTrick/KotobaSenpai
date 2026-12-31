using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.TextAnalysis;

/// <summary>Geometry for one contiguous source-token range on one OCR line.</summary>
public sealed record AnalyzedTokenLine(
    int LineIndex,
    int SurfaceOffset,
    int SurfaceLength,
    ScreenRect Bounds);

/// <summary>One tokenized morpheme within a sentence segment, carrying its mapped OCR character boxes.</summary>
public sealed record AnalyzedToken(
    int TokenIndex,
    int LineIndex,
    int BlockTokenIndex,
    Token Token,
    IReadOnlyList<ScreenRect> Boxes,
    IReadOnlyList<LineBlockTokenizer.LineSegment> Segments,
    TextOrientation Orientation = TextOrientation.Horizontal);

/// <summary>One locally resolved dictionary span within a sentence segment, with a single authoritative <see cref="SpanIndex"/>.</summary>
public sealed record AnalyzedSpan(
    int SpanIndex,
    LookupSpan Span,
    IReadOnlyList<int> TokenIndices,
    IReadOnlyList<ScreenRect> Rects,
    IReadOnlyList<IReadOnlyList<AnalyzedTokenLine>> SourceTokenLines);

/// <summary>Single-pass tokenization and dictionary span resolution result for one sentence segment.</summary>
public sealed record AnalyzedSegment(
    SentenceSegment Segment,
    string SegmentText,
    IReadOnlyList<AnalyzedToken> Tokens,
    IReadOnlyList<AnalyzedSpan> Spans,
    TextOrientation Orientation = TextOrientation.Horizontal);

/// <summary>
/// Tokenizes a sentence segment's merged lines and resolves dictionary spans once per segment so both overlay grouping
/// and phrase-analysis requests share the exact same tokens, geometry, and <see cref="AnalyzedSpan.SpanIndex"/>.
/// </summary>
public sealed class LocalSegmentAnalyzer(ITokenizer tokenizer, ITokenSpanResolver? spanResolver = null)
{
    private readonly ITokenizer _tokenizer = tokenizer ?? throw new ArgumentNullException(nameof(tokenizer));
    private readonly ITokenSpanResolver? _spanResolver = spanResolver;

    /// <summary>Tokenizes a segment without running dictionary span resolution.</summary>
    public IReadOnlyList<AnalyzedToken> TokenizeOnly(IReadOnlyList<OcrLine> lines, SentenceSegment segment)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(segment);

        var block = segment.LineIndices.Select(lineIndex => lines[lineIndex]).ToArray();
        var splitTokens = LineBlockTokenizer.Tokenize(_tokenizer, block);
        return BuildAnalyzedTokens(block, splitTokens, out _);
    }

    /// <summary>Runs tokenization and optional dictionary span resolution once for a sentence segment.</summary>
    public AnalyzedSegment Analyze(IReadOnlyList<OcrLine> lines, SentenceSegment segment)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(segment);

        var block = segment.LineIndices.Select(lineIndex => lines[lineIndex]).ToArray();
        var segmentText = string.Concat(block.Select(line => line.Text));
        var splitTokens = LineBlockTokenizer.Tokenize(_tokenizer, block);
        var analyzedTokens = BuildAnalyzedTokens(block, splitTokens, out var tokenIndexByToken);

        var spans = new List<AnalyzedSpan>();
        if (_spanResolver is not null)
        {
            var byToken = splitTokens.ToDictionary(st => st.Token);
            foreach (var span in _spanResolver.Resolve(splitTokens.Select(st => st.Token).ToArray()))
            {
                var tokenIndices = span.Tokens
                    .Where(token => tokenIndexByToken.TryGetValue(token, out _))
                    .Select(token => tokenIndexByToken[token])
                    .ToArray();
                if (tokenIndices.Length == 0)
                    continue;

                var rects = LineBlockTokenizer.RectsForTokens(splitTokens, span.Tokens);
                if (rects.Count == 0)
                    continue;

                var sourceTokenLines = span.Tokens
                    .Select(token => (IReadOnlyList<AnalyzedTokenLine>)byToken[token].Segments
                        .Select(line => new AnalyzedTokenLine(
                            line.LineIndex,
                            line.SurfaceOffset,
                            line.SurfaceLength,
                            Union(line.Boxes)))
                        .ToArray())
                    .ToArray();

                spans.Add(new AnalyzedSpan(spans.Count, span, tokenIndices, rects, sourceTokenLines));
            }
        }

        var orientation = block.Length > 0 ? block[0].Orientation : TextOrientation.Horizontal;
        return new AnalyzedSegment(segment, segmentText, analyzedTokens, spans, orientation);
    }

    private static List<AnalyzedToken> BuildAnalyzedTokens(
        IReadOnlyList<OcrLine> block,
        IReadOnlyList<LineBlockTokenizer.SplitToken> splitTokens,
        out Dictionary<Token, int> tokenIndexByToken)
    {
        var tokens = new List<AnalyzedToken>(splitTokens.Count);
        // Keyed by value so a resolver returning equivalent (not identical) token instances still maps; identical duplicate
        // values in one segment are vanishingly rare and spans are contiguous, so the last-id fallback is acceptable.
        tokenIndexByToken = new Dictionary<Token, int>();
        var tokenIndex = 0;
        for (var i = 0; i < splitTokens.Count; i++)
        {
            var splitToken = splitTokens[i];
            var boxes = splitToken.Segments.SelectMany(segment => segment.Boxes).ToArray();
            if (boxes.Length == 0)
                continue;

            var lineIndex = splitToken.Segments[0].LineIndex;
            var orientation = lineIndex >= 0 && lineIndex < block.Count
                ? block[lineIndex].Orientation
                : TextOrientation.Horizontal;
            tokens.Add(new AnalyzedToken(
                tokenIndex,
                lineIndex,
                i,
                splitToken.Token,
                boxes,
                splitToken.Segments,
                orientation));
            tokenIndexByToken[splitToken.Token] = tokenIndex;
            tokenIndex++;
        }

        return tokens;
    }

    private static ScreenRect Union(IEnumerable<ScreenRect> boxes)
    {
        int x1 = int.MaxValue, y1 = int.MaxValue, x2 = int.MinValue, y2 = int.MinValue;
        foreach (var box in boxes)
        {
            x1 = Math.Min(x1, box.X);
            y1 = Math.Min(y1, box.Y);
            x2 = Math.Max(x2, box.Right);
            y2 = Math.Max(y2, box.Bottom);
        }
        return new ScreenRect(x1, y1, x2 - x1, y2 - y1);
    }
}

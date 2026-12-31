using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TextAnalysis;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.WordGrouping;

/// <summary>
/// Groups OCR characters into words by projecting analyzed segment spans (or tokenizing each segment once through
/// <see cref="LocalSegmentAnalyzer"/> when called directly) so a word split across lines becomes a single word with one
/// rect per line. Word boundaries and geometry are resolved by the injected <see cref="ITokenSpanResolver"/>.
/// </summary>
public sealed class WordGroupingService : IOcrWordGroupingService
{
    private readonly SentenceSegmenter _segmenter;
    private readonly LocalSegmentAnalyzer _analyzer;

    public WordGroupingService(ITokenizer tokenizer, SentenceSegmenter segmenter, ITokenSpanResolver spanResolver)
        : this(new LocalSegmentAnalyzer(
            tokenizer ?? throw new ArgumentNullException(nameof(tokenizer)),
            spanResolver ?? throw new ArgumentNullException(nameof(spanResolver))), segmenter)
    {
    }

    public WordGroupingService(LocalSegmentAnalyzer analyzer, SentenceSegmenter segmenter)
    {
        _analyzer = analyzer ?? throw new ArgumentNullException(nameof(analyzer));
        _segmenter = segmenter ?? throw new ArgumentNullException(nameof(segmenter));
    }

    public IReadOnlyList<GroupedWord> Group(IReadOnlyList<OcrLine> lines, IReadOnlyList<SentenceSegment>? segments = null)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var targetSegments = segments ?? _segmenter.Segment(lines);
        var analyzed = new AnalyzedSegment[targetSegments.Count];
        for (var i = 0; i < targetSegments.Count; i++)
            analyzed[i] = _analyzer.Analyze(lines, targetSegments[i]);

        return Group(analyzed);
    }

    public IReadOnlyList<GroupedWord> Group(IReadOnlyList<AnalyzedSegment> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);

        var result = new List<GroupedWord>();
        foreach (var segment in segments)
        {
            foreach (var span in segment.Spans)
            {
                var sourceTokenLines = span.SourceTokenLines
                    .Select(lines => (IReadOnlyList<SourceTokenLineGeometry>)lines
                        .Select(line => new SourceTokenLineGeometry(
                            line.LineIndex,
                            line.SurfaceOffset,
                            line.SurfaceLength,
                            line.Bounds))
                        .ToArray())
                    .ToArray();
                result.Add(new GroupedWord(span.Span, span.Rects, sourceTokenLines)
                    .WithOrientation(segment.Orientation)
                    .WithSegment(segment.Segment.SegmentId, span.SpanIndex));
            }
        }
        return result;
    }
}

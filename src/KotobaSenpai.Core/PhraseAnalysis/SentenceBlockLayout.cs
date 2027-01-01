using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TextAnalysis;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>Retains completed sentence boundaries and binds their tokens to the current OCR layout.</summary>
internal sealed class SentenceBlockLayout(
    SentenceSegmenter segmenter,
    SentenceTokenBuilder tokenBuilder,
    ParticleGlossaryService? particleGlossary = null)
{
    private readonly SentenceSegmenter _segmenter = segmenter;
    private readonly SentenceTokenBuilder _tokenBuilder = tokenBuilder;

    public PhraseAnalysisPlan Prepare(Guid recognitionId, long epoch, IReadOnlyList<OcrLine> lines,
        IReadOnlyList<PhraseAnalysisRequest> boundaries, string language, bool translation,
        bool skipParticleGlossary = false, bool isLocalDictionaryMode = false)
    {
        var (layout, segments) = PreserveCompletedBlocks(OcrTextNormalizer.RemoveStrayLineSeparators(lines), boundaries);
        var analyzedSegments = new AnalyzedSegment[segments.Count];
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            var segmentText = string.Concat(segment.LineIndices.Select(lineIndex => layout[lineIndex].Text));
            var orientation = segment.LineIndices.Count > 0
                ? layout[segment.LineIndices[0]].Orientation
                : Core.Geometry.TextOrientation.Horizontal;
            analyzedSegments[i] = JapaneseText.ContainsJapanese(segmentText)
                ? _tokenBuilder.AnalyzeSegment(layout, segment)
                : new AnalyzedSegment(segment, segmentText, [], [], orientation);
        }

        var requests = isLocalDictionaryMode
            ? []
            : BuildRequests(recognitionId, analyzedSegments, boundaries, language, translation, skipParticleGlossary);

        return new PhraseAnalysisPlan(recognitionId, epoch, layout, segments, analyzedSegments,
            requests,
            language,
            translation,
            isLocalDictionaryMode);
    }

    private IReadOnlyList<PhraseAnalysisRequest> BuildRequests(Guid recognitionId,
        IReadOnlyList<AnalyzedSegment> analyzedSegments, IReadOnlyList<PhraseAnalysisRequest> previous,
        string language, bool translation, bool skipParticleGlossary)
    {
        // One snapshot per prepared frame: it both decides what to omit from the prompt and what to synthesize locally.
        // Resolved lazily on the first segment that really becomes a request, because a warmup is a provider call and a
        // frame with no Japanese text (or no mappable token) must not trigger one.
        IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry>? basicGlossary = null;
        var glossaryResolved = false;

        var requests = new List<PhraseAnalysisRequest>();
        foreach (var analyzed in analyzedSegments)
        {
            var segmentText = analyzed.SegmentText;
            if (!JapaneseText.ContainsJapanese(segmentText))
                continue;

            var segmentTokens = SentenceTokenBuilder.Build(analyzed);
            if (segmentTokens.References.Count == 0)
                continue;

            if (!glossaryResolved)
            {
                glossaryResolved = true;
                if (!skipParticleGlossary && particleGlossary is not null && particleGlossary.TryGetEntries(language, out var entries))
                    basicGlossary = entries;
            }

            var segment = analyzed.Segment;
            // Compare against the original analysis so successive one-character edits cannot drift indefinitely.
            var prior = previous.FirstOrDefault(item => item.SegmentId == segment.SegmentId
                && item.ExplanationLanguage == language && item.IncludeSentenceTranslation == translation
                && OcrTextNormalizer.IsSmallOcrVariant(item.AnalysisText, segmentText));
            requests.Add(new PhraseAnalysisRequest(
                recognitionId,
                segment.SegmentId,
                segmentText,
                segmentTokens.References,
                segmentTokens.LocalSpans,
                language, translation)
            {
                AnalysisText = prior?.AnalysisText ?? segmentText,
                BasicGlossary = basicGlossary,
            });
        }
        return requests;
    }

    private (IReadOnlyList<OcrLine> Lines, IReadOnlyList<SentenceSegment> Segments) PreserveCompletedBlocks(
        IReadOnlyList<OcrLine> source, IReadOnlyList<PhraseAnalysisRequest> boundaries)
    {
        if (boundaries.Count == 0) return (source, _segmenter.Segment(source));

        var retained = SentenceBoundaryMatcher.FindRetainedRanges(source, boundaries, _tokenBuilder);
        if (retained.Count == 0) return (source, _segmenter.Segment(source));

        var totalLength = source.Sum(line => line.Text.Length);
        var layout = new List<OcrLine>();
        var segments = new List<SentenceSegment>();
        var offset = 0;
        foreach (var range in retained)
        {
            AppendRange(offset, range.Start, false);
            AppendRange(range.Start, range.End, true);
            offset = range.End;
        }
        AppendRange(offset, totalLength, false);
        return (layout, segments);

        void AppendRange(int start, int end, bool completed)
        {
            if (start == end) return;
            var fragment = SliceLines(source, start, end);
            var firstLine = layout.Count;
            layout.AddRange(fragment);
            var blocks = completed ? [new SentenceSegment(Enumerable.Range(0, fragment.Count).ToArray())]
                : _segmenter.Segment(fragment);
            segments.AddRange(blocks.Select(block => new SentenceSegment(block.LineIndices.Select(index => index + firstLine).ToArray())));
        }
    }

    private static IReadOnlyList<OcrLine> SliceLines(IReadOnlyList<OcrLine> lines, int start, int end)
    {
        var result = new List<OcrLine>();
        var offset = 0;
        foreach (var line in lines)
        {
            var words = new List<OcrWord>();
            foreach (var word in line.Words)
            {
                var wordStart = offset;
                offset += word.Text.Length;
                if (wordStart >= start && offset <= end) words.Add(word);
            }
            if (words.Count > 0) result.Add(new OcrLine(words, line.Orientation));
        }
        return result;
    }
}

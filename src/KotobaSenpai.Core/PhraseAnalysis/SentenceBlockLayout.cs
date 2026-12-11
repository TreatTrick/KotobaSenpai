using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>Retains completed sentence boundaries and binds their tokens to the current OCR layout.</summary>
internal sealed class SentenceBlockLayout(SentenceSegmenter segmenter, SentenceTokenBuilder tokenBuilder)
{
    private static readonly char[] OpeningDialogueQuotes = ['「', '『'];
    private static readonly char[] ClosingDialogueQuotes = ['」', '』'];
    private readonly SentenceSegmenter _segmenter = segmenter;
    private readonly SentenceTokenBuilder _tokenBuilder = tokenBuilder;

    public PhraseAnalysisPlan Prepare(Guid recognitionId, long epoch, IReadOnlyList<OcrLine> lines,
        IReadOnlyList<PhraseAnalysisRequest> boundaries, string language, bool translation)
    {
        var (layout, segments) = PreserveCompletedBlocks(lines, boundaries);
        return new PhraseAnalysisPlan(recognitionId, epoch, layout, segments,
            BuildRequests(recognitionId, layout, segments, language, translation));
    }

    private IReadOnlyList<PhraseAnalysisRequest> BuildRequests(Guid recognitionId, IReadOnlyList<OcrLine> lines,
        IReadOnlyList<SentenceSegment> segments, string language, bool translation)
    {
        var requests = new List<PhraseAnalysisRequest>();
        foreach (var segment in segments)
        {
            var segmentText = string.Concat(segment.LineIndices.Select(i => lines[i].Text));
            if (!JapaneseText.ContainsJapanese(segmentText))
                continue;

            var segmentTokens = _tokenBuilder.Build(lines, segment);
            if (segmentTokens.References.Count == 0)
                continue;

            requests.Add(new PhraseAnalysisRequest(
                recognitionId,
                segment.SegmentId,
                segmentText,
                segmentTokens.References,
                segmentTokens.LocalSpans,
                language, translation));
        }
        return requests;
    }

    private (IReadOnlyList<OcrLine> Lines, IReadOnlyList<SentenceSegment> Segments) PreserveCompletedBlocks(
        IReadOnlyList<OcrLine> source, IReadOnlyList<PhraseAnalysisRequest> boundaries)
    {
        if (boundaries.Count == 0) return (source, _segmenter.Segment(source));

        var text = string.Concat(source.Select(line => line.Text));
        var allTokens = _tokenBuilder.Build(source,
            new SentenceSegment(Enumerable.Range(0, source.Count).ToArray())).References;
        var retained = new List<(int Start, int End)>();

        foreach (var boundary in boundaries)
        {
            if (!TryFindMatchingRange(boundary, allTokens, out var range)) continue;
            if (retained.Any(existing => range.Start < existing.End && existing.Start < range.End)) continue;
            retained.Add(range);
        }

        if (retained.Count == 0) return (source, _segmenter.Segment(source));

        retained.Sort((left, right) => left.Start.CompareTo(right.Start));
        var layout = new List<OcrLine>();
        var segments = new List<SentenceSegment>();
        var offset = 0;
        foreach (var range in retained)
        {
            AppendRange(offset, range.Start, false);
            AppendRange(range.Start, range.End, true);
            offset = range.End;
        }
        AppendRange(offset, text.Length, false);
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

    private bool TryFindMatchingRange(PhraseAnalysisRequest boundary,
        IReadOnlyList<SentenceTokenReference> currentTokens, out (int Start, int End) range)
    {
        var expected = GetContentTokens(boundary.Tokens);
        for (var start = 0; start <= currentTokens.Count - expected.Count; start++)
        {
            if (expected.Count == 0 || !MatchesTokenWindow(expected, currentTokens, start)) continue;

            var first = start;
            var last = start + expected.Count - 1;
            var rangeStart = currentTokens[first].Token.StartOffset;
            var rangeEnd = currentTokens[last].Token.StartOffset + currentTokens[last].Token.Surface.Length;

            while (first > 0 && currentTokens[first - 1].Token.Surface.All(OpeningDialogueQuotes.Contains))
                rangeStart = currentTokens[--first].Token.StartOffset;
            while (last + 1 < currentTokens.Count
                && currentTokens[last + 1].Token.Surface.All(character => ClosingDialogueQuotes.Contains(character)
                    || "、。，,.".Contains(character)))
                rangeEnd = currentTokens[++last].Token.StartOffset + currentTokens[last].Token.Surface.Length;

            range = (rangeStart, rangeEnd);
            return true;
        }

        range = default;
        return false;
    }

    private static bool MatchesTokenWindow(IReadOnlyList<SentenceTokenReference> expected,
        IReadOnlyList<SentenceTokenReference> current, int start)
    {
        var expectedStart = expected[0].Token.StartOffset;
        var currentStart = current[start].Token.StartOffset;
        for (var index = 0; index < expected.Count; index++)
        {
            var left = expected[index].Token;
            var right = current[start + index].Token;
            if (!TokenIdentity(left, expectedStart).Equals(TokenIdentity(right, currentStart))) return false;
        }
        return true;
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
            if (words.Count > 0) result.Add(new OcrLine(words));
        }
        return result;
    }

    internal static bool HasCompletedBoundary(string text)
        => text.Length > 0 && (GetContentEnd(text) < text.Length || SentenceSegmenter.IsSentenceFinal(text));

    internal static string NormalizeSegmentText(string text)
        => text[..GetContentEnd(text)].TrimStart(OpeningDialogueQuotes);

    private static int GetContentEnd(string text)
    {
        var end = text.Length;
        // Only punctuation outside a closing dialogue quote is ignored; sentence punctuation remains significant.
        while (end > 0 && "、。，,.".Contains(text[end - 1])) end--;
        if (end == 0 || !ClosingDialogueQuotes.Contains(text[end - 1])) return text.Length;
        while (end > 0 && ClosingDialogueQuotes.Contains(text[end - 1])) end--;
        return end;
    }

    internal static IReadOnlyList<SentenceTokenReference> GetContentTokens(IReadOnlyList<SentenceTokenReference> tokens)
    {
        var start = 0;
        var end = tokens.Count;
        while (start < end && tokens[start].Token.Surface.All(OpeningDialogueQuotes.Contains)) start++;
        var text = string.Concat(tokens.Select(token => token.Token.Surface));
        var contentEnd = GetContentEnd(text);
        var remainingLength = text.Length;
        while (end > start && remainingLength - tokens[end - 1].Token.Surface.Length >= contentEnd)
        {
            remainingLength -= tokens[end - 1].Token.Surface.Length;
            end--;
        }
        return tokens.Skip(start).Take(end - start).ToArray();
    }

    internal static bool HaveMatchingContentTokens(IReadOnlyList<SentenceTokenReference> original, IReadOnlyList<SentenceTokenReference> current)
    {
        var left = GetContentTokens(original);
        var right = GetContentTokens(current);
        if (left.Count != right.Count) return false;
        if (left.Count == 0) return original.Select(token => token.Token).SequenceEqual(current.Select(token => token.Token));
        // Only the quote-induced offset changes; lexical metadata and offsets inside the content must agree.
        return left.Select(token => TokenIdentity(token.Token, left[0].Token.StartOffset))
            .SequenceEqual(right.Select(token => TokenIdentity(token.Token, right[0].Token.StartOffset)));
    }

    private static (string Surface, string Lemma, string OrthBase, string Reading, string BaseReading, string Pronunciation,
        PartsOfSpeech PartsOfSpeech, string ConjugationType, string ConjugationForm, string AType, int Offset)
        TokenIdentity(Token token, int contentStart)
        => (token.Surface, token.Lemma, token.OrthBase, token.Reading, token.BaseReading, token.Pronunciation,
            token.PartsOfSpeech, token.ConjugationType, token.ConjugationForm, token.AType, token.StartOffset - contentStart);

}

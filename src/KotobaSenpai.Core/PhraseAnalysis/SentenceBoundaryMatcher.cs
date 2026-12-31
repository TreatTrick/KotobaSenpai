using System.Text;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>Finds previously completed sentence character ranges in the current OCR layout.</summary>
internal static class SentenceBoundaryMatcher
{
    public static IReadOnlyList<(int Start, int End)> FindRetainedRanges(
        IReadOnlyList<OcrLine> source,
        IReadOnlyList<PhraseAnalysisRequest> boundaries,
        SentenceTokenBuilder tokenBuilder)
    {
        var lineTexts = source.Select(line => line.Text).ToArray();
        var text = string.Concat(lineTexts);
        var lineOrientations = new Dictionary<int, Core.Geometry.TextOrientation>(source.Count);
        for (var i = 0; i < source.Count; i++)
            lineOrientations[i] = source[i].Orientation;
        var allTokens = tokenBuilder.BuildReferencesOnly(source,
            new SentenceSegment(Enumerable.Range(0, source.Count).ToArray()));
        var retained = new List<(int Start, int End)>();

        foreach (var boundary in boundaries)
        {
            if (!OcrTextNormalizer.HasCompletedBoundary(boundary.AnalysisText)
                && !OcrTextNormalizer.HasCompletedBoundary(boundary.SegmentText))
                continue;
            if (!TryFindVariantRange(boundary, lineTexts, text, out var range)
                && !TryFindMatchingRange(boundary, allTokens, out range, lineOrientations))
                continue;
            if (retained.Any(existing => range.Start < existing.End && existing.Start < range.End))
                continue;
            retained.Add(range);
        }

        retained.Sort((left, right) => left.Start.CompareTo(right.Start));
        return retained;
    }

    // Match whole OCR lines first so an extra character cannot become a separate request or join the next sentence.
    public static bool TryFindVariantRange(
        PhraseAnalysisRequest previous,
        string[] lines,
        string text,
        out (int Start, int End) range)
    {
        range = default;
        var lineCount = previous.Tokens[^1].LineId + 1;
        var start = 0;
        var end = lines.Take(lineCount).Sum(line => line.Length);
        for (var i = 0; i + lineCount <= lines.Length; i++)
        {
            if (i > 0)
            {
                start += lines[i - 1].Length;
                end += lines[i + lineCount - 1].Length;
            }
            var candidate = text.AsSpan(start, end - start);
            if (candidate.SequenceEqual(previous.AnalysisText)) return false;
            var length = FindVariantLength(previous.AnalysisText, candidate);
            if (length == 0) continue;
            if (range.End != 0) return false;
            range = (start, start + length);
        }
        return range.End != 0;
    }

    public static bool TryFindMatchingRange(
        PhraseAnalysisRequest boundary,
        IReadOnlyList<SentenceTokenReference> currentTokens,
        out (int Start, int End) range,
        IReadOnlyDictionary<int, Core.Geometry.TextOrientation>? currentLineOrientations = null)
    {
        var expected = OcrTextNormalizer.GetContentTokens(boundary.Tokens);
        if (expected.Count == 0)
        {
            range = default;
            return false;
        }

        var exactMatches = new HashSet<(int Start, int End)>();
        for (var start = 0; start <= currentTokens.Count - expected.Count; start++)
        {
            if (TokenRebinder.MatchesTokenWindow(expected, currentTokens, start))
                exactMatches.Add(GetTokenRange(currentTokens, start, start + expected.Count - 1));
        }

        if (exactMatches.Count == 1)
        {
            range = exactMatches.Single();
            return true;
        }
        if (exactMatches.Count > 1)
        {
            range = default;
            return false;
        }

        // Keep sentence boundaries stable when a small OCR edit occurs inside an otherwise completed sentence.
        var expectedRubyLines = OcrTextNormalizer.GetSmallRubyLineIds(expected);
        var expectedFuzzyTokens = expected.Where(reference => !expectedRubyLines.Contains(reference.LineId)).ToArray();
        var expectedText = string.Concat(expectedFuzzyTokens.Select(reference => reference.Token.Surface));
        var ignorePunctuation = expectedText.Length >= OcrTextNormalizer.MinimumPunctuationInsensitiveMatchLength;
        var expectedMatchText = OcrTextNormalizer.GetFuzzyMatchText(expectedText, ignorePunctuation);
        if (expectedMatchText.Length < OcrTextNormalizer.MinimumFuzzyMatchLength)
        {
            range = default;
            return false;
        }

        var fuzzyMatches = new List<(int Start, int End, int EditCount)>();
        var expectedEndsAtSentenceBoundary = OcrTextNormalizer.HasCompletedBoundary(boundary.SegmentText);
        var currentRubyLines = OcrTextNormalizer.GetSmallRubyLineIds(currentTokens, currentLineOrientations);
        for (var start = 0; start < currentTokens.Count; start++)
        {
            var candidateText = new StringBuilder();
            var candidateMatchText = new StringBuilder();
            var candidateContainsRuby = false;
            var maximumEnd = Math.Min(currentTokens.Count, start + expected.Count + OcrTextNormalizer.MaximumRubyAwareFuzzyCharacterEdits + 2);
            (int End, int EditCount)? bestForStart = null;
            for (var end = start; end < maximumEnd; end++)
            {
                var candidateToken = currentTokens[end];
                candidateText.Append(candidateToken.Token.Surface);
                candidateContainsRuby |= currentRubyLines.Contains(candidateToken.LineId);
                if (!currentRubyLines.Contains(candidateToken.LineId))
                    candidateMatchText.Append(candidateToken.Token.Surface);
                var candidateFuzzyText = OcrTextNormalizer.GetFuzzyMatchText(candidateMatchText.ToString(), ignorePunctuation);
                var maximumEdits = expectedRubyLines.Count > 0 || candidateContainsRuby
                    ? OcrTextNormalizer.MaximumRubyAwareFuzzyCharacterEdits
                    : OcrTextNormalizer.MaximumFuzzyCharacterEdits;
                if (candidateFuzzyText.Length > expectedMatchText.Length + maximumEdits)
                    break;
                if (Math.Abs(candidateFuzzyText.Length - expectedMatchText.Length) <= maximumEdits
                    && (!ignorePunctuation || OcrTextNormalizer.HaveSameSentenceFinalPunctuation(boundary.SegmentText, candidateText.ToString()))
                    && CharacterAlignment.TryGetFuzzyMatchEditCount(expectedText, candidateMatchText.ToString(), ignorePunctuation, maximumEdits, out var editCount)
                    && (bestForStart is null || editCount < bestForStart.Value.EditCount
                        || (editCount == bestForStart.Value.EditCount && end > bestForStart.Value.End)))
                    bestForStart = (end, editCount);

                // A newly recognized sentence boundary can appear inside an old block after OCR punctuation changes.
                // Keep searching until this candidate is close enough to cover the completed block.
                if (expectedEndsAtSentenceBoundary && candidateFuzzyText.Length >= expectedMatchText.Length - maximumEdits
                    && SentenceSegmenter.IsSentenceFinal(candidateText.ToString()))
                    break;
            }
            if (bestForStart is { } best)
                fuzzyMatches.Add((start, best.End, best.EditCount));
        }

        if (fuzzyMatches.Count > 0)
        {
            var minimumEditCount = fuzzyMatches.Min(match => match.EditCount);
            var bestMatches = fuzzyMatches.Where(match => match.EditCount == minimumEditCount).ToArray();
            if (bestMatches.Length == 1)
            {
                var match = bestMatches[0];
                if (ignorePunctuation)
                {
                    var leadingNoise = fuzzyMatches
                        .Where(candidate => candidate.End == match.End && candidate.Start == 0
                            && match.Start <= OcrTextNormalizer.MaximumFuzzyCharacterEdits
                            && candidate.EditCount <= match.EditCount + OcrTextNormalizer.MaximumFuzzyCharacterEdits
                            && OcrTextNormalizer.IsLeadingOcrNoise(currentTokens, candidate.Start, match.Start))
                        .Select(candidate => candidate.Start)
                        .DefaultIfEmpty(match.Start)
                        .Min();
                    match = (leadingNoise, match.End, match.EditCount);
                }
                range = GetTokenRange(currentTokens, match.Start, match.End);
                return true;
            }
        }

        range = default;
        return false;
    }

    private static int FindVariantLength(string previous, ReadOnlySpan<char> candidate)
    {
        if (OcrTextNormalizer.IsSmallOcrVariant(previous, candidate)) return candidate.Length;
        // A new sentence may share the line. Only split at a visible ending, never inside the new text.
        if (candidate.Length <= previous.Length || candidate.StartsWith(previous)) return 0;
        for (var length = Math.Min(candidate.Length - 1, previous.Length + 2); length >= Math.Max(2, previous.Length - 2); length--)
        {
            if (OcrTextNormalizer.ClosingDialogueQuotes.Contains(candidate[length])) continue;
            if (OcrTextNormalizer.IsSmallOcrVariant(previous, candidate[..length])
                && OcrTextNormalizer.HasCompletedBoundary(candidate[..length].ToString()))
                return length;
        }
        return 0;
    }

    private static (int Start, int End) GetTokenRange(
        IReadOnlyList<SentenceTokenReference> currentTokens,
        int first,
        int last)
    {
        var rangeStart = currentTokens[first].Token.StartOffset;
        var rangeEnd = currentTokens[last].Token.StartOffset + currentTokens[last].Token.Surface.Length;

        while (first > 0 && currentTokens[first - 1].Token.Surface.All(OcrTextNormalizer.OpeningDialogueQuotes.Contains))
            rangeStart = currentTokens[--first].Token.StartOffset;
        while (last + 1 < currentTokens.Count
            && currentTokens[last + 1].Token.Surface.All(character => OcrTextNormalizer.ClosingDialogueQuotes.Contains(character)
                || "、。，,.".Contains(character)))
            rangeEnd = currentTokens[++last].Token.StartOffset + currentTokens[last].Token.Surface.Length;
        return (rangeStart, rangeEnd);
    }
}

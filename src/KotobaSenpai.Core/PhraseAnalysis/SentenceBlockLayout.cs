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
        var (layout, segments) = PreserveCompletedBlocks(RemoveStrayLineSeparators(lines), boundaries);
        return new PhraseAnalysisPlan(recognitionId, epoch, layout, segments,
            BuildRequests(recognitionId, layout, segments, language, translation));
    }

    // Meiki can insert a comma in the left margin of a new line. Keep it out of the
    // preceding completed block before matching boundaries or building cache keys.
    private static IReadOnlyList<OcrLine> RemoveStrayLineSeparators(IReadOnlyList<OcrLine> lines)
    {
        OcrLine[]? cleaned = null;
        for (var i = 1; i < lines.Count; i++)
        {
            var words = lines[i].Words;
            if (words.Count < 2 || words[0].Text is not ("、" or "，" or ",")
                || !SentenceSegmenter.IsSentenceFinal(lines[i - 1].Text))
                continue;

            cleaned ??= lines.ToArray();
            cleaned[i] = new OcrLine(words.Skip(1).ToArray());
        }
        return cleaned ?? lines;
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
        if (expected.Count == 0)
        {
            range = default;
            return false;
        }

        var exactMatches = new HashSet<(int Start, int End)>();
        for (var start = 0; start <= currentTokens.Count - expected.Count; start++)
        {
            if (MatchesTokenWindow(expected, currentTokens, start))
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
        var expectedText = string.Concat(expected.Select(reference => reference.Token.Surface));
        if (expectedText.Length < MinimumFuzzyMatchLength)
        {
            range = default;
            return false;
        }

        var fuzzyMatches = new HashSet<(int Start, int End)>();
        var expectedEndsAtSentenceBoundary = HasCompletedBoundary(boundary.SegmentText);
        for (var start = 0; start < currentTokens.Count; start++)
        {
            var candidateText = new System.Text.StringBuilder();
            var maximumEnd = Math.Min(currentTokens.Count, start + expected.Count + 4);
            for (var end = start; end < maximumEnd; end++)
            {
                candidateText.Append(currentTokens[end].Token.Surface);
                if (candidateText.Length > expectedText.Length + MaximumFuzzyCharacterEdits)
                    break;
                if (Math.Abs(candidateText.Length - expectedText.Length) <= MaximumFuzzyCharacterEdits
                    && IsSameTextOrSmallCharacterVariant(expectedText, candidateText.ToString()))
                {
                    var overlapsExistingMatch = fuzzyMatches.Any(match => start <= match.End && match.Start <= end);
                    if (!overlapsExistingMatch)
                        fuzzyMatches.Add((start, end));
                    if (fuzzyMatches.Count > 1)
                    {
                        range = default;
                        return false;
                    }
                }

                // Do not let the edit budget absorb the first characters of the next sentence.
                if (expectedEndsAtSentenceBoundary && SentenceSegmenter.IsSentenceFinal(candidateText.ToString()))
                    break;
            }
        }

        if (fuzzyMatches.Count == 1)
        {
            var match = fuzzyMatches.Single();
            range = GetTokenRange(currentTokens, match.Start, match.End);
            return true;
        }

        range = default;
        return false;
    }

    private static (int Start, int End) GetTokenRange(IReadOnlyList<SentenceTokenReference> currentTokens,
        int first, int last)
    {
        var rangeStart = currentTokens[first].Token.StartOffset;
        var rangeEnd = currentTokens[last].Token.StartOffset + currentTokens[last].Token.Surface.Length;

        while (first > 0 && currentTokens[first - 1].Token.Surface.All(OpeningDialogueQuotes.Contains))
            rangeStart = currentTokens[--first].Token.StartOffset;
        while (last + 1 < currentTokens.Count
            && currentTokens[last + 1].Token.Surface.All(character => ClosingDialogueQuotes.Contains(character)
                || "、。，,.".Contains(character)))
            rangeEnd = currentTokens[++last].Token.StartOffset + currentTokens[last].Token.Surface.Length;
        return (rangeStart, rangeEnd);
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

    private const int MinimumFuzzyMatchLength = 8;
    private const int MaximumFuzzyCharacterEdits = 2;

    internal static bool TryBuildTokenMap(IReadOnlyList<SentenceTokenReference> original,
        IReadOnlyList<SentenceTokenReference> current, out IReadOnlyDictionary<SentenceTokenId, SentenceTokenId> tokenMap)
    {
        var left = GetContentTokens(original);
        var right = GetContentTokens(current);
        tokenMap = new Dictionary<SentenceTokenId, SentenceTokenId>();
        if (HaveMatchingContentTokens(original, current))
        {
            tokenMap = left.Select((reference, index) => (reference.Id, CurrentId: right[index].Id))
                .ToDictionary(pair => pair.Id, pair => pair.CurrentId);
            return true;
        }

        var oldText = string.Concat(left.Select(reference => reference.Token.Surface));
        var newText = string.Concat(right.Select(reference => reference.Token.Surface));
        if (oldText.Length < MinimumFuzzyMatchLength
            || !TryGetSmallCharacterAlignment(oldText, newText, out var oldToNew))
            return false;

        var newTokenRanges = new Dictionary<(int Start, int End), SentenceTokenId>();
        var newOffset = 0;
        foreach (var reference in right)
        {
            var end = newOffset + reference.Token.Surface.Length;
            newTokenRanges[(newOffset, end)] = reference.Id;
            newOffset = end;
        }

        var mapped = new Dictionary<SentenceTokenId, SentenceTokenId>();
        var oldOffset = 0;
        foreach (var reference in left)
        {
            var oldEnd = oldOffset + reference.Token.Surface.Length;
            var mappedStart = oldToNew[oldOffset];
            var mappedEnd = oldToNew[oldEnd - 1] + 1;
            var tokenIsUnchanged = mappedStart >= 0 && mappedEnd > mappedStart
                && mappedEnd - mappedStart == reference.Token.Surface.Length
                && reference.Token.Surface.AsSpan().SequenceEqual(newText.AsSpan(mappedStart, mappedEnd - mappedStart));
            if (tokenIsUnchanged && newTokenRanges.TryGetValue((mappedStart, mappedEnd), out var currentId))
                mapped[reference.Id] = currentId;
            oldOffset = oldEnd;
        }

        if (mapped.Count == 0) return false;
        tokenMap = mapped;
        return true;
    }

    internal static bool IsSameTextOrSmallCharacterVariant(string left, string right)
        => left == right || (Math.Min(left.Length, right.Length) >= MinimumFuzzyMatchLength
            && TryGetSmallCharacterAlignment(left, right, out _));

    private static bool TryGetSmallCharacterAlignment(string left, string right, out int[] oldToNew)
    {
        const int bandWidth = MaximumFuzzyCharacterEdits * 2 + 1;
        const int bandRadius = MaximumFuzzyCharacterEdits;
        const byte unreachable = MaximumFuzzyCharacterEdits + 1;
        oldToNew = Array.Empty<int>();
        if (Math.Abs(left.Length - right.Length) > MaximumFuzzyCharacterEdits)
            return false;

        var distances = new byte[left.Length + 1, bandWidth];
        var pathCounts = new byte[left.Length + 1, bandWidth];
        for (var i = 0; i <= left.Length; i++)
            for (var bandIndex = 0; bandIndex < bandWidth; bandIndex++)
                distances[i, bandIndex] = unreachable;
        distances[0, bandRadius] = 0;
        pathCounts[0, bandRadius] = 1;
        for (var j = 1; j <= Math.Min(right.Length, bandRadius); j++)
        {
            distances[0, j + bandRadius] = (byte)j;
            pathCounts[0, j + bandRadius] = 1;
        }

        for (var i = 1; i <= left.Length; i++)
        {
            var firstColumn = Math.Max(0, i - bandRadius);
            var lastColumn = Math.Min(right.Length, i + bandRadius);
            for (var j = firstColumn; j <= lastColumn; j++)
            {
                if (j == 0)
                {
                    if (i <= bandRadius)
                    {
                        distances[i, bandRadius - i] = (byte)i;
                        pathCounts[i, bandRadius - i] = 1;
                    }
                    continue;
                }

                var substitutionCost = left[i - 1] == right[j - 1] ? 0 : 1;
                var diagonal = GetDistance(i - 1, j - 1) + substitutionCost;
                var deletion = GetDistance(i - 1, j) + 1;
                var insertion = GetDistance(i, j - 1) + 1;
                var best = Math.Min(diagonal, Math.Min(deletion, insertion));
                if (best > MaximumFuzzyCharacterEdits)
                    continue;

                var bandIndex = j - i + bandRadius;
                distances[i, bandIndex] = (byte)best;
                var count = 0;
                if (diagonal == best) count += GetPathCount(i - 1, j - 1);
                if (deletion == best) count += GetPathCount(i - 1, j);
                if (insertion == best) count += GetPathCount(i, j - 1);
                pathCounts[i, bandIndex] = (byte)Math.Min(2, count);
            }
        }

        if (GetDistance(left.Length, right.Length) > MaximumFuzzyCharacterEdits
            || GetPathCount(left.Length, right.Length) != 1)
            return false;

        var mapping = Enumerable.Repeat(-1, left.Length).ToArray();
        var oldIndex = left.Length;
        var newIndex = right.Length;
        while (oldIndex > 0 || newIndex > 0)
        {
            var currentDistance = GetDistance(oldIndex, newIndex);
            if (oldIndex > 0 && newIndex > 0)
            {
                var substitutionCost = left[oldIndex - 1] == right[newIndex - 1] ? 0 : 1;
                if (currentDistance == GetDistance(oldIndex - 1, newIndex - 1) + substitutionCost
                    && GetPathCount(oldIndex - 1, newIndex - 1) > 0)
                {
                    if (substitutionCost == 0)
                        mapping[oldIndex - 1] = newIndex - 1;
                    else if (char.IsPunctuation(left[oldIndex - 1]) || char.IsPunctuation(right[newIndex - 1]))
                        return false;
                    oldIndex--;
                    newIndex--;
                    continue;
                }
            }
            if (oldIndex > 0 && currentDistance == GetDistance(oldIndex - 1, newIndex) + 1
                && GetPathCount(oldIndex - 1, newIndex) > 0)
            {
                if (char.IsPunctuation(left[oldIndex - 1])) return false;
                oldIndex--;
                continue;
            }
            if (newIndex > 0 && currentDistance == GetDistance(oldIndex, newIndex - 1) + 1
                && GetPathCount(oldIndex, newIndex - 1) > 0)
            {
                if (char.IsPunctuation(right[newIndex - 1])) return false;
                newIndex--;
                continue;
            }

            return false;
        }

        oldToNew = mapping;
        return true;

        int GetDistance(int i, int j)
        {
            var bandIndex = j - i + bandRadius;
            return i < 0 || i > left.Length || j < 0 || j > right.Length
                || bandIndex < 0 || bandIndex >= bandWidth
                ? unreachable
                : distances[i, bandIndex];
        }

        int GetPathCount(int i, int j)
        {
            var bandIndex = j - i + bandRadius;
            return i < 0 || i > left.Length || j < 0 || j > right.Length
                || bandIndex < 0 || bandIndex >= bandWidth
                ? 0
                : pathCounts[i, bandIndex];
        }
    }

    private static (string Surface, string Lemma, string OrthBase, string Reading, string BaseReading, string Pronunciation,
        PartsOfSpeech PartsOfSpeech, string ConjugationType, string ConjugationForm, string AType, int Offset)
        TokenIdentity(Token token, int contentStart)
        => (token.Surface, token.Lemma, token.OrthBase, token.Reading, token.BaseReading, token.Pronunciation,
            token.PartsOfSpeech, token.ConjugationType, token.ConjugationForm, token.AType, token.StartOffset - contentStart);

}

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
            BuildRequests(recognitionId, layout, segments, boundaries, language, translation));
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
        IReadOnlyList<SentenceSegment> segments, IReadOnlyList<PhraseAnalysisRequest> previous,
        string language, bool translation)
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

            // Compare against the original analysis so successive one-character edits cannot drift indefinitely.
            var prior = previous.FirstOrDefault(item => item.SegmentId == segment.SegmentId
                && item.ExplanationLanguage == language && item.IncludeSentenceTranslation == translation
                && IsSmallOcrVariant(item.AnalysisText, segmentText));
            requests.Add(new PhraseAnalysisRequest(
                recognitionId,
                segment.SegmentId,
                segmentText,
                segmentTokens.References,
                segmentTokens.LocalSpans,
                language, translation) { AnalysisText = prior?.AnalysisText ?? segmentText });
        }
        return requests;
    }

    private (IReadOnlyList<OcrLine> Lines, IReadOnlyList<SentenceSegment> Segments) PreserveCompletedBlocks(
        IReadOnlyList<OcrLine> source, IReadOnlyList<PhraseAnalysisRequest> boundaries)
    {
        if (boundaries.Count == 0) return (source, _segmenter.Segment(source));

        var lineTexts = source.Select(line => line.Text).ToArray();
        var text = string.Concat(lineTexts);
        var allTokens = _tokenBuilder.Build(source,
            new SentenceSegment(Enumerable.Range(0, source.Count).ToArray())).References;
        var retained = new List<(int Start, int End)>();

        foreach (var boundary in boundaries)
        {
            if (!HasCompletedBoundary(boundary.AnalysisText) && !HasCompletedBoundary(boundary.SegmentText)) continue;
            if (!TryFindVariantRange(boundary, lineTexts, text, out var range)
                && !TryFindMatchingRange(boundary, allTokens, out range)) continue;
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

    // Match whole OCR lines first so an extra character cannot become a separate request or join the next sentence.
    private static bool TryFindVariantRange(PhraseAnalysisRequest previous, string[] lines, string text,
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

    private static int FindVariantLength(string previous, ReadOnlySpan<char> candidate)
    {
        if (IsSmallOcrVariant(previous, candidate)) return candidate.Length;
        // A new sentence may share the line. Only split at a visible ending, never inside the new text.
        if (candidate.Length <= previous.Length || candidate.StartsWith(previous)) return 0;
        for (var length = Math.Min(candidate.Length - 1, previous.Length + 2); length >= Math.Max(2, previous.Length - 2); length--)
        {
            if (ClosingDialogueQuotes.Contains(candidate[length])) continue;
            if (IsSmallOcrVariant(previous, candidate[..length]) && HasCompletedBoundary(candidate[..length].ToString()))
                return length;
        }
        return 0;
    }

    internal static bool IsSmallOcrVariant(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        if (left.Length > right.Length) return IsSmallOcrVariant(right, left);
        if (left.Length < 2 || right.Length - left.Length > 2 || left.SequenceEqual(right)) return false;

        // A single extra character may occur anywhere, including inside a word.
        if (right.Length == left.Length + 1)
        {
            var prefix = left.CommonPrefixLength(right);
            if (left[prefix..].SequenceEqual(right[(prefix + 1)..]) && HasSharedContent(left)) return true;
        }

        // Each end can independently gain, lose, or replace one character.
        for (var leftStart = 0; leftStart <= 1; leftStart++)
        for (var rightStart = 0; rightStart <= 1; rightStart++)
        {
            var a = left[leftStart..];
            var b = right[rightStart..];
            if (Math.Abs(a.Length - b.Length) > 1) continue;
            var shared = a.CommonPrefixLength(b);
            if (shared >= Math.Max(a.Length, b.Length) - 1 && HasSharedContent(a[..shared])) return true;
        }
        return false;

        static bool HasSharedContent(ReadOnlySpan<char> text)
        {
            var count = 0;
            foreach (var character in text)
                if (char.IsLetter(character) && ++count == 2) return true;
            return false;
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
        var expectedRubyLines = GetSmallRubyLineIds(expected);
        var expectedFuzzyTokens = expected.Where(reference => !expectedRubyLines.Contains(reference.LineId)).ToArray();
        var expectedText = string.Concat(expectedFuzzyTokens.Select(reference => reference.Token.Surface));
        var ignorePunctuation = expectedText.Length >= MinimumPunctuationInsensitiveMatchLength;
        var expectedMatchText = GetFuzzyMatchText(expectedText, ignorePunctuation);
        if (expectedMatchText.Length < MinimumFuzzyMatchLength)
        {
            range = default;
            return false;
        }

        var fuzzyMatches = new List<(int Start, int End, int EditCount)>();
        var expectedEndsAtSentenceBoundary = HasCompletedBoundary(boundary.SegmentText);
        var currentRubyLines = GetSmallRubyLineIds(currentTokens);
        for (var start = 0; start < currentTokens.Count; start++)
        {
            var candidateText = new System.Text.StringBuilder();
            var candidateMatchText = new System.Text.StringBuilder();
            var candidateContainsRuby = false;
            var maximumEnd = Math.Min(currentTokens.Count, start + expected.Count + MaximumRubyAwareFuzzyCharacterEdits + 2);
            (int End, int EditCount)? bestForStart = null;
            for (var end = start; end < maximumEnd; end++)
            {
                var candidateToken = currentTokens[end];
                candidateText.Append(candidateToken.Token.Surface);
                candidateContainsRuby |= currentRubyLines.Contains(candidateToken.LineId);
                if (!currentRubyLines.Contains(candidateToken.LineId))
                    candidateMatchText.Append(candidateToken.Token.Surface);
                var candidateFuzzyText = GetFuzzyMatchText(candidateMatchText.ToString(), ignorePunctuation);
                var maximumEdits = expectedRubyLines.Count > 0 || candidateContainsRuby
                    ? MaximumRubyAwareFuzzyCharacterEdits
                    : MaximumFuzzyCharacterEdits;
                if (candidateFuzzyText.Length > expectedMatchText.Length + maximumEdits)
                    break;
                if (Math.Abs(candidateFuzzyText.Length - expectedMatchText.Length) <= maximumEdits
                    && (!ignorePunctuation || HaveSameSentenceFinalPunctuation(boundary.SegmentText, candidateText.ToString()))
                    && TryGetFuzzyMatchEditCount(expectedText, candidateMatchText.ToString(), ignorePunctuation, maximumEdits, out var editCount)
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
                            && match.Start <= MaximumFuzzyCharacterEdits
                            && candidate.EditCount <= match.EditCount + MaximumFuzzyCharacterEdits
                            && IsLeadingOcrNoise(currentTokens, candidate.Start, match.Start))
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
    private const int MaximumRubyAwareFuzzyCharacterEdits = 3;
    private const double MaximumRubyHeightRatio = 0.72;

    internal static bool TryBuildTokenMap(IReadOnlyList<SentenceTokenReference> original,
        IReadOnlyList<SentenceTokenReference> current, out IReadOnlyDictionary<SentenceTokenId, SentenceTokenId> tokenMap,
        bool allowSmallVariant = true)
    {
        var originalText = string.Concat(original.Select(reference => reference.Token.Surface));
        var currentText = string.Concat(current.Select(reference => reference.Token.Surface));
        tokenMap = new Dictionary<SentenceTokenId, SentenceTokenId>();
        var left = GetContentTokens(original);
        var right = GetContentTokens(current);
        if (HaveMatchingContentTokens(original, current))
        {
            tokenMap = left.Select((reference, index) => (reference.Id, CurrentId: right[index].Id))
                .ToDictionary(pair => pair.Id, pair => pair.CurrentId);
            return true;
        }

        var oldText = string.Concat(left.Select(reference => reference.Token.Surface));
        var newText = string.Concat(right.Select(reference => reference.Token.Surface));
        var smallVariant = allowSmallVariant && IsSmallOcrVariant(originalText, currentText);
        if (!smallVariant)
        {
            if (!HaveSameSentenceFinalPunctuation(oldText, newText)) return false;
            if (Math.Min(oldText.Length, newText.Length) >= MinimumPunctuationInsensitiveMatchLength
                && TryBuildPunctuationInsensitiveTokenMap(left, right, out tokenMap))
                return true;
            if (oldText.Length < MinimumFuzzyMatchLength) return false;
        }
        if (!TryGetSmallCharacterAlignment(oldText, newText, MaximumFuzzyCharacterEdits,
                out var oldToNew, out _, allowPunctuationEdits: smallVariant))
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

        if (mapped.Count == 0 && !smallVariant) return false;
        tokenMap = mapped;
        return true;
    }

    private const int MinimumPunctuationInsensitiveMatchLength = 40;

    private static bool TryBuildPunctuationInsensitiveTokenMap(
        IReadOnlyList<SentenceTokenReference> original, IReadOnlyList<SentenceTokenReference> current,
        out IReadOnlyDictionary<SentenceTokenId, SentenceTokenId> tokenMap)
    {
        var originalRubyLines = GetSmallRubyLineIds(original);
        var currentRubyLines = GetSmallRubyLineIds(current);
        var originalContent = original.Where(reference => !originalRubyLines.Contains(reference.LineId)).ToArray();
        var currentContent = current.Where(reference => !currentRubyLines.Contains(reference.LineId)).ToArray();
        var oldText = string.Concat(originalContent.Select(reference => GetFuzzyMatchText(reference.Token.Surface, ignorePunctuation: true)));
        var newText = string.Concat(currentContent.Select(reference => GetFuzzyMatchText(reference.Token.Surface, ignorePunctuation: true)));
        var maximumEdits = originalRubyLines.Count > 0 || currentRubyLines.Count > 0
            ? MaximumRubyAwareFuzzyCharacterEdits
            : MaximumFuzzyCharacterEdits;
        tokenMap = new Dictionary<SentenceTokenId, SentenceTokenId>();
        if (Math.Min(oldText.Length, newText.Length) < MinimumFuzzyMatchLength
            || !TryGetSmallCharacterAlignment(oldText, newText, maximumEdits, out var oldToNew))
            return false;

        var newTokenRanges = new Dictionary<(int Start, int End), SentenceTokenId>();
        var newOffset = 0;
        foreach (var reference in currentContent)
        {
            var tokenText = GetFuzzyMatchText(reference.Token.Surface, ignorePunctuation: true);
            if (tokenText.Length == 0) continue;
            newTokenRanges[(newOffset, newOffset + tokenText.Length)] = reference.Id;
            newOffset += tokenText.Length;
        }

        var mapped = new Dictionary<SentenceTokenId, SentenceTokenId>();
        var oldOffset = 0;
        foreach (var reference in originalContent)
        {
            var tokenText = GetFuzzyMatchText(reference.Token.Surface, ignorePunctuation: true);
            if (tokenText.Length == 0) continue;

            var mappedStart = -1;
            var previousMappedIndex = -1;
            var tokenIsUnchanged = true;
            for (var index = 0; index < tokenText.Length; index++)
            {
                var mappedIndex = oldToNew[oldOffset + index];
                if (mappedIndex < 0 || (previousMappedIndex >= 0 && mappedIndex != previousMappedIndex + 1))
                {
                    tokenIsUnchanged = false;
                    break;
                }
                if (mappedStart < 0) mappedStart = mappedIndex;
                previousMappedIndex = mappedIndex;
            }

            if (tokenIsUnchanged && newTokenRanges.TryGetValue((mappedStart, mappedStart + tokenText.Length), out var currentId))
                mapped[reference.Id] = currentId;
            oldOffset += tokenText.Length;
        }

        if (mapped.Count == 0) return false;
        tokenMap = mapped;
        return true;
    }

    internal static bool IsSameTextOrSmallCharacterVariant(string left, string right)
    {
        if (Math.Min(left.Length, right.Length) >= MinimumPunctuationInsensitiveMatchLength
            && !HaveSameSentenceFinalPunctuation(left, right))
            return false;
        if (left == right) return true;
        if (Math.Min(left.Length, right.Length) < MinimumFuzzyMatchLength) return false;
        if (TryGetSmallCharacterAlignment(left, right, out _)) return true;
        if (Math.Min(left.Length, right.Length) < MinimumPunctuationInsensitiveMatchLength) return false;

        var leftContent = GetFuzzyMatchText(left, ignorePunctuation: true);
        var rightContent = GetFuzzyMatchText(right, ignorePunctuation: true);
        return Math.Min(leftContent.Length, rightContent.Length) >= MinimumFuzzyMatchLength
            && TryGetSmallCharacterAlignment(leftContent, rightContent, out _);
    }

    private static HashSet<int> GetSmallRubyLineIds(IReadOnlyList<SentenceTokenReference> references)
    {
        var heights = references.SelectMany(reference => reference.Boxes)
            .Select(box => box.Height).Where(height => height > 0).Order().ToArray();
        if (heights.Length == 0) return [];

        var medianHeight = heights[heights.Length / 2];
        return references.GroupBy(reference => reference.LineId)
            .Where(line => line.Where(reference => reference.Token.Surface.All(IsKana))
                .Where(reference => reference.Boxes.Count > 0
                    && reference.Boxes.All(box => box.Height > 0 && box.Height <= medianHeight * MaximumRubyHeightRatio))
                .Sum(reference => reference.Token.Surface.Length) >= 2)
            .Select(line => line.Key)
            .ToHashSet();
    }

    private static bool IsKana(char character)
        => character is >= '\u3041' and <= '\u3096'
            or >= '\u309D' and <= '\u309F'
            or >= '\u30A1' and <= '\u30FA'
            or >= '\u30FD' and <= '\u30FF'
            or >= '\u31F0' and <= '\u31FF'
            or >= '\uFF66' and <= '\uFF9D';

    private static string GetFuzzyMatchText(string text, bool ignorePunctuation)
        => ignorePunctuation
            ? new string(text.Where(character => !char.IsPunctuation(character) && !char.IsWhiteSpace(character)).ToArray())
            : text;

    private static bool IsLeadingOcrNoise(IReadOnlyList<SentenceTokenReference> tokens, int start, int end)
    {
        var prefix = string.Concat(tokens.Skip(start).Take(end - start).Select(reference => reference.Token.Surface));
        return GetFuzzyMatchText(prefix, ignorePunctuation: true).Length <= MaximumFuzzyCharacterEdits
            && !SentenceSegmenter.IsSentenceFinal(prefix);
    }

    private static bool HaveSameSentenceFinalPunctuation(string left, string right)
        => GetSentenceFinalPunctuation(left) == GetSentenceFinalPunctuation(right);

    private static char? GetSentenceFinalPunctuation(string text)
    {
        var end = text.TrimEnd().Length;
        while (end > 0 && ClosingDialogueQuotes.Contains(text[end - 1]))
            end--;
        return end > 0 && "。！？…‥．?!".Contains(text[end - 1]) ? text[end - 1] : null;
    }

    private static bool TryGetFuzzyMatchEditCount(string left, string right, bool ignorePunctuation,
        int maximumEdits, out int editCount)
    {
        var leftMatchText = GetFuzzyMatchText(left, ignorePunctuation);
        var rightMatchText = GetFuzzyMatchText(right, ignorePunctuation);
        if (Math.Min(leftMatchText.Length, rightMatchText.Length) < MinimumFuzzyMatchLength)
        {
            editCount = int.MaxValue;
            return false;
        }
        return TryGetSmallCharacterAlignment(leftMatchText, rightMatchText, maximumEdits, out _, out editCount);
    }

    private static bool TryGetSmallCharacterAlignment(string left, string right, out int[] oldToNew)
        => TryGetSmallCharacterAlignment(left, right, MaximumFuzzyCharacterEdits, out oldToNew, out _);

    private static bool TryGetSmallCharacterAlignment(string left, string right, int maximumEdits, out int[] oldToNew)
        => TryGetSmallCharacterAlignment(left, right, maximumEdits, out oldToNew, out _);

    private static bool TryGetSmallCharacterAlignment(string left, string right, out int[] oldToNew, out int editCount)
        => TryGetSmallCharacterAlignment(left, right, MaximumFuzzyCharacterEdits, out oldToNew, out editCount);

    private static bool TryGetSmallCharacterAlignment(string left, string right, int maximumEdits,
        out int[] oldToNew, out int editCount, bool allowPunctuationEdits = false)
    {
        var bandRadius = maximumEdits;
        var bandWidth = bandRadius * 2 + 1;
        var unreachable = (byte)(maximumEdits + 1);
        oldToNew = Array.Empty<int>();
        editCount = int.MaxValue;
        if (Math.Abs(left.Length - right.Length) > maximumEdits)
            return false;

        var distances = CreateDistanceTable(left.Length, bandWidth, unreachable);
        distances[0, bandRadius] = 0;
        for (var j = 1; j <= Math.Min(right.Length, bandRadius); j++)
            distances[0, j + bandRadius] = (byte)j;

        for (var i = 1; i <= left.Length; i++)
        {
            var firstColumn = Math.Max(0, i - bandRadius);
            var lastColumn = Math.Min(right.Length, i + bandRadius);
            for (var j = firstColumn; j <= lastColumn; j++)
            {
                if (j == 0)
                {
                    distances[i, bandRadius - i] = (byte)i;
                    continue;
                }

                var substitutionCost = left[i - 1] == right[j - 1] ? 0 : 1;
                var best = Math.Min(GetDistance(i - 1, j - 1) + substitutionCost,
                    Math.Min(GetDistance(i - 1, j) + 1, GetDistance(i, j - 1) + 1));
                if (best <= maximumEdits)
                    distances[i, j - i + bandRadius] = (byte)best;
            }
        }

        var totalEdits = GetDistance(left.Length, right.Length);
        if (totalEdits > maximumEdits)
            return false;

        // Keep only character mappings shared by every minimum-edit alignment. Repeated kana can make
        // the whole alignment ambiguous while leaving most token positions safe to rebind.
        var remainingDistances = CreateDistanceTable(left.Length, bandWidth, unreachable);
        remainingDistances[left.Length, right.Length - left.Length + bandRadius] = 0;
        for (var i = left.Length; i >= 0; i--)
        {
            var firstColumn = Math.Max(0, i - bandRadius);
            var lastColumn = Math.Min(right.Length, i + bandRadius);
            for (var j = lastColumn; j >= firstColumn; j--)
            {
                if (i == left.Length && j == right.Length)
                    continue;

                var best = (int)unreachable;
                if (i < left.Length && j < right.Length)
                {
                    var substitutionCost = left[i] == right[j] ? 0 : 1;
                    best = Math.Min(best, GetRemainingDistance(i + 1, j + 1) + substitutionCost);
                }
                if (i < left.Length)
                    best = Math.Min(best, GetRemainingDistance(i + 1, j) + 1);
                if (j < right.Length)
                    best = Math.Min(best, GetRemainingDistance(i, j + 1) + 1);
                if (best <= maximumEdits)
                    remainingDistances[i, j - i + bandRadius] = (byte)best;
            }
        }

        var mappings = Enumerable.Repeat(-1, left.Length).ToArray();
        var ambiguous = new bool[left.Length];
        for (var i = 0; i < left.Length; i++)
        {
            var firstColumn = Math.Max(0, i - bandRadius);
            var lastColumn = Math.Min(right.Length, i + bandRadius);
            for (var j = firstColumn; j <= lastColumn; j++)
            {
                var prefixEdits = GetDistance(i, j);
                var suffixEdits = GetRemainingDistance(i, j);
                if (prefixEdits > maximumEdits || suffixEdits > maximumEdits
                    || prefixEdits + suffixEdits != totalEdits)
                    continue;

                if (j < right.Length)
                {
                    var substitutionCost = left[i] == right[j] ? 0 : 1;
                    if (prefixEdits + substitutionCost + GetRemainingDistance(i + 1, j + 1) == totalEdits)
                    {
                        if (substitutionCost == 0)
                        {
                            if (mappings[i] < 0)
                                mappings[i] = j;
                            else if (mappings[i] != j)
                                ambiguous[i] = true;
                        }
                        else
                        {
                            ambiguous[i] = true;
                            if (!allowPunctuationEdits && (char.IsPunctuation(left[i]) || char.IsPunctuation(right[j])))
                                return false;
                        }
                    }

                    if (prefixEdits + 1 + GetRemainingDistance(i, j + 1) == totalEdits
                        && !allowPunctuationEdits && char.IsPunctuation(right[j]))
                        return false;
                }

                if (prefixEdits + 1 + GetRemainingDistance(i + 1, j) == totalEdits)
                {
                    ambiguous[i] = true;
                    if (!allowPunctuationEdits && char.IsPunctuation(left[i]))
                        return false;
                }
            }
        }

        for (var i = 0; i < mappings.Length; i++)
            if (ambiguous[i]) mappings[i] = -1;
        oldToNew = mappings;
        editCount = totalEdits;
        return true;

        byte[,] CreateDistanceTable(int rows, int columns, byte initialValue)
        {
            var table = new byte[rows + 1, columns];
            for (var i = 0; i <= rows; i++)
                for (var j = 0; j < columns; j++)
                    table[i, j] = initialValue;
            return table;
        }

        byte GetDistance(int i, int j)
        {
            var bandIndex = j - i + bandRadius;
            return i < 0 || i > left.Length || j < 0 || j > right.Length
                || bandIndex < 0 || bandIndex >= bandWidth
                ? unreachable
                : distances[i, bandIndex];
        }

        byte GetRemainingDistance(int i, int j)
        {
            var bandIndex = j - i + bandRadius;
            return i < 0 || i > left.Length || j < 0 || j > right.Length
                || bandIndex < 0 || bandIndex >= bandWidth
                ? unreachable
                : remainingDistances[i, bandIndex];
        }
    }
    private static (string Surface, string Lemma, string OrthBase, string Reading, string BaseReading, string Pronunciation,
        PartsOfSpeech PartsOfSpeech, string ConjugationType, string ConjugationForm, string AType, int Offset)
        TokenIdentity(Token token, int contentStart)
        => (token.Surface, token.Lemma, token.OrthBase, token.Reading, token.BaseReading, token.Pronunciation,
            token.PartsOfSpeech, token.ConjugationType, token.ConjugationForm, token.AType, token.StartOffset - contentStart);

}

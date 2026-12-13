using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>Matches token windows and rebinds prior sentence token identifiers across small OCR edits.</summary>
internal static class TokenRebinder
{
    public static bool MatchesTokenWindow(
        IReadOnlyList<SentenceTokenReference> expected,
        IReadOnlyList<SentenceTokenReference> current,
        int start)
    {
        var expectedStart = expected[0].Token.StartOffset;
        var currentStart = current[start].Token.StartOffset;
        for (var index = 0; index < expected.Count; index++)
        {
            var left = expected[index].Token;
            var right = current[start + index].Token;
            if (!TokenIdentity(left, expectedStart).Equals(TokenIdentity(right, currentStart)))
                return false;
        }
        return true;
    }

    public static bool HaveMatchingContentTokens(
        IReadOnlyList<SentenceTokenReference> original,
        IReadOnlyList<SentenceTokenReference> current)
    {
        var left = OcrTextNormalizer.GetContentTokens(original);
        var right = OcrTextNormalizer.GetContentTokens(current);
        if (left.Count != right.Count) return false;
        if (left.Count == 0) return original.Select(token => token.Token).SequenceEqual(current.Select(token => token.Token));
        // Only the quote-induced offset changes; lexical metadata and offsets inside the content must agree.
        return left.Select(token => TokenIdentity(token.Token, left[0].Token.StartOffset))
            .SequenceEqual(right.Select(token => TokenIdentity(token.Token, right[0].Token.StartOffset)));
    }

    public static bool TryBuildTokenMap(
        IReadOnlyList<SentenceTokenReference> original,
        IReadOnlyList<SentenceTokenReference> current,
        out IReadOnlyDictionary<SentenceTokenId, SentenceTokenId> tokenMap,
        bool allowSmallVariant = true)
    {
        var originalText = string.Concat(original.Select(reference => reference.Token.Surface));
        var currentText = string.Concat(current.Select(reference => reference.Token.Surface));
        tokenMap = new Dictionary<SentenceTokenId, SentenceTokenId>();
        var left = OcrTextNormalizer.GetContentTokens(original);
        var right = OcrTextNormalizer.GetContentTokens(current);
        if (HaveMatchingContentTokens(original, current))
        {
            tokenMap = left.Select((reference, index) => (reference.Id, CurrentId: right[index].Id))
                .ToDictionary(pair => pair.Id, pair => pair.CurrentId);
            return true;
        }

        var oldText = string.Concat(left.Select(reference => reference.Token.Surface));
        var newText = string.Concat(right.Select(reference => reference.Token.Surface));
        var smallVariant = allowSmallVariant && OcrTextNormalizer.IsSmallOcrVariant(originalText, currentText);
        if (!smallVariant)
        {
            if (!OcrTextNormalizer.HaveSameSentenceFinalPunctuation(oldText, newText)) return false;
            if (Math.Min(oldText.Length, newText.Length) >= OcrTextNormalizer.MinimumPunctuationInsensitiveMatchLength
                && TryBuildPunctuationInsensitiveTokenMap(left, right, out tokenMap))
                return true;
            if (oldText.Length < OcrTextNormalizer.MinimumFuzzyMatchLength) return false;
        }
        if (!CharacterAlignment.TryAlign(oldText, newText, OcrTextNormalizer.MaximumFuzzyCharacterEdits,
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

    private static bool TryBuildPunctuationInsensitiveTokenMap(
        IReadOnlyList<SentenceTokenReference> original,
        IReadOnlyList<SentenceTokenReference> current,
        out IReadOnlyDictionary<SentenceTokenId, SentenceTokenId> tokenMap)
    {
        var originalRubyLines = OcrTextNormalizer.GetSmallRubyLineIds(original);
        var currentRubyLines = OcrTextNormalizer.GetSmallRubyLineIds(current);
        var originalContent = original.Where(reference => !originalRubyLines.Contains(reference.LineId)).ToArray();
        var currentContent = current.Where(reference => !currentRubyLines.Contains(reference.LineId)).ToArray();
        var oldText = string.Concat(originalContent.Select(reference => OcrTextNormalizer.GetFuzzyMatchText(reference.Token.Surface, ignorePunctuation: true)));
        var newText = string.Concat(currentContent.Select(reference => OcrTextNormalizer.GetFuzzyMatchText(reference.Token.Surface, ignorePunctuation: true)));
        var maximumEdits = originalRubyLines.Count > 0 || currentRubyLines.Count > 0
            ? OcrTextNormalizer.MaximumRubyAwareFuzzyCharacterEdits
            : OcrTextNormalizer.MaximumFuzzyCharacterEdits;
        tokenMap = new Dictionary<SentenceTokenId, SentenceTokenId>();
        if (Math.Min(oldText.Length, newText.Length) < OcrTextNormalizer.MinimumFuzzyMatchLength
            || !CharacterAlignment.TryAlign(oldText, newText, maximumEdits, out var oldToNew))
            return false;

        var newTokenRanges = new Dictionary<(int Start, int End), SentenceTokenId>();
        var newOffset = 0;
        foreach (var reference in currentContent)
        {
            var tokenText = OcrTextNormalizer.GetFuzzyMatchText(reference.Token.Surface, ignorePunctuation: true);
            if (tokenText.Length == 0) continue;
            newTokenRanges[(newOffset, newOffset + tokenText.Length)] = reference.Id;
            newOffset += tokenText.Length;
        }

        var mapped = new Dictionary<SentenceTokenId, SentenceTokenId>();
        var oldOffset = 0;
        foreach (var reference in originalContent)
        {
            var tokenText = OcrTextNormalizer.GetFuzzyMatchText(reference.Token.Surface, ignorePunctuation: true);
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

    private static (string Surface, string Lemma, string OrthBase, string Reading, string BaseReading, string Pronunciation,
        PartsOfSpeech PartsOfSpeech, string ConjugationType, string ConjugationForm, string AType, int Offset)
        TokenIdentity(Token token, int contentStart)
        => (token.Surface, token.Lemma, token.OrthBase, token.Reading, token.BaseReading, token.Pronunciation,
            token.PartsOfSpeech, token.ConjugationType, token.ConjugationForm, token.AType, token.StartOffset - contentStart);
}

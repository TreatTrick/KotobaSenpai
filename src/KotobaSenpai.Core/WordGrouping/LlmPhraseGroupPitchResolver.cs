using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.WordGrouping;

/// <summary>Contiguous span-index range confirmed by LLM phrase grouping for prosody resolution.</summary>
public readonly record struct ProsodyPhraseGroupHint(string SegmentId, int StartSpanIndex, int EndSpanIndex);

/// <summary>
/// Resolves accentual phrases for contiguous LLM-confirmed phrase groups using the strict 4-layer order:
/// Dictionary -> CounterRule -> MorphologicalRule (excluding all-nominal OOV compounds) -> NeuralCompoundFallback,
/// then delegates trailing particle/auxiliary/verbal attachment to <see cref="AccentualPhrasePitchResolver"/>.
/// </summary>
internal static class LlmPhraseGroupPitchResolver
{
    public static void ApplyTo(
        GroupedWord[] words,
        IReadOnlyList<ProsodyPhraseGroupHint> hints,
        SpanPitchResolver spanPitchResolver,
        IWordPitchLookup wordPitchLookup,
        INeuralPitchPredictor? neuralPredictor)
    {
        if (words.Length == 0 || hints.Count == 0)
            return;

        var orderedHints = hints
            .Where(h => !string.IsNullOrEmpty(h.SegmentId) && h.EndSpanIndex > h.StartSpanIndex)
            .Distinct()
            .OrderBy(h => h.EndSpanIndex - h.StartSpanIndex)
            .ThenBy(h => h.SegmentId, StringComparer.Ordinal)
            .ThenBy(h => h.StartSpanIndex)
            .ToArray();
        if (orderedHints.Length == 0)
            return;

        var claimed = new bool[words.Length];
        foreach (var hint in orderedHints)
        {
            if (!TryLocateContiguousSlice(words, hint, claimed, out var startIdx, out var endIdx))
                continue;

            // Preserve already-unified local deterministic contours (e.g. 根負けしている, 分かっている).
            if (IsAlreadyUnifiedPhrase(words, startIdx, endIdx))
                continue;

            // Reject groups split by case/topic/adverbial particles or punctuation (e.g. 頭を垂れる, 気を付ける).
            if (ContainsDisallowedBoundaryToken(words, startIdx, endIdx))
                continue;

            if (!TryBuildGroupReadingAndSlices(words, startIdx, endIdx, out var groupSurface, out var groupReading, out var groupMorae, out var groupSlices))
                continue;

            var effectiveTokens = BuildEffectiveGroupTokens(words, startIdx, endIdx, wordPitchLookup, out var hasUnresolvedOverrideMetadata);

            var groupAccent = ResolveGroupAccent(
                groupSurface,
                groupReading,
                groupMorae.Count,
                effectiveTokens,
                hasUnresolvedOverrideMetadata,
                spanPitchResolver,
                neuralPredictor);
            if (groupAccent is not int accent)
                continue;

            var groupCategory = DetermineGroupCategory(words[endIdx]);
            AccentualPhrasePitchResolver.ApplyResolvedPhraseGroup(
                words, startIdx, endIdx, groupMorae, accent, groupCategory, groupSlices);

            for (var k = startIdx; k <= endIdx; k++)
                claimed[k] = true;
        }
    }

    private static bool TryLocateContiguousSlice(
        GroupedWord[] words,
        ProsodyPhraseGroupHint hint,
        bool[] claimed,
        out int startIdx,
        out int endIdx)
    {
        startIdx = -1;
        endIdx = -1;
        for (var i = 0; i < words.Length; i++)
        {
            var word = words[i];
            if (string.Equals(word.SegmentId, hint.SegmentId, StringComparison.Ordinal)
                && word.SegmentSpanIndex == hint.StartSpanIndex)
            {
                startIdx = i;
                break;
            }
        }
        if (startIdx < 0)
            return false;

        var expectedSpan = hint.StartSpanIndex;
        for (var i = startIdx; i < words.Length; i++)
        {
            var word = words[i];
            if (claimed[i]
                || !string.Equals(word.SegmentId, hint.SegmentId, StringComparison.Ordinal)
                || word.SegmentSpanIndex != expectedSpan
                || word.SourceTokens.Count == 0)
            {
                return false;
            }

            if (i > startIdx)
            {
                var prevLast = words[i - 1].SourceTokens[^1];
                var nextFirst = word.SourceTokens[0];
                if (prevLast.StartOffset + prevLast.Surface.Length != nextFirst.StartOffset)
                    return false;
            }

            if (expectedSpan == hint.EndSpanIndex)
            {
                endIdx = i;
                return true;
            }
            expectedSpan++;
        }
        return false;
    }

    private static bool IsAlreadyUnifiedPhrase(GroupedWord[] words, int startIdx, int endIdx)
    {
        for (var i = startIdx + 1; i <= endIdx; i++)
        {
            if (!AccentualPhrasePitchResolver.AreContiguousPhraseSlices(words[i - 1], words[i]))
                return false;
        }
        return true;
    }

    private static bool ContainsDisallowedBoundaryToken(GroupedWord[] words, int startIdx, int endIdx)
    {
        for (var i = startIdx; i <= endIdx; i++)
        {
            foreach (var token in words[i].SourceTokens)
            {
                var pos = token.PartsOfSpeech;
                if (pos.Pos1 is "補助記号" or "記号")
                    return true;
                if (pos.Pos1 == "助詞" && pos.Pos2 is "格助詞" or "係助詞" or "副助詞")
                    return true;
                if (pos.Pos1 == "助詞" && pos.Pos2 == "接続助詞" && token.Surface is not ("て" or "で"))
                    return true;
            }
        }
        return false;
    }

    private static bool TryBuildGroupReadingAndSlices(
        GroupedWord[] words,
        int startIdx,
        int endIdx,
        out string groupSurface,
        out string groupReading,
        out List<string> groupMorae,
        out List<(string Reading, int MoraCount)> groupSlices)
    {
        groupSurface = string.Empty;
        groupReading = string.Empty;
        groupMorae = [];
        groupSlices = new List<(string Reading, int MoraCount)>(endIdx - startIdx + 1);

        var surfaces = new List<string>(endIdx - startIdx + 1);
        var readings = new List<string>(endIdx - startIdx + 1);
        for (var i = startIdx; i <= endIdx; i++)
        {
            var word = words[i];
            var hira = Kana.ToHiragana(word.Reading);
            if (!JapaneseText.IsHiraganaReading(hira))
                return false;

            var morae = PitchAccent.SplitMorae(hira);
            if (morae.Count == 0)
                return false;

            surfaces.Add(word.Surface);
            readings.Add(hira);
            groupMorae.AddRange(morae);
            groupSlices.Add((hira, morae.Count));
        }

        groupSurface = string.Concat(surfaces);
        groupReading = string.Concat(readings);
        return groupMorae.Count > 0;
    }

    private static List<Token>? BuildEffectiveGroupTokens(
        GroupedWord[] words,
        int startIdx,
        int endIdx,
        IWordPitchLookup wordPitchLookup,
        out bool hasUnresolvedOverrideMetadata)
    {
        hasUnresolvedOverrideMetadata = false;
        var tokens = new List<Token>();
        for (var i = startIdx; i <= endIdx; i++)
        {
            var word = words[i];
            if (!word.HasOverriddenReading)
            {
                tokens.AddRange(word.SourceTokens);
                continue;
            }

            if (word.SourceTokens.Count != 1)
                return null;

            var source = word.SourceTokens[0];
            var hiraReading = Kana.ToHiragana(word.Reading);
            var candidates = wordPitchLookup.FindWordPitchCandidates(source, hiraReading);
            if (candidates.Count > 0)
            {
                var candidate = candidates[0];
                tokens.Add(new Token(
                    source.Surface,
                    source.Lemma,
                    source.OrthBase,
                    hiraReading,
                    source.BaseReading,
                    hiraReading,
                    candidate.PartsOfSpeech ?? source.PartsOfSpeech,
                    candidate.ConjugationType,
                    candidate.ConjugationForm,
                    candidate.AType,
                    source.StartOffset,
                    candidate.AConType,
                    candidate.AModType,
                    isUnknown: source.IsUnknown));
            }
            else
            {
                hasUnresolvedOverrideMetadata = true;
                tokens.Add(new Token(
                    source.Surface,
                    source.Lemma,
                    source.OrthBase,
                    hiraReading,
                    source.BaseReading,
                    hiraReading,
                    source.PartsOfSpeech,
                    source.ConjugationType,
                    source.ConjugationForm,
                    "*",
                    source.StartOffset,
                    "*",
                    "*",
                    isUnknown: source.IsUnknown));
            }
        }
        return tokens;
    }

    private static int? ResolveGroupAccent(
        string groupSurface,
        string groupReading,
        int moraCount,
        List<Token>? effectiveTokens,
        bool hasUnresolvedOverrideMetadata,
        SpanPitchResolver spanPitchResolver,
        INeuralPitchPredictor? neuralPredictor)
    {
        // Layer 1: whole-group dictionary lookup (including manual overrides).
        if (spanPitchResolver.ResolveGroupDictionaryPosition(groupSurface, groupReading) is int dictAccent
            && dictAccent >= 0 && dictAccent <= moraCount)
        {
            return dictAccent;
        }

        // Layer 2: whitelisted counter rules.
        if (WhitelistedCounterPitchRules.ResolvePosition(groupSurface, groupReading) is int counterAccent
            && counterAccent >= 0 && counterAccent <= moraCount)
        {
            return counterAccent;
        }

        // Layer 3: UniDic morphological pitch rules. For all-nominal compounds, allow only C1/C2 common-noun tails
        // with no internal C4 so proper names (e.g. 青+子[C4]) are not flattened by C4.
        if (effectiveTokens is not null
            && !hasUnresolvedOverrideMetadata
            && !ShouldSkipNominalMorphologicalRule(effectiveTokens)
            && MorphologicalPitchRules.ResolvePosition(effectiveTokens) is int morphAccent
            && morphAccent >= 0 && morphAccent <= moraCount)
        {
            return morphAccent;
        }

        // Layer 4: neural compound fallback inside the LLM-confirmed boundary.
        if (effectiveTokens is { Count: >= 2 }
            && neuralPredictor is { IsAvailable: true } predictor)
        {
            var prediction = predictor.PredictCompound(effectiveTokens);
            if (prediction is not null
                && float.IsFinite(prediction.Confidence)
                && prediction.Confidence >= predictor.GroupCompoundConfidenceThreshold
                && prediction.AccentPosition >= 0
                && prediction.AccentPosition <= moraCount)
            {
                return prediction.AccentPosition;
            }
        }

        return null;
    }

    private static bool IsAllNominalCompound(IReadOnlyList<Token> tokens)
        => tokens.Count >= 2 && tokens.All(token => token.PartsOfSpeech.Pos1 is "名詞" or "代名詞");

    private static bool ShouldSkipNominalMorphologicalRule(IReadOnlyList<Token> tokens)
    {
        if (!IsAllNominalCompound(tokens))
            return false;

        for (var i = 1; i < tokens.Count; i++)
        {
            if (string.Equals(tokens[i].AConType?.Trim(), "C4", StringComparison.Ordinal))
                return true;
        }

        var tail = tokens[^1];
        return !(tail.PartsOfSpeech.Pos1 == "名詞"
            && tail.PartsOfSpeech.Pos2 == "普通名詞"
            && tail.AConType?.Trim() is "C1" or "C2");
    }

    private static string DetermineGroupCategory(GroupedWord tailWord)
    {
        if (MorphologicalPitchRules.MapHostCategory(tailWord.SourceTokens) is { } mapped)
            return mapped;

        return tailWord.SourceTokens.Count > 0 && tailWord.SourceTokens[^1].PartsOfSpeech.Pos1 == "動詞"
            ? "動詞"
            : "名詞";
    }
}

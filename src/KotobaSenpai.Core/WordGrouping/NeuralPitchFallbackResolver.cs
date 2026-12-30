using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.WordGrouping;

/// <summary>
/// Optional Layer 5 neural pitch-accent fallback resolver. Enforces strict non-override priority over Layers 1–4,
/// host consistency on multi-word phrases, and zero-overhead skipping on fully resolved segments.
/// </summary>
internal static class NeuralPitchFallbackResolver
{
    public static void ApplyCompoundFallback(GroupedWord[] words, INeuralPitchPredictor? neuralPredictor)
    {
        if (neuralPredictor is not { IsAvailable: true } predictor)
            return;

        for (var i = 0; i < words.Length; i++)
        {
            var word = words[i];
            if (!IsCompoundCandidate(word))
                continue;

            if (!TryBuildEffectiveReading(word.SourceTokens, requireAllTokens: true, out var reading, out var moraCount))
                continue;

            var prediction = predictor.PredictCompound(word.SourceTokens);
            if (prediction is null
                || !float.IsFinite(prediction.Confidence)
                || prediction.Confidence < predictor.CompoundConfidenceThreshold
                || prediction.AccentPosition < 0
                || prediction.AccentPosition > moraCount)
            {
                continue;
            }

            words[i] = word.WithSpanPitch(
                new SpanPitch(reading, [prediction.AccentPosition], SpanPitchSource.NeuralFallback));
        }
    }

    public static void ApplySentenceFallback(GroupedWord[] words, INeuralPitchPredictor? neuralPredictor)
    {
        if (neuralPredictor is not { IsAvailable: true } predictor)
            return;

        var segStart = 0;
        while (segStart < words.Length)
        {
            var segmentId = words[segStart].SegmentId;
            var segEnd = segStart + 1;
            while (segEnd < words.Length
                && string.Equals(words[segEnd].SegmentId, segmentId, StringComparison.Ordinal))
            {
                segEnd++;
            }

            ApplySentenceFallbackForSegment(words, segStart, segEnd, predictor);
            segStart = segEnd;
        }
    }

    private static void ApplySentenceFallbackForSegment(
        GroupedWord[] words,
        int segStart,
        int segEnd,
        INeuralPitchPredictor predictor)
    {
        var anyUnresolved = HasAnyUnresolved(words, segStart, segEnd);
        var anyNominalMergeCandidate = HasAnyNominalMergeCandidate(words, segStart, segEnd);
        // Zero-overhead fast path: skip ONNX inference completely when Layers 1-4 cover every word
        // and there is no contiguous nominal + common-noun (C1/C2) merge candidate.
        if (!anyUnresolved && !anyNominalMergeCandidate)
            return;

        var segmentCount = segEnd - segStart;
        var segmentTokens = new List<Token>();
        var tokenWordIndex = new List<int>();
        for (var localIdx = 0; localIdx < segmentCount; localIdx++)
        {
            foreach (var token in words[segStart + localIdx].SourceTokens)
            {
                segmentTokens.Add(token);
                tokenWordIndex.Add(segStart + localIdx);
            }
        }
        if (segmentTokens.Count == 0)
            return;

        // Run sentence-level neural inference at most once per segment and reuse it for both Step A and Step B.
        var prediction = predictor.PredictSentence(segmentTokens);
        if (prediction is null || prediction.MoraTokenIndices.Count == 0)
            return;

        var wordSpans = BuildWordMoraSpans(words, segStart, segmentCount, tokenWordIndex, prediction.MoraTokenIndices);

        // Step A: high-confidence neural-boundary-gated UniDic C1/C2 nominal compound phrase merging.
        if (anyNominalMergeCandidate
            && prediction.BoundaryProbabilities is { } boundaryProbs
            && boundaryProbs.Count == prediction.MoraTokenIndices.Count)
        {
            ApplyNominalCompoundMerges(
                words,
                segStart,
                segmentCount,
                wordSpans,
                boundaryProbs,
                predictor.NominalCompoundMergeConfidenceThreshold);
        }

        // Step B: existing Layer 5 unresolved-word sentence fallback, reusing the same prediction and wordSpans.
        if (prediction.Phrases.Count == 0 || !HasAnyUnresolved(words, segStart, segEnd))
            return;

        foreach (var phrase in prediction.Phrases)
        {
            if (!float.IsFinite(phrase.Confidence)
                || phrase.Confidence < predictor.PhraseConfidenceThreshold
                || phrase.MoraCount <= 0
                || phrase.AccentPosition < 0
                || phrase.AccentPosition > phrase.MoraCount)
            {
                continue;
            }

            var phraseEnd = phrase.StartMora + phrase.MoraCount;
            if (!TryMatchContiguousWordRange(wordSpans, phrase.StartMora, phraseEnd, out var wStartLocal, out var wEndLocal))
                continue;

            var eligible = true;
            var coversUnresolved = false;
            for (var local = wStartLocal; local <= wEndLocal; local++)
            {
                var word = words[segStart + local];
                if (word.HasOverriddenReading || word.PhrasePitch is not null || word.PhraseSegments.Count > 0)
                {
                    eligible = false;
                    break;
                }
                // Never merge a preceding unresolved word into a following deterministic content word.
                if (local > wStartLocal && HasDeterministicContentPitch(word))
                {
                    eligible = false;
                    break;
                }
                if (HasUnresolvedPitch(word))
                    coversUnresolved = true;
            }
            if (!eligible || !coversUnresolved)
                continue;

            if (wEndLocal > wStartLocal
                && !IsHostConsistent(words[segStart + wStartLocal], wordSpans[wStartLocal].MoraCount, phrase.AccentPosition))
            {
                continue;
            }

            var fullPattern = PitchAccent.BuildPattern(phrase.AccentPosition, phrase.MoraCount);
            var moraOffset = 0;
            for (var local = wStartLocal; local <= wEndLocal; local++)
            {
                var span = wordSpans[local];
                var slice = new bool[span.MoraCount];
                for (var m = 0; m < span.MoraCount; m++)
                    slice[m] = fullPattern[moraOffset + m];

                var wordIdx = segStart + local;
                words[wordIdx] = words[wordIdx].WithPhrasePitch(new AccentualPhrasePitch(
                    span.EffectiveReading,
                    slice,
                    phrase.AccentPosition,
                    moraOffset,
                    phrase.MoraCount));
                moraOffset += span.MoraCount;
            }
        }
    }

    private static bool HasAnyUnresolved(GroupedWord[] words, int segStart, int segEnd)
    {
        for (var i = segStart; i < segEnd; i++)
        {
            if (HasUnresolvedPitch(words[i]))
                return true;
        }
        return false;
    }

    private static bool HasAnyNominalMergeCandidate(GroupedWord[] words, int segStart, int segEnd)
    {
        for (var i = segStart; i + 1 < segEnd; i++)
        {
            if (CanMergeNominalStep(words[i], words[i + 1], out _, out _, out _, out _, out _))
                return true;
        }
        return false;
    }

    private static void ApplyNominalCompoundMerges(
        GroupedWord[] words,
        int segStart,
        int segmentCount,
        WordMoraSpan[] wordSpans,
        IReadOnlyList<float> boundaryProbs,
        float mergeThreshold)
    {
        if (!float.IsFinite(mergeThreshold) || mergeThreshold <= 0f || mergeThreshold > 1f)
            return;

        for (var localIdx = 0; localIdx + 1 < segmentCount;)
        {
            if (!CanMergeNominalStep(
                    words[segStart + localIdx],
                    words[segStart + localIdx + 1],
                    out _,
                    out _,
                    out var firstNextReading,
                    out var firstNextMorae,
                    out var firstNextAccent)
                || !PassesNeuralMergeThreshold(wordSpans, localIdx, localIdx + 1, boundaryProbs, mergeThreshold))
            {
                localIdx++;
                continue;
            }

            // Expand leftward to include any existing contiguous phrase prefix ending at localIdx (e.g. ご + 案内 + 以後).
            var chainStartLocal = localIdx;
            if (words[segStart + localIdx].PhrasePitch is not null)
            {
                while (chainStartLocal > 0
                    && AccentualPhrasePitchResolver.AreContiguousPhraseSlices(
                        words[segStart + chainStartLocal - 1],
                        words[segStart + chainStartLocal]))
                {
                    chainStartLocal--;
                }
            }

            var groupMorae = new List<string>();
            var groupSlices = new List<(string Reading, int MoraCount)>();
            var prefixValid = true;
            for (var p = chainStartLocal; p <= localIdx; p++)
            {
                var prefixWord = words[segStart + p];
                if (IsDisallowedOverrideForNominalPrefix(prefixWord)
                    || prefixWord.PhraseSegments.Count > 0
                    || !TryResolveWordHiraganaReading(prefixWord, out var prefixReading, out var prefixMorae))
                {
                    prefixValid = false;
                    break;
                }
                groupMorae.AddRange(prefixMorae);
                groupSlices.Add((prefixReading, prefixMorae.Count));
            }
            if (!prefixValid)
            {
                localIdx++;
                continue;
            }

            var firstNextToken = words[segStart + localIdx + 1].SourceTokens[0];
            if (!MorphologicalPitchRules.TryApplyNominalC1OrC2Rule(
                    firstNextToken.AConType,
                    groupMorae.Count,
                    firstNextAccent,
                    firstNextMorae.Count,
                    out var chainAccent))
            {
                localIdx++;
                continue;
            }

            groupMorae.AddRange(firstNextMorae);
            groupSlices.Add((firstNextReading, firstNextMorae.Count));
            var chainEndLocal = localIdx + 1;

            // Extend the nominal chain rightward across any further contiguous C1/C2 common nouns that pass the boundary gate.
            while (chainEndLocal + 1 < segmentCount
                && CanMergeNominalStep(
                    words[segStart + chainEndLocal],
                    words[segStart + chainEndLocal + 1],
                    out _,
                    out _,
                    out var nextReading,
                    out var nextMorae,
                    out var nextAccent)
                && PassesNeuralMergeThreshold(wordSpans, chainEndLocal, chainEndLocal + 1, boundaryProbs, mergeThreshold)
                && MorphologicalPitchRules.TryApplyNominalC1OrC2Rule(
                    words[segStart + chainEndLocal + 1].SourceTokens[0].AConType,
                    groupMorae.Count,
                    nextAccent,
                    nextMorae.Count,
                    out var nextChainAccent))
            {
                groupMorae.AddRange(nextMorae);
                groupSlices.Add((nextReading, nextMorae.Count));
                chainAccent = nextChainAccent;
                chainEndLocal++;
            }

            var groupCategory = MorphologicalPitchRules.MapHostCategory(words[segStart + chainEndLocal].SourceTokens) ?? "名詞";
            AccentualPhrasePitchResolver.ApplyResolvedPhraseGroup(
                words,
                segStart + chainStartLocal,
                segStart + chainEndLocal,
                groupMorae,
                chainAccent,
                groupCategory,
                groupSlices);

            localIdx = chainEndLocal + 1;
        }
    }

    private static bool PassesNeuralMergeThreshold(
        WordMoraSpan[] wordSpans,
        int prevLocalIdx,
        int nextLocalIdx,
        IReadOnlyList<float> boundaryProbs,
        float mergeThreshold)
    {
        if (wordSpans[prevLocalIdx].MoraCount <= 0 || wordSpans[nextLocalIdx].MoraCount <= 0)
            return false;

        var nextStartMora = wordSpans[nextLocalIdx].StartMora;
        if (nextStartMora <= 0 || nextStartMora >= boundaryProbs.Count)
            return false;

        var pBoundary = boundaryProbs[nextStartMora];
        return float.IsFinite(pBoundary) && (1.0f - pBoundary) >= mergeThreshold;
    }

    private static bool CanMergeNominalStep(
        GroupedWord prevWord,
        GroupedWord nextWord,
        out string prevReading,
        out IReadOnlyList<string> prevMorae,
        out string nextReading,
        out IReadOnlyList<string> nextMorae,
        out int? nextAccent)
    {
        prevReading = string.Empty;
        prevMorae = [];
        nextReading = string.Empty;
        nextMorae = [];
        nextAccent = null;

        if (prevWord.SourceTokens.Count == 0
            || nextWord.SourceTokens.Count != 1
            || IsDisallowedOverrideForNominalPrefix(prevWord)
            || nextWord.HasOverriddenReading
            || prevWord.PhraseSegments.Count > 0
            || nextWord.PhraseSegments.Count > 0)
        {
            return false;
        }

        if (!string.Equals(prevWord.SegmentId, nextWord.SegmentId, StringComparison.Ordinal))
            return false;

        var prevLast = prevWord.SourceTokens[^1];
        var nextToken = nextWord.SourceTokens[0];
        if (prevLast.StartOffset + prevLast.Surface.Length != nextToken.StartOffset)
            return false;

        if (AccentualPhrasePitchResolver.AreContiguousPhraseSlices(prevWord, nextWord))
            return false;

        if (!IsNominalHostTail(prevLast))
            return false;

        if (nextToken.PartsOfSpeech.Pos1 != "名詞"
            || nextToken.PartsOfSpeech.Pos2 != "普通名詞"
            || nextToken.AConType?.Trim() is not ("C1" or "C2"))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(nextToken.AModType) && nextToken.AModType.Trim() != "*")
            return false;

        // Do not splice into the middle or tail of an already-established phrase.
        if (nextWord.PhrasePitch is { PhraseMoraOffset: > 0 })
            return false;

        if (!TryResolveWordHiraganaReading(prevWord, out prevReading, out prevMorae)
            || !TryResolveWordHiraganaReading(nextWord, out nextReading, out nextMorae))
        {
            return false;
        }

        nextAccent = nextWord.SpanPitch is { Positions.Count: > 0 } spanPitch
            ? spanPitch.Positions[0]
            : nextToken.PitchAccentPosition;

        return MorphologicalPitchRules.TryApplyNominalC1OrC2Rule(
            nextToken.AConType,
            prevMorae.Count,
            nextAccent,
            nextMorae.Count,
            out _);
    }

    private static bool IsDisallowedOverrideForNominalPrefix(GroupedWord word)
        => word.HasOverriddenReading
            && !(word.SpanPitch is { Positions.Count: > 0, Source: SpanPitchSource.CounterRule or SpanPitchSource.Dictionary }
                && word.SourceTokens.Any(token => string.IsNullOrEmpty(token.Reading)));

    private static bool IsNominalHostTail(Token token)
        => token.PartsOfSpeech.Pos1 is "名詞" or "代名詞"
            || (token.PartsOfSpeech.Pos1 == "接尾辞" && token.PartsOfSpeech.Pos2 == "名詞的");

    private static bool TryResolveWordHiraganaReading(
        GroupedWord word,
        out string reading,
        out IReadOnlyList<string> morae)
    {
        var hira = Kana.ToHiragana(word.Reading);
        if (JapaneseText.IsHiraganaReading(hira))
        {
            var split = PitchAccent.SplitMorae(hira);
            if (split.Count > 0)
            {
                reading = hira;
                morae = split;
                return true;
            }
        }

        if (TryBuildEffectiveReading(word.SourceTokens, requireAllTokens: true, out var fallbackReading, out _))
        {
            var split = PitchAccent.SplitMorae(fallbackReading);
            if (split.Count > 0)
            {
                reading = fallbackReading;
                morae = split;
                return true;
            }
        }

        reading = string.Empty;
        morae = [];
        return false;
    }

    private readonly record struct WordMoraSpan(int StartMora, int MoraCount, string EffectiveReading, bool IsAligned);

    private static WordMoraSpan[] BuildWordMoraSpans(
        GroupedWord[] words,
        int segStart,
        int segmentCount,
        IReadOnlyList<int> tokenWordIndex,
        IReadOnlyList<int> moraTokenIndices)
    {
        var starts = new int[segmentCount];
        var ends = new int[segmentCount];
        var counts = new int[segmentCount];
        var contiguous = new bool[segmentCount];
        Array.Fill(starts, -1);
        Array.Fill(ends, -1);
        Array.Fill(contiguous, true);

        for (var moraIdx = 0; moraIdx < moraTokenIndices.Count; moraIdx++)
        {
            var tokenIdx = moraTokenIndices[moraIdx];
            if (tokenIdx < 0 || tokenIdx >= tokenWordIndex.Count)
                return new WordMoraSpan[segmentCount];

            var localIdx = tokenWordIndex[tokenIdx] - segStart;
            if (localIdx < 0 || localIdx >= segmentCount)
                return new WordMoraSpan[segmentCount];

            if (starts[localIdx] < 0)
            {
                starts[localIdx] = moraIdx;
                ends[localIdx] = moraIdx + 1;
            }
            else if (ends[localIdx] == moraIdx)
            {
                ends[localIdx] = moraIdx + 1;
            }
            else
            {
                contiguous[localIdx] = false;
            }
            counts[localIdx]++;
        }

        var spans = new WordMoraSpan[segmentCount];
        for (var localIdx = 0; localIdx < segmentCount; localIdx++)
        {
            var word = words[segStart + localIdx];
            if (counts[localIdx] == 0)
                continue;

            var effectiveReading = string.Empty;
            var aligned = contiguous[localIdx]
                && !word.HasOverriddenReading
                && TryBuildEffectiveReading(word.SourceTokens, requireAllTokens: false, out effectiveReading, out var expectedMorae)
                && expectedMorae == counts[localIdx];

            spans[localIdx] = aligned
                ? new WordMoraSpan(starts[localIdx], counts[localIdx], effectiveReading, true)
                : new WordMoraSpan(starts[localIdx], counts[localIdx], string.Empty, false);
        }
        return spans;
    }

    private static bool TryMatchContiguousWordRange(
        WordMoraSpan[] spans,
        int phraseStart,
        int phraseEnd,
        out int wStart,
        out int wEnd)
    {
        wStart = -1;
        wEnd = -1;
        for (var i = 0; i < spans.Length; i++)
        {
            if (spans[i].MoraCount > 0 && spans[i].StartMora == phraseStart)
            {
                wStart = i;
                break;
            }
        }
        if (wStart < 0)
            return false;

        var cursor = phraseStart;
        for (var i = wStart; i < spans.Length; i++)
        {
            var span = spans[i];
            if (span.MoraCount == 0 || !span.IsAligned || span.StartMora != cursor)
                return false;

            cursor += span.MoraCount;
            if (cursor == phraseEnd)
            {
                wEnd = i;
                return true;
            }
            if (cursor > phraseEnd)
                return false;
        }
        return false;
    }

    private static bool HasDeterministicContentPitch(GroupedWord word)
        => word.SpanPitch is { Source: not SpanPitchSource.NeuralFallback }
            || word.WordPitch is not null
            || (word.SourceTokens.Count == 1
                && word.Token.PitchAccentPosition is not null
                && word.SourceTokens[0].PartsOfSpeech.Pos1 is not ("助詞" or "助動詞" or "接尾辞"));

    private static bool IsHostConsistent(GroupedWord host, int hostMoraCount, int phraseAccentPosition)
    {
        int? deterministicHostAccent = null;
        if (host.SpanPitch is { Source: not SpanPitchSource.NeuralFallback, Positions.Count: > 0 } spanPitch)
            deterministicHostAccent = spanPitch.Positions[0];
        else if (host.SourceTokens.Count == 1 && host.Token.PitchAccentPosition is int tokenAccent)
            deterministicHostAccent = tokenAccent;

        if (deterministicHostAccent is not int hostAccent)
            return true;

        if (hostAccent == 0)
            return !(phraseAccentPosition >= 1 && phraseAccentPosition < hostMoraCount);

        return !(phraseAccentPosition >= 1
            && phraseAccentPosition <= hostMoraCount
            && phraseAccentPosition != hostAccent);
    }

    private static bool HasUnresolvedPitch(GroupedWord word)
    {
        if (word.PhrasePitch is not null
            || word.SpanPitch is not null
            || word.PhraseSegments.Count > 0
            || word.WordPitch is not null
            || word.HasOverriddenReading
            || word.SourceTokens.Count == 0)
        {
            return false;
        }

        foreach (var token in word.SourceTokens)
        {
            if (IsSkippedPos(token.PartsOfSpeech.Pos1))
                continue;
            if (token.PitchAccentPosition is null)
                return true;
        }
        return false;
    }

    private static bool IsCompoundCandidate(GroupedWord word)
    {
        if (word.SpanPitch is not null || word.HasOverriddenReading || word.SourceTokens.Count < 2)
            return false;

        var allNominal = true;
        var hasNominalCore = false;
        var allVerbalOrAdjectival = true;
        var hasVerbalOrAdjectivalCore = false;

        foreach (var token in word.SourceTokens)
        {
            var pos1 = token.PartsOfSpeech.Pos1;
            if (pos1 is "助詞" or "助動詞" or "補助記号" or "記号" or "空白")
                return false;

            if (pos1 is "名詞" or "接頭辞" or "接尾辞" or "形状詞" or "代名詞")
            {
                if (pos1 is not ("接頭辞" or "接尾辞"))
                    hasNominalCore = true;
            }
            else
            {
                allNominal = false;
            }

            if (pos1 is "動詞" or "形容詞" or "接頭辞" or "接尾辞")
            {
                if (pos1 is "動詞" or "形容詞")
                    hasVerbalOrAdjectivalCore = true;
            }
            else
            {
                allVerbalOrAdjectival = false;
            }
        }

        return (allNominal && hasNominalCore) || (allVerbalOrAdjectival && hasVerbalOrAdjectivalCore);
    }

    private static bool TryBuildEffectiveReading(
        IReadOnlyList<Token> tokens,
        bool requireAllTokens,
        out string effectiveReading,
        out int moraCount)
    {
        effectiveReading = string.Empty;
        moraCount = 0;

        var parts = new List<string>(tokens.Count);
        foreach (var token in tokens)
        {
            var tokenReading = ResolveEffectiveTokenReading(token);
            if (tokenReading.Length == 0)
            {
                if (requireAllTokens)
                    return false;
                continue;
            }
            parts.Add(tokenReading);
        }
        if (parts.Count == 0)
            return false;

        effectiveReading = string.Concat(parts);
        moraCount = PitchAccent.SplitMorae(effectiveReading).Count;
        return moraCount > 0;
    }

    private static string ResolveEffectiveTokenReading(Token token)
    {
        if (IsSkippedPos(token.PartsOfSpeech.Pos1))
            return string.Empty;

        var reading = Kana.ToHiragana(token.Reading);
        if (Kana.IsHiraganaReading(reading) && PitchAccent.SplitMorae(reading).Count > 0)
            return reading;

        if (string.IsNullOrWhiteSpace(token.Reading) || token.Reading.Trim() == "*")
        {
            var surfaceHira = Kana.ToHiragana(token.Surface);
            if (Kana.IsHiraganaReading(surfaceHira) && PitchAccent.SplitMorae(surfaceHira).Count > 0)
                return surfaceHira;
        }
        return string.Empty;
    }

    private static bool IsSkippedPos(string pos1)
        => pos1 is "空白" or "補助記号" or "記号";
}

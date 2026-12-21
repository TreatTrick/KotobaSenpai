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
        var anyUnresolved = false;
        for (var i = segStart; i < segEnd; i++)
        {
            if (HasUnresolvedPitch(words[i]))
            {
                anyUnresolved = true;
                break;
            }
        }
        // Zero-overhead fast path: skip ONNX inference completely when Layers 1-4 cover every word.
        if (!anyUnresolved)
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

        var prediction = predictor.PredictSentence(segmentTokens);
        if (prediction is null || prediction.Phrases.Count == 0 || prediction.MoraTokenIndices.Count == 0)
            return;

        var wordSpans = BuildWordMoraSpans(words, segStart, segmentCount, tokenWordIndex, prediction.MoraTokenIndices);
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

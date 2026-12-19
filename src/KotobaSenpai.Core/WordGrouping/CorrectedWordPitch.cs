using System.Globalization;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.WordGrouping;

internal sealed record CorrectedWordPitchResolution(
    SpanPitch? SpanPitch,
    WordPitchReference? WordPitch,
    IReadOnlyList<PitchAccentSummary> Segments);

internal static class CorrectedWordPitch
{
    internal static WordPitchReference? Find(GroupedWord word, IWordPitchLookup lookup)
        => Resolve(word, lookup)?.WordPitch;

    internal static CorrectedWordPitchResolution? Resolve(GroupedWord word, IWordPitchLookup lookup)
    {
        if (FindChangedToken(word) is not { } correction)
            return null;

        var token = word.SourceTokens[correction.TokenIndex];
        if (!JapaneseText.ContainsKanji(token.Surface))
            return null;

        var candidates = lookup.FindWordPitchCandidates(token, correction.Reading);
        if (candidates.Count == 0)
            return null;

        var spanPitch = TryResolveSpanPitch(word, correction.TokenIndex, correction.Reading, candidates);
        if (spanPitch is not null)
            return new(spanPitch, null, []);

        var wordPositions = new List<int>();
        WordPitchCandidate? primaryCandidate = null;
        foreach (var candidate in candidates)
        {
            if (candidate.Positions.Count > 0 && primaryCandidate is null)
                primaryCandidate = candidate;
            foreach (var position in candidate.Positions)
            {
                if (!wordPositions.Contains(position))
                    wordPositions.Add(position);
            }
        }
        if (wordPositions.Count == 0 || primaryCandidate is null)
            return null;

        var primarySubstituted = primaryCandidate.HasMorphologicalMetadata
            ? BuildSubstitutedToken(
                token,
                correction.Reading,
                primaryCandidate,
                primaryCandidate.Positions[0].ToString(CultureInfo.InvariantCulture))
            : null;

        var wordPitch = new WordPitchReference(token.Surface, correction.Reading, wordPositions.AsReadOnly());
        var segments = BuildSegments(
            word.SourceTokens,
            correction.TokenIndex,
            correction.Reading,
            wordPositions[0],
            primarySubstituted);
        return new(null, wordPitch, segments);
    }

    private static SpanPitch? TryResolveSpanPitch(
        GroupedWord word,
        int changedTokenIndex,
        string correctedReading,
        IReadOnlyList<WordPitchCandidate> candidates)
    {
        var effectiveReading = Kana.ToHiragana(word.Reading);
        var spanMoraCount = PitchAccent.SplitMorae(effectiveReading).Count;
        if (!JapaneseText.IsHiraganaReading(effectiveReading) || spanMoraCount == 0)
            return null;

        var sourceToken = word.SourceTokens[changedTokenIndex];
        var derivedPositions = new List<int>();
        foreach (var candidate in candidates)
        {
            if (!candidate.HasMorphologicalMetadata)
                continue;

            var accentValues = candidate.Positions.Count > 0
                ? candidate.Positions.Select(position => position.ToString(CultureInfo.InvariantCulture)).ToArray()
                : ["*"];
            foreach (var aType in accentValues)
            {
                var substituted = word.SourceTokens.ToArray();
                substituted[changedTokenIndex] = BuildSubstitutedToken(sourceToken, correctedReading, candidate, aType);
                if (MorphologicalPitchRules.ResolvePosition(substituted) is int position
                    && position >= 0
                    && position <= spanMoraCount
                    && !derivedPositions.Contains(position))
                {
                    derivedPositions.Add(position);
                }
            }
        }

        return derivedPositions.Count == 0
            ? null
            : new SpanPitch(effectiveReading, derivedPositions.AsReadOnly(), SpanPitchSource.MorphologicalRule);
    }

    private static Token BuildSubstitutedToken(
        Token source,
        string correctedReading,
        WordPitchCandidate candidate,
        string aType)
        => new(
            source.Surface,
            source.Lemma,
            source.OrthBase,
            correctedReading,
            source.BaseReading,
            correctedReading,
            source.PartsOfSpeech,
            candidate.ConjugationType,
            candidate.ConjugationForm,
            aType,
            source.StartOffset,
            candidate.AConType,
            candidate.AModType);

    private static IReadOnlyList<PitchAccentSummary> BuildSegments(
        IReadOnlyList<Token> tokens,
        int changedTokenIndex,
        string correctedReading,
        int correctedPosition,
        Token? primarySubstituted)
    {
        var result = new List<PitchAccentSummary>(tokens.Count);
        var offset = 0;
        var index = 0;
        while (index < tokens.Count)
        {
            if (index == changedTokenIndex)
            {
                if (primarySubstituted is not null && IsInflectingBase(primarySubstituted))
                {
                    var changedRunEnd = FindInflectionContinuationEnd(tokens, index + 1, tokens.Count);
                    if (changedRunEnd > index + 1)
                    {
                        var run = new Token[changedRunEnd - index];
                        run[0] = primarySubstituted;
                        for (var i = 1; i < run.Length; i++)
                            run[i] = tokens[index + i];

                        var runSurface = string.Concat(run.Select(t => t.Surface));
                        var runReading = string.Concat(run.Select(t => Kana.ToHiragana(t.Reading)));
                        var runPosition = MorphologicalPitchRules.ResolvePosition(run);
                        var runPattern = PitchAccent.CreatePattern(runReading, runPosition);
                        if (runPattern is not null)
                        {
                            result.Add(new PitchAccentSummary(
                                runSurface,
                                runReading,
                                offset,
                                runPattern.AccentPosition,
                                runPattern.Notation));
                            offset += runSurface.Length;
                            index = changedRunEnd;
                            continue;
                        }
                    }
                }

                var changed = tokens[index];
                var pattern = PitchAccent.CreatePattern(correctedReading, correctedPosition);
                result.Add(new PitchAccentSummary(
                    changed.Surface,
                    correctedReading,
                    offset,
                    pattern?.AccentPosition,
                    pattern?.Notation));
                offset += changed.Surface.Length;
                index++;
                continue;
            }

            var runEnd = FindUnchangedInflectionEnd(tokens, index, changedTokenIndex);
            if (runEnd > index + 1)
            {
                var run = tokens.Skip(index).Take(runEnd - index).ToArray();
                var surface = string.Concat(run.Select(t => t.Surface));
                var reading = string.Concat(run.Select(t => Kana.ToHiragana(t.Reading)));
                var position = MorphologicalPitchRules.ResolvePosition(run);
                var pattern = PitchAccent.CreatePattern(reading, position);
                result.Add(new PitchAccentSummary(
                    surface,
                    reading,
                    offset,
                    pattern?.AccentPosition,
                    pattern?.Notation));
                offset += surface.Length;
                index = runEnd;
                continue;
            }

            var token = tokens[index];
            var singlePosition = MorphologicalPitchRules.ResolvePosition([token]) ?? token.PitchAccentPosition;
            var singlePattern = PitchAccent.CreatePattern(token.Reading, singlePosition);
            result.Add(new PitchAccentSummary(
                token.Surface,
                token.Reading,
                offset,
                singlePattern?.AccentPosition,
                singlePattern?.Notation));
            offset += token.Surface.Length;
            index++;
        }

        return result;
    }

    private static int FindUnchangedInflectionEnd(IReadOnlyList<Token> tokens, int start, int changedTokenIndex)
    {
        var first = tokens[start];
        if (!IsInflectingBase(first))
            return start + 1;

        var limit = changedTokenIndex > start ? changedTokenIndex : tokens.Count;
        return FindInflectionContinuationEnd(tokens, start + 1, limit);
    }

    private static int FindInflectionContinuationEnd(IReadOnlyList<Token> tokens, int start, int limit)
    {
        var end = start;
        while (end < limit && IsInflectionContinuation(tokens[end]))
            end++;
        return end;
    }

    private static bool IsInflectingBase(Token token)
        => token.PartsOfSpeech.Pos1 is "動詞" or "形容詞" or "助動詞"
            || (token.PartsOfSpeech.Pos1 == "接尾辞" && token.PartsOfSpeech.Pos2 == "形容詞的");

    private static bool IsInflectionContinuation(Token token)
        => token.PartsOfSpeech.Pos1 == "助動詞"
            || (token.PartsOfSpeech.Pos1 == "助詞"
                && token.PartsOfSpeech.Pos2 == "接続助詞"
                && token.Surface is "て" or "で");

    private static (int TokenIndex, string Reading)? FindChangedToken(GroupedWord word)
    {
        var readings = word.SourceTokens.Select(token => Kana.ToHiragana(token.Reading)).ToArray();
        var effectiveReading = Kana.ToHiragana(word.Reading);
        if (readings.Any(string.IsNullOrEmpty) || !JapaneseText.IsHiraganaReading(effectiveReading))
            return null;

        // Only assign a new reading when all the other token readings anchor one changed token.
        int? matchedTokenIndex = null;
        string matchedReading = string.Empty;
        for (var index = 0; index < readings.Length; index++)
        {
            var prefix = string.Concat(readings.Take(index));
            var suffix = string.Concat(readings.Skip(index + 1));
            if (prefix.Length + suffix.Length >= effectiveReading.Length
                || !effectiveReading.StartsWith(prefix, StringComparison.Ordinal)
                || !effectiveReading.EndsWith(suffix, StringComparison.Ordinal))
                continue;

            var reading = effectiveReading[prefix.Length..(effectiveReading.Length - suffix.Length)];
            if (reading == readings[index])
                continue;
            if (matchedTokenIndex is not null)
                return null;

            matchedTokenIndex = index;
            matchedReading = reading;
        }

        return matchedTokenIndex is int tokenIndex ? (tokenIndex, matchedReading) : null;
    }
}

using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.WordGrouping;

internal static partial class AccentualPhrasePitchResolver
{
    private static void ApplyTrailingClauseCrossSpanAttachments(GroupedWord[] words)
    {
        for (var i = 0; i < words.Length - 1;)
        {
            var hostWord = words[i];
            if (hostWord.PhrasePitch is not null
                || hostWord.SpanPitch is not null
                || hostWord.HasOverriddenReading
                || hostWord.SourceTokens.Count <= 1)
            {
                i++;
                continue;
            }

            var tailToken = hostWord.SourceTokens[^1];
            if (tailToken.PartsOfSpeech.Pos1 is "助詞" or "助動詞" or "補助記号" or "記号")
            {
                i++;
                continue;
            }

            var existingSegments = hostWord.PhraseSegments;
            if (existingSegments.Count > 0)
            {
                var trailing = existingSegments[^1];
                if (trailing.Surface != tailToken.Surface
                    || trailing.Pitch is not { } trailingPitch
                    || trailingPitch.PhraseMoraOffset != 0
                    || trailingPitch.HighMorae.Count != trailingPitch.PhraseMoraCount)
                {
                    i++;
                    continue;
                }
            }

            if (!TryGetHiraganaMoraCount(tailToken.Reading, out var tailReading, out var tailMoraCount)
                || MorphologicalPitchRules.MapHostCategory([tailToken]) is not { } tailCategory)
            {
                i++;
                continue;
            }

            var tailAccentCandidate = MorphologicalPitchRules.ResolvePosition([tailToken]) ?? tailToken.PitchAccentPosition;
            if (tailAccentCandidate is not int tailAccent || tailAccent < 0 || tailAccent > tailMoraCount)
            {
                i++;
                continue;
            }

            var tailMorae = PitchAccent.SplitMorae(tailReading);
            var attachedTokens = new List<Token>();
            var externalSlices = new List<(int WordIndex, string Reading, int MoraCount)>();
            int? bestAccent = null;
            var bestTotalMorae = tailMoraCount;

            var j = i + 1;
            while (j < words.Length)
            {
                var prev = words[j - 1];
                var next = words[j];
                if (next.PhrasePitch is not null
                    || !string.Equals(prev.SegmentId, next.SegmentId, StringComparison.Ordinal)
                    || prev.SourceTokens.Count == 0
                    || next.SourceTokens.Count == 0
                    || prev.SourceTokens[^1].StartOffset + prev.SourceTokens[^1].Surface.Length != next.SourceTokens[0].StartOffset
                    || next.HasOverriddenReading
                    || !next.SourceTokens.All(token => token.PartsOfSpeech.Pos1 is "助詞" or "助動詞")
                    || !TryGetHiraganaMoraCount(next.Reading, out var memberReading, out var memberMoraCount))
                {
                    break;
                }

                var candidateTokens = new List<Token>(attachedTokens.Count + next.SourceTokens.Count);
                candidateTokens.AddRange(attachedTokens);
                candidateTokens.AddRange(next.SourceTokens);

                if (MorphologicalPitchRules.ResolveAttachedFunctionPosition(
                        tailMorae, tailAccent, tailCategory, candidateTokens) is not int resolvedAccent
                    || resolvedAccent < 0
                    || resolvedAccent > bestTotalMorae + memberMoraCount)
                {
                    break;
                }

                attachedTokens = candidateTokens;
                bestAccent = resolvedAccent;
                bestTotalMorae += memberMoraCount;
                externalSlices.Add((j, memberReading, memberMoraCount));
                j++;
            }

            if (externalSlices.Count == 0 || bestAccent is not int phraseAccent)
            {
                i++;
                continue;
            }

            var fullPattern = PitchAccent.BuildPattern(phraseAccent, bestTotalMorae);
            var updatedSegments = existingSegments.Count > 0
                ? existingSegments.ToArray()
                : BuildStandalonePrefixSegments(hostWord.SourceTokens);

            var tailSurfaceOffset = updatedSegments[^1].SurfaceOffset;
            updatedSegments[^1] = new AccentualPhraseSegment(
                tailToken.Surface,
                tailSurfaceOffset,
                tailReading,
                new AccentualPhrasePitch(
                    tailReading,
                    fullPattern.Take(tailMoraCount).ToArray(),
                    phraseAccent,
                    0,
                    bestTotalMorae));
            words[i] = hostWord.WithPhraseSegments(updatedSegments);

            var moraOffset = tailMoraCount;
            foreach (var (wordIndex, reading, moraCount) in externalSlices)
            {
                words[wordIndex] = words[wordIndex].WithPhrasePitch(new AccentualPhrasePitch(
                    reading,
                    fullPattern.Skip(moraOffset).Take(moraCount).ToArray(),
                    phraseAccent,
                    moraOffset,
                    bestTotalMorae));
                moraOffset += moraCount;
            }

            i = externalSlices[^1].WordIndex + 1;
        }
    }

    private static AccentualPhraseSegment[] BuildStandalonePrefixSegments(IReadOnlyList<Token> tokens)
    {
        var segments = new AccentualPhraseSegment[tokens.Count];
        var offset = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            var position = MorphologicalPitchRules.ResolvePosition([token]) ?? token.PitchAccentPosition;
            segments[i] = BuildStandaloneSegment(token.Surface, offset, token.Reading, position);
            offset += token.Surface.Length;
        }
        return segments;
    }

    private static IReadOnlyList<AccentualPhraseSegment> ResolveOverriddenIntraSpan(GroupedWord word)
    {
        if (word.CorrectedPitchAccents.Count < 2)
            return [];

        if (!TryAlignCorrectedUnits(word.SourceTokens, word.CorrectedPitchAccents, out var units))
            return [];

        var result = new List<AccentualPhraseSegment>(units.Count);
        var attachedAny = false;
        for (var i = 0; i < units.Count;)
        {
            var host = units[i];
            if (!TryResolveUnitHost(host, out var hostReading, out var hostMorae, out var hostAccent, out var hostCategory))
            {
                result.Add(BuildStandaloneSegment(
                    host.Summary.Surface, host.Summary.SurfaceOffset, host.Summary.Reading, host.Summary.AccentPosition));
                i++;
                continue;
            }

            var attachedTokens = new List<Token>();
            var memberSlices = new List<(int UnitIndex, string Reading, int MoraCount)>
            {
                (i, hostReading, hostMorae.Count),
            };
            int? bestAccent = null;
            var bestTotalMorae = hostMorae.Count;

            var j = i + 1;
            while (j < units.Count)
            {
                var prev = units[j - 1];
                var next = units[j];
                if (!CanAttachUnit(prev, next, out var memberReading, out var memberMoraCount))
                    break;

                var candidateTokens = new List<Token>(attachedTokens.Count + next.Tokens.Count);
                candidateTokens.AddRange(attachedTokens);
                candidateTokens.AddRange(next.Tokens);

                if (MorphologicalPitchRules.ResolveAttachedFunctionPosition(
                        hostMorae, hostAccent, hostCategory, candidateTokens) is not int resolvedAccent
                    || resolvedAccent < 0
                    || resolvedAccent > bestTotalMorae + memberMoraCount)
                {
                    break;
                }

                attachedTokens = candidateTokens;
                bestAccent = resolvedAccent;
                bestTotalMorae += memberMoraCount;
                memberSlices.Add((j, memberReading, memberMoraCount));
                j++;
            }

            if (memberSlices.Count >= 2 && bestAccent is int phraseAccent)
            {
                attachedAny = true;
                var fullPattern = PitchAccent.BuildPattern(phraseAccent, bestTotalMorae);
                var moraOffset = 0;
                foreach (var (unitIndex, reading, moraCount) in memberSlices)
                {
                    var member = units[unitIndex].Summary;
                    var slice = fullPattern.Skip(moraOffset).Take(moraCount).ToArray();
                    result.Add(new AccentualPhraseSegment(
                        member.Surface,
                        member.SurfaceOffset,
                        reading,
                        new AccentualPhrasePitch(reading, slice, phraseAccent, moraOffset, bestTotalMorae)));
                    moraOffset += moraCount;
                }

                i = memberSlices[^1].UnitIndex + 1;
            }
            else
            {
                result.Add(BuildStandaloneSegment(
                    host.Summary.Surface, host.Summary.SurfaceOffset, host.Summary.Reading, host.Summary.AccentPosition));
                i++;
            }
        }

        return attachedAny ? result : [];
    }

    private static IReadOnlyList<AccentualPhraseSegment> ResolveUnoverriddenIntraSpan(GroupedWord word)
    {
        var tokens = word.SourceTokens;
        var surfaceOffsets = new int[tokens.Count];
        var offset = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            surfaceOffsets[i] = offset;
            offset += tokens[i].Surface.Length;
        }

        var result = new List<AccentualPhraseSegment>(tokens.Count);
        var attachedAny = false;
        for (var i = 0; i < tokens.Count;)
        {
            var hostToken = tokens[i];
            if (hostToken.PartsOfSpeech.Pos1 is "助詞" or "助動詞" or "補助記号" or "記号"
                || !TryGetHiraganaMoraCount(hostToken.Reading, out var hostReading, out var hostMoraCount))
            {
                var singlePosition = MorphologicalPitchRules.ResolvePosition([hostToken]) ?? hostToken.PitchAccentPosition;
                result.Add(BuildStandaloneSegment(hostToken.Surface, surfaceOffsets[i], hostToken.Reading, singlePosition));
                i++;
                continue;
            }

            var candidateTokens = new List<Token> { hostToken };
            var memberSlices = new List<(int TokenIndex, string Reading, int MoraCount)>
            {
                (i, hostReading, hostMoraCount),
            };
            int? bestAccent = null;
            var bestTotalMorae = hostMoraCount;

            var j = i + 1;
            while (j < tokens.Count)
            {
                var prev = tokens[j - 1];
                var next = tokens[j];
                if (prev.StartOffset + prev.Surface.Length != next.StartOffset
                    || next.PartsOfSpeech.Pos1 is not ("助詞" or "助動詞")
                    || !TryGetHiraganaMoraCount(next.Reading, out var memberReading, out var memberMoraCount))
                {
                    break;
                }

                candidateTokens.Add(next);
                // Use ResolvePosition so host AModType conjugation shifts (e.g. 垂れ(M4@1) + た) are preserved.
                if (MorphologicalPitchRules.ResolvePosition(candidateTokens) is not int resolvedAccent
                    || resolvedAccent < 0
                    || resolvedAccent > bestTotalMorae + memberMoraCount)
                {
                    break;
                }

                bestAccent = resolvedAccent;
                bestTotalMorae += memberMoraCount;
                memberSlices.Add((j, memberReading, memberMoraCount));
                j++;
            }

            if (memberSlices.Count >= 2 && bestAccent is int phraseAccent)
            {
                attachedAny = true;
                var fullPattern = PitchAccent.BuildPattern(phraseAccent, bestTotalMorae);
                var moraOffset = 0;
                foreach (var (tokenIndex, reading, moraCount) in memberSlices)
                {
                    var memberToken = tokens[tokenIndex];
                    var slice = fullPattern.Skip(moraOffset).Take(moraCount).ToArray();
                    result.Add(new AccentualPhraseSegment(
                        memberToken.Surface,
                        surfaceOffsets[tokenIndex],
                        reading,
                        new AccentualPhrasePitch(reading, slice, phraseAccent, moraOffset, bestTotalMorae)));
                    moraOffset += moraCount;
                }

                i = memberSlices[^1].TokenIndex + 1;
            }
            else
            {
                var singlePosition = MorphologicalPitchRules.ResolvePosition([hostToken]) ?? hostToken.PitchAccentPosition;
                result.Add(BuildStandaloneSegment(hostToken.Surface, surfaceOffsets[i], hostToken.Reading, singlePosition));
                i++;
            }
        }

        return attachedAny ? result : [];
    }

    private readonly record struct AlignedUnit(PitchAccentSummary Summary, IReadOnlyList<Token> Tokens);

    private static bool TryAlignCorrectedUnits(
        IReadOnlyList<Token> sourceTokens,
        IReadOnlyList<PitchAccentSummary> summaries,
        out List<AlignedUnit> units)
    {
        units = new List<AlignedUnit>(summaries.Count);
        var tokenIndex = 0;
        var surfaceOffset = 0;
        foreach (var summary in summaries)
        {
            if (summary.SurfaceOffset != surfaceOffset || summary.Surface.Length == 0 || tokenIndex >= sourceTokens.Count)
                return false;

            var matched = new List<Token>();
            var length = 0;
            while (tokenIndex < sourceTokens.Count && length < summary.Surface.Length)
            {
                var token = sourceTokens[tokenIndex++];
                matched.Add(token);
                length += token.Surface.Length;
            }

            if (length != summary.Surface.Length
                || !string.Equals(string.Concat(matched.Select(t => t.Surface)), summary.Surface, StringComparison.Ordinal))
            {
                return false;
            }

            units.Add(new AlignedUnit(summary, matched));
            surfaceOffset += length;
        }

        return tokenIndex == sourceTokens.Count;
    }

    private static bool TryResolveUnitHost(
        AlignedUnit unit,
        out string hostReading,
        out IReadOnlyList<string> hostMorae,
        out int hostAccent,
        out string hostCategory)
    {
        hostReading = string.Empty;
        hostMorae = [];
        hostAccent = 0;
        hostCategory = string.Empty;

        if (unit.Tokens.Count == 0
            || unit.Tokens.All(token => token.PartsOfSpeech.Pos1 is "助詞" or "助動詞" or "補助記号" or "記号")
            || unit.Summary.AccentPosition is not int candidateAccent)
        {
            return false;
        }

        var candidateReading = Kana.ToHiragana(unit.Summary.Reading);
        if (!JapaneseText.IsHiraganaReading(candidateReading))
            return false;

        var morae = PitchAccent.SplitMorae(candidateReading);
        if (morae.Count == 0 || candidateAccent < 0 || candidateAccent > morae.Count)
            return false;

        var category = MorphologicalPitchRules.MapHostCategory(unit.Tokens);
        if (category is null)
            return false;

        hostReading = candidateReading;
        hostMorae = morae;
        hostAccent = candidateAccent;
        hostCategory = category;
        return true;
    }

    private static bool CanAttachUnit(
        AlignedUnit previous,
        AlignedUnit next,
        out string memberReading,
        out int memberMoraCount)
    {
        memberReading = string.Empty;
        memberMoraCount = 0;

        if (previous.Tokens.Count == 0 || next.Tokens.Count == 0)
            return false;

        var prevLast = previous.Tokens[^1];
        var nextFirst = next.Tokens[0];
        if (prevLast.StartOffset + prevLast.Surface.Length != nextFirst.StartOffset)
            return false;

        if (!next.Tokens.All(token => token.PartsOfSpeech.Pos1 is "助詞" or "助動詞"))
            return false;

        var reading = Kana.ToHiragana(next.Summary.Reading);
        var sourceReading = Kana.ToHiragana(string.Concat(next.Tokens.Select(token => token.Reading)));
        if (!string.Equals(reading, sourceReading, StringComparison.Ordinal)
            || !JapaneseText.IsHiraganaReading(reading))
        {
            return false;
        }

        var morae = PitchAccent.SplitMorae(reading);
        if (morae.Count == 0)
            return false;

        memberReading = reading;
        memberMoraCount = morae.Count;
        return true;
    }

    private static AccentualPhraseSegment BuildStandaloneSegment(
        string surface,
        int surfaceOffset,
        string rawReading,
        int? accentPosition)
    {
        var reading = Kana.ToHiragana(rawReading);
        if (accentPosition is int position && JapaneseText.IsHiraganaReading(reading))
        {
            var morae = PitchAccent.SplitMorae(reading);
            if (morae.Count > 0 && position >= 0 && position <= morae.Count)
            {
                return new AccentualPhraseSegment(
                    surface,
                    surfaceOffset,
                    reading,
                    new AccentualPhrasePitch(
                        reading,
                        PitchAccent.BuildPattern(position, morae.Count),
                        position,
                        0,
                        morae.Count));
            }
        }

        return new AccentualPhraseSegment(surface, surfaceOffset, reading, null);
    }
}

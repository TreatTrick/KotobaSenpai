using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.WordGrouping;

/// <summary>
/// Projects connected Accentual Phrase (文節 / アクセント句) pitch slices onto contiguous
/// <c>host content word + function word(s)</c> spans without altering span boundaries or hover lexical pitch.
/// </summary>
internal static partial class AccentualPhrasePitchResolver
{
    public static void ApplyTo(GroupedWord[] words)
    {
        ArgumentNullException.ThrowIfNull(words);
        for (var i = 0; i < words.Length; i++)
        {
            if (words[i].PhrasePitch is not null || words[i].PhraseSegments.Count > 0)
                words[i] = words[i].WithPhrasePitch(null).WithPhraseSegments([]);
        }

        for (var i = 0; i < words.Length;)
        {
            IReadOnlyList<string> phraseMorae;
            int phraseBaseAccent;
            string phraseCategory;
            List<(int WordIndex, string Reading, int MoraCount)> memberSlices;
            int? bestAccent;
            int bestTotalMorae;
            int nextIndex;

            if (TryResolvePrefixedHost(
                    words, i, out phraseMorae, out phraseBaseAccent, out phraseCategory, out memberSlices, out nextIndex))
            {
                bestAccent = phraseBaseAccent;
                bestTotalMorae = phraseMorae.Count;
            }
            else if (TryResolveHost(words[i], out var hostReading, out var hostMorae, out var hostAccent, out var hostCategory))
            {
                phraseMorae = hostMorae;
                phraseBaseAccent = hostAccent;
                phraseCategory = hostCategory;
                memberSlices = [(i, hostReading, hostMorae.Count)];
                bestAccent = null;
                bestTotalMorae = hostMorae.Count;
                nextIndex = i + 1;
            }
            else
            {
                i++;
                continue;
            }

            var baseMorae = new List<string>(phraseMorae);
            var attachedTokens = new List<Token>();
            var hasAttachedFunctionWord = false;

            var j = nextIndex;
            while (j < words.Length)
            {
                if (CanAttachSuffixOrFunction(
                        words[j - 1], words[j], hasAttachedFunctionWord,
                        out var memberReading, out var memberMoraCount, out var endsWithFunctionWord))
                {
                    var candidateTokens = new List<Token>(attachedTokens.Count + words[j].SourceTokens.Count);
                    candidateTokens.AddRange(attachedTokens);
                    candidateTokens.AddRange(words[j].SourceTokens);

                    if (MorphologicalPitchRules.ResolveAttachedAffixAndFunctionPosition(
                            baseMorae, phraseBaseAccent, phraseCategory, candidateTokens) is int resolvedAccent
                        && resolvedAccent >= 0
                        && resolvedAccent <= bestTotalMorae + memberMoraCount)
                    {
                        attachedTokens = candidateTokens;
                        bestAccent = resolvedAccent;
                        bestTotalMorae += memberMoraCount;
                        memberSlices.Add((j, memberReading, memberMoraCount));
                        hasAttachedFunctionWord = endsWithFunctionWord;
                        j++;
                        continue;
                    }
                }

                if (TryResolveAttachedKoNameSuffix(
                        words[j - 1], words[j], memberSlices.Count, hasAttachedFunctionWord, baseMorae, out var koAccent))
                {
                    baseMorae.Add("こ");
                    phraseBaseAccent = koAccent;
                    phraseCategory = "名詞";
                    attachedTokens.Clear();
                    bestAccent = koAccent;
                    bestTotalMorae += 1;
                    memberSlices.Add((j, "こ", 1));
                    hasAttachedFunctionWord = false;
                    j++;
                    continue;
                }

                if (TryResolveAttachedVerbalSpan(
                        words[j - 1], words[j], hasAttachedFunctionWord, phraseCategory, attachedTokens,
                        out var verbalReading, out var verbalMorae, out var verbalAccent, out var verbalCategory)
                    && TryFoldPendingAttachedTokens(baseMorae, ref phraseBaseAccent, attachedTokens, bestAccent))
                {
                    var n1 = baseMorae.Count;
                    var m1 = phraseBaseAccent;
                    var combinedAccent = m1 > 0 ? m1 : (verbalAccent == 0 ? 0 : n1 + verbalAccent);
                    baseMorae.AddRange(verbalMorae);
                    phraseBaseAccent = combinedAccent;
                    phraseCategory = verbalCategory;
                    bestAccent = combinedAccent;
                    bestTotalMorae += verbalMorae.Count;
                    memberSlices.Add((j, verbalReading, verbalMorae.Count));
                    hasAttachedFunctionWord = true;
                    j++;
                    continue;
                }

                break;
            }

            if (memberSlices.Count >= 2 && bestAccent is int phraseAccent)
            {
                var fullPattern = PitchAccent.BuildPattern(phraseAccent, bestTotalMorae);
                var moraOffset = 0;
                foreach (var (wordIndex, reading, moraCount) in memberSlices)
                {
                    var slice = fullPattern.Skip(moraOffset).Take(moraCount).ToArray();
                    words[wordIndex] = words[wordIndex].WithPhrasePitch(new AccentualPhrasePitch(
                        reading,
                        slice,
                        phraseAccent,
                        moraOffset,
                        bestTotalMorae));
                    moraOffset += moraCount;
                }

                i = memberSlices[^1].WordIndex + 1;
            }
            else
            {
                i++;
            }
        }

        for (var i = 0; i < words.Length; i++)
        {
            if (words[i].PhrasePitch is not null
                || words[i].SpanPitch is not null
                || words[i].SourceTokens.Count <= 1)
            {
                continue;
            }

            var segments = words[i].HasOverriddenReading
                ? ResolveOverriddenIntraSpan(words[i])
                : ResolveUnoverriddenIntraSpan(words[i]);
            if (segments.Count > 0)
                words[i] = words[i].WithPhraseSegments(segments);
        }

        ApplyTrailingClauseCrossSpanAttachments(words);
    }

    private static bool TryResolvePrefixedHost(
        GroupedWord[] words,
        int prefixIndex,
        out IReadOnlyList<string> phraseMorae,
        out int phraseBaseAccent,
        out string phraseCategory,
        out List<(int WordIndex, string Reading, int MoraCount)> memberSlices,
        out int nextIndex)
    {
        phraseMorae = [];
        phraseBaseAccent = 0;
        phraseCategory = string.Empty;
        memberSlices = [];
        nextIndex = prefixIndex + 1;

        if (prefixIndex + 1 >= words.Length)
            return false;

        var prefixWord = words[prefixIndex];
        var hostWord = words[prefixIndex + 1];
        if (!string.Equals(prefixWord.SegmentId, hostWord.SegmentId, StringComparison.Ordinal)
            || prefixWord.HasOverriddenReading
            || prefixWord.SourceTokens.Count != 1
            || prefixWord.SourceTokens[0].PartsOfSpeech.Pos1 != "接頭辞"
            || hostWord.SourceTokens.Count == 0
            || hostWord.SourceTokens[0].PartsOfSpeech.Pos1 == "接頭辞")
        {
            return false;
        }

        var prefixToken = prefixWord.SourceTokens[0];
        var hostFirst = hostWord.SourceTokens[0];
        if (prefixToken.StartOffset + prefixToken.Surface.Length != hostFirst.StartOffset)
            return false;

        var prefixReading = Kana.ToHiragana(prefixWord.Reading);
        if (!JapaneseText.IsHiraganaReading(prefixReading))
            return false;

        var prefixMorae = PitchAccent.SplitMorae(prefixReading);
        if (prefixMorae.Count == 0)
            return false;

        if (!TryResolveHost(hostWord, out var hostReading, out var hostMorae, out var hostAccent, out var hostCategory))
            return false;

        if (MorphologicalPitchRules.ResolveAttachedPrefixPosition(
                prefixToken, prefixMorae, hostMorae, hostAccent) is not int combinedAccent)
        {
            return false;
        }

        var combined = new List<string>(prefixMorae.Count + hostMorae.Count);
        combined.AddRange(prefixMorae);
        combined.AddRange(hostMorae);

        phraseMorae = combined;
        phraseBaseAccent = combinedAccent;
        phraseCategory = hostCategory;
        memberSlices =
        [
            (prefixIndex, prefixReading, prefixMorae.Count),
            (prefixIndex + 1, hostReading, hostMorae.Count),
        ];
        nextIndex = prefixIndex + 2;
        return true;
    }

    private static bool CanAttachSuffixOrFunction(
        GroupedWord previous,
        GroupedWord next,
        bool hasAttachedFunctionWord,
        out string memberReading,
        out int memberMoraCount,
        out bool endsWithFunctionWord)
    {
        memberReading = string.Empty;
        memberMoraCount = 0;
        endsWithFunctionWord = hasAttachedFunctionWord;

        if (!string.Equals(previous.SegmentId, next.SegmentId, StringComparison.Ordinal))
            return false;

        if (previous.SourceTokens.Count == 0 || next.SourceTokens.Count == 0)
            return false;

        var prevLast = previous.SourceTokens[^1];
        var nextFirst = next.SourceTokens[0];
        if (prevLast.StartOffset + prevLast.Surface.Length != nextFirst.StartOffset)
            return false;

        if (next.HasOverriddenReading)
            return false;

        // Enforce monotonic ordering: zero or more 接尾辞 followed by zero or more 助詞/助動詞.
        var sawFunctionWord = hasAttachedFunctionWord;
        foreach (var token in next.SourceTokens)
        {
            if (token.PartsOfSpeech.Pos1 == "接尾辞")
            {
                if (sawFunctionWord)
                    return false;
            }
            else if (token.PartsOfSpeech.Pos1 is "助詞" or "助動詞")
            {
                sawFunctionWord = true;
            }
            else
            {
                return false;
            }
        }

        var reading = Kana.ToHiragana(next.Reading);
        if (!JapaneseText.IsHiraganaReading(reading))
            return false;

        var morae = PitchAccent.SplitMorae(reading);
        if (morae.Count == 0)
            return false;

        memberReading = reading;
        memberMoraCount = morae.Count;
        endsWithFunctionWord = sawFunctionWord;
        return true;
    }

    private static bool TryGetHiraganaMoraCount(string rawReading, out string reading, out int moraCount)
    {
        reading = Kana.ToHiragana(rawReading);
        if (!JapaneseText.IsHiraganaReading(reading))
        {
            moraCount = 0;
            return false;
        }

        moraCount = PitchAccent.SplitMorae(reading).Count;
        return moraCount > 0;
    }
}

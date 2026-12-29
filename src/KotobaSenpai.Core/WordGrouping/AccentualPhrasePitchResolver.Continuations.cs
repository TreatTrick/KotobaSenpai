using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.WordGrouping;

internal static partial class AccentualPhrasePitchResolver
{
    /// <summary>
    /// Applies a resolved multi-word LLM phrase group across <paramref name="words"/>[<paramref name="startIndex"/>..<paramref name="endIndex"/>],
    /// clearing any stale enclosing <see cref="AccentualPhrasePitch"/> slices and extending trailing attachments via the shared loop.
    /// </summary>
    internal static void ApplyResolvedPhraseGroup(
        GroupedWord[] words,
        int startIndex,
        int endIndex,
        IReadOnlyList<string> groupMorae,
        int groupAccent,
        string groupCategory,
        IReadOnlyList<(string Reading, int MoraCount)> groupSlices)
    {
        ClearIntersectingPhraseContours(words, startIndex, endIndex);

        var baseMorae = new List<string>(groupMorae);
        var phraseBaseAccent = groupAccent;
        var phraseCategory = groupCategory;
        var memberSlices = new List<(int WordIndex, string Reading, int MoraCount)>(groupSlices.Count);
        for (var i = 0; i < groupSlices.Count; i++)
            memberSlices.Add((startIndex + i, groupSlices[i].Reading, groupSlices[i].MoraCount));

        int? bestAccent = groupAccent;
        var bestTotalMorae = groupMorae.Count;
        var hasAttachedFunctionWord = groupCategory is "動詞" or "形容詞";

        ExtendPhrase(
            words,
            endIndex + 1,
            baseMorae,
            ref phraseBaseAccent,
            ref phraseCategory,
            memberSlices,
            ref bestAccent,
            ref bestTotalMorae,
            ref hasAttachedFunctionWord);

        if (memberSlices.Count >= 2 && bestAccent is int phraseAccent)
            WritePhraseSlices(words, memberSlices, phraseAccent, bestTotalMorae);
    }

    private static void ClearIntersectingPhraseContours(GroupedWord[] words, int startIndex, int endIndex)
    {
        var clearStart = startIndex;
        while (clearStart > 0 && AreContiguousPhraseSlices(words[clearStart - 1], words[clearStart]))
            clearStart--;

        var clearEnd = endIndex;
        while (clearEnd + 1 < words.Length && AreContiguousPhraseSlices(words[clearEnd], words[clearEnd + 1]))
            clearEnd++;

        for (var i = clearStart; i <= clearEnd; i++)
        {
            if (words[i].PhrasePitch is not null || words[i].PhraseSegments.Count > 0)
                words[i] = words[i].WithPhrasePitch(null).WithPhraseSegments([]);
        }
    }

    internal static bool AreContiguousPhraseSlices(GroupedWord previous, GroupedWord next)
        => previous.PhrasePitch is { } prevPitch
            && next.PhrasePitch is { } nextPitch
            && prevPitch.PhraseAccentPosition == nextPitch.PhraseAccentPosition
            && prevPitch.PhraseMoraCount == nextPitch.PhraseMoraCount
            && prevPitch.PhraseMoraOffset + prevPitch.HighMorae.Count == nextPitch.PhraseMoraOffset;

    private static void ExtendPhrase(
        GroupedWord[] words,
        int startNextIndex,
        List<string> baseMorae,
        ref int phraseBaseAccent,
        ref string phraseCategory,
        List<(int WordIndex, string Reading, int MoraCount)> memberSlices,
        ref int? bestAccent,
        ref int bestTotalMorae,
        ref bool hasAttachedFunctionWord)
    {
        var attachedTokens = new List<Token>();
        int? verbalOriginMoraOffset = null;
        var verbalHostAccent = 0;
        List<string>? verbalBaseMorae = null;
        var verbalBaseAccent = 0;
        string? verbalBaseCategory = null;
        var j = startNextIndex;
        while (j < words.Length)
        {
            if (words[j].PhrasePitch is not null)
                break;

            if (CanAttachSuffixOrFunction(
                    words[j - 1], words[j], hasAttachedFunctionWord,
                    out var memberReading, out var memberMoraCount, out var endsWithFunctionWord))
            {
                var candidateTokens = new List<Token>(attachedTokens.Count + words[j].SourceTokens.Count);
                candidateTokens.AddRange(attachedTokens);
                candidateTokens.AddRange(words[j].SourceTokens);

                int? resolvedAccent;
                if (verbalOriginMoraOffset is int vOffset && verbalBaseMorae is not null && verbalBaseCategory is not null)
                {
                    // Evaluate trailing auxiliaries (e.g. ます after split い) against the attached verbal tail,
                    // keeping any accented host contour intact.
                    resolvedAccent = MorphologicalPitchRules.ResolveAttachedAffixAndFunctionPosition(
                        verbalBaseMorae, verbalBaseAccent, verbalBaseCategory, candidateTokens) is int vResolved
                        && vResolved >= 0
                        && vOffset + vResolved <= bestTotalMorae + memberMoraCount
                        ? (verbalHostAccent > 0 ? verbalHostAccent : (vResolved == 0 ? 0 : vOffset + vResolved))
                        : null;
                }
                else
                {
                    resolvedAccent = MorphologicalPitchRules.ResolveAttachedAffixAndFunctionPosition(
                        baseMorae, phraseBaseAccent, phraseCategory, candidateTokens);
                }

                if (resolvedAccent is int accent
                    && accent >= 0
                    && accent <= bestTotalMorae + memberMoraCount)
                {
                    attachedTokens = candidateTokens;
                    bestAccent = accent;
                    bestTotalMorae += memberMoraCount;
                    memberSlices.Add((j, memberReading, memberMoraCount));
                    hasAttachedFunctionWord = endsWithFunctionWord;
                    j++;
                    continue;
                }
            }

            if (TryResolveAttachedVerbalSpan(
                    words[j - 1], words[j], hasAttachedFunctionWord, phraseCategory, attachedTokens,
                    out var verbalReading, out var verbalMorae, out var verbalAccent, out var verbalCategory)
                && TryFoldPendingAttachedTokens(baseMorae, ref phraseBaseAccent, attachedTokens, bestAccent))
            {
                var n1 = baseMorae.Count;
                var m1 = phraseBaseAccent;
                var combinedAccent = m1 > 0 ? m1 : (verbalAccent == 0 ? 0 : n1 + verbalAccent);
                verbalOriginMoraOffset = n1;
                verbalHostAccent = m1;
                verbalBaseMorae = new List<string>(verbalMorae);
                verbalBaseAccent = verbalAccent;
                verbalBaseCategory = verbalCategory;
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
    }

    private static void WritePhraseSlices(
        GroupedWord[] words,
        List<(int WordIndex, string Reading, int MoraCount)> memberSlices,
        int phraseAccent,
        int totalMorae)
    {
        var fullPattern = PitchAccent.BuildPattern(phraseAccent, totalMorae);
        var moraOffset = 0;
        foreach (var (wordIndex, reading, moraCount) in memberSlices)
        {
            var slice = fullPattern.Skip(moraOffset).Take(moraCount).ToArray();
            words[wordIndex] = words[wordIndex].WithPhrasePitch(new AccentualPhrasePitch(
                reading,
                slice,
                phraseAccent,
                moraOffset,
                totalMorae));
            moraOffset += moraCount;
        }
    }

    private static bool TryResolveHost(
        GroupedWord word,
        out string hostReading,
        out IReadOnlyList<string> hostMorae,
        out int hostAccent,
        out string hostCategory)
    {
        hostReading = string.Empty;
        hostMorae = [];
        hostAccent = 0;
        hostCategory = string.Empty;

        if (word.SourceTokens.Count == 0
            || word.SourceTokens.All(token => token.PartsOfSpeech.Pos1 is "助詞" or "助動詞" or "接頭辞" or "接尾辞" or "補助記号" or "記号"))
        {
            return false;
        }

        if (!TryResolveWordPitch(
                word,
                includeMorphologicalRule: false,
                requireUnoverriddenTokenPitch: true,
                out var candidateReading,
                out var morae,
                out var candidateAccent))
        {
            return false;
        }

        var category = MorphologicalPitchRules.MapHostCategory(word.SourceTokens);
        if (category is null)
            return false;

        hostReading = candidateReading;
        hostMorae = morae;
        hostAccent = candidateAccent;
        hostCategory = category;
        return true;
    }

    private static bool TryResolveAttachedVerbalSpan(
        GroupedWord previous,
        GroupedWord next,
        bool hasAttachedFunctionWord,
        string phraseCategory,
        IReadOnlyList<Token> attachedTokens,
        out string verbalReading,
        out IReadOnlyList<string> verbalMorae,
        out int verbalAccent,
        out string verbalCategory)
    {
        verbalReading = string.Empty;
        verbalMorae = [];
        verbalAccent = 0;
        verbalCategory = string.Empty;

        if (!string.Equals(previous.SegmentId, next.SegmentId, StringComparison.Ordinal)
            || previous.SourceTokens.Count == 0
            || next.SourceTokens.Count == 0
            || next.HasOverriddenReading)
        {
            return false;
        }

        var prevLast = previous.SourceTokens[^1];
        var nextFirst = next.SourceTokens[0];
        if (prevLast.StartOffset + prevLast.Surface.Length != nextFirst.StartOffset)
            return false;

        for (var i = 1; i < next.SourceTokens.Count; i++)
        {
            if (next.SourceTokens[i].PartsOfSpeech.Pos1 is not ("助詞" or "助動詞"))
                return false;
        }

        var isSuruContinuation = !hasAttachedFunctionWord
            && prevLast.PartsOfSpeech.Pos1 == "名詞"
            && prevLast.PartsOfSpeech.Pos3 is "サ変可能" or "サ変形状詞可能"
            && nextFirst.PartsOfSpeech.Pos1 == "動詞"
            && nextFirst.PartsOfSpeech.Pos2 == "非自立可能"
            && nextFirst.ConjugationType == "サ行変格"
            && nextFirst.Lemma == "為る";

        var isIruContinuation = !isSuruContinuation
            && prevLast.PartsOfSpeech.Pos1 == "助詞"
            && prevLast.PartsOfSpeech.Pos2 == "接続助詞"
            && prevLast.Surface is "て" or "で"
            && ResolveEffectiveCategory(phraseCategory, attachedTokens) is "動詞" or "形容詞"
            && nextFirst.PartsOfSpeech.Pos1 == "動詞"
            && nextFirst.PartsOfSpeech.Pos2 == "非自立可能"
            && nextFirst.Lemma == "居る";

        if (!isSuruContinuation && !isIruContinuation)
            return false;

        if (!TryResolveWordPitch(
                next,
                includeMorphologicalRule: true,
                requireUnoverriddenTokenPitch: false,
                out verbalReading,
                out verbalMorae,
                out verbalAccent))
        {
            return false;
        }

        verbalCategory = MorphologicalPitchRules.MapHostCategory(next.SourceTokens) ?? "動詞";
        return true;
    }

    private static string ResolveEffectiveCategory(string baseCategory, IReadOnlyList<Token> attachedTokens)
    {
        var category = baseCategory;
        foreach (var token in attachedTokens)
        {
            if (token.PartsOfSpeech.Pos1 == "助動詞")
            {
                if (token.ConjugationType is "助動詞-ナイ" or "助動詞-タイ")
                    category = "形容詞";
                else if (token.ConjugationType is "助動詞-レル" or "助動詞-マス")
                    category = "動詞";
            }
        }
        return category;
    }

    private static bool TryResolveWordPitch(
        GroupedWord word,
        bool includeMorphologicalRule,
        bool requireUnoverriddenTokenPitch,
        out string reading,
        out IReadOnlyList<string> morae,
        out int accent)
    {
        reading = string.Empty;
        morae = [];
        accent = 0;

        string candidateReading;
        int candidateAccent;
        if (word.SpanPitch is { Positions.Count: > 0 } spanPitch)
        {
            candidateReading = Kana.ToHiragana(spanPitch.Reading);
            candidateAccent = spanPitch.Positions[0];
        }
        else if (includeMorphologicalRule && MorphologicalPitchRules.ResolvePosition(word.SourceTokens) is int morphAccent)
        {
            candidateReading = Kana.ToHiragana(word.Reading);
            candidateAccent = morphAccent;
        }
        else if ((!requireUnoverriddenTokenPitch || !word.HasOverriddenReading)
            && word.SourceTokens.Count == 1
            && (MorphologicalPitchRules.ResolvePosition(word.SourceTokens) ?? word.Token.PitchAccentPosition) is int tokenAccent)
        {
            candidateReading = Kana.ToHiragana(word.Reading);
            candidateAccent = tokenAccent;
        }
        else if (word.SourceTokens.Count == 1 && word.WordPitch is { Positions.Count: > 0 } wordPitch)
        {
            candidateReading = Kana.ToHiragana(wordPitch.Reading);
            candidateAccent = wordPitch.Positions[0];
        }
        else
        {
            return false;
        }

        if (!JapaneseText.IsHiraganaReading(candidateReading))
            return false;

        var candidateMorae = PitchAccent.SplitMorae(candidateReading);
        if (candidateMorae.Count == 0 || candidateAccent < 0 || candidateAccent > candidateMorae.Count)
            return false;

        reading = candidateReading;
        morae = candidateMorae;
        accent = candidateAccent;
        return true;
    }

    private static bool TryFoldPendingAttachedTokens(
        List<string> baseMorae,
        ref int phraseBaseAccent,
        List<Token> attachedTokens,
        int? bestAccent)
    {
        if (attachedTokens.Count == 0)
            return true;

        var pending = new List<string>();
        foreach (var token in attachedTokens)
        {
            var reading = Kana.ToHiragana(token.Reading);
            if (!JapaneseText.IsHiraganaReading(reading))
                return false;
            var morae = PitchAccent.SplitMorae(reading);
            if (morae.Count == 0)
                return false;
            pending.AddRange(morae);
        }

        baseMorae.AddRange(pending);
        if (bestAccent is int resolved)
            phraseBaseAccent = resolved;
        attachedTokens.Clear();
        return true;
    }
}

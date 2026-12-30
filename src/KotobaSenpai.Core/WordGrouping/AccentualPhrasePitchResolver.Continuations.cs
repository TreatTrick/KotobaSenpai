using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.WordGrouping;

internal static partial class AccentualPhrasePitchResolver
{
    /// <summary>
    /// Applies a resolved multi-word LLM phrase group across <paramref name="words"/>[<paramref name="startIndex"/>..<paramref name="endIndex"/>],
    /// clearing any stale enclosing <see cref="AccentualPhrasePitch"/> or <see cref="AccentualPhraseSegment"/> contours,
    /// extending trailing attachments over the unified atom stream, and re-resolving any cleared neighboring words.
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
        var (clearStart, clearEnd) = ClearIntersectingPhraseContours(words, startIndex, endIndex);

        // Expand trailing words up to the first word that still carries a contour from a separate phrase.
        var trailingEndExclusive = endIndex + 1;
        while (trailingEndExclusive < words.Length
            && words[trailingEndExclusive].PhrasePitch is null
            && words[trailingEndExclusive].PhraseSegments.Count == 0)
        {
            trailingEndExclusive++;
        }

        var (trailingAtoms, trailingRanges) = ExpandWords(words, endIndex + 1, trailingEndExclusive);
        var syntheticReading = string.Concat(groupSlices.Select(s => s.Reading));
        var groupAtom = new ProsodicAtom(
            startIndex,
            words[endIndex].SegmentId,
            string.Empty,
            0,
            syntheticReading,
            words[endIndex].SourceTokens,
            groupAccent,
            CanStartHost: true,
            CanAttachAsDependent: false,
            IsOverriddenWord: false,
            IsOverriddenUnit: false);

        var combinedAtoms = new List<ProsodicAtom>(1 + trailingAtoms.Count) { groupAtom };
        combinedAtoms.AddRange(trailingAtoms);

        var baseMorae = new List<string>(groupMorae);
        var phraseBaseAccent = groupAccent;
        var phraseCategory = groupCategory;
        var memberSlices = new List<(int AtomIndex, string Reading, int MoraCount)>
        {
            (0, syntheticReading, groupMorae.Count),
        };
        int? bestAccent = groupAccent;
        var bestTotalMorae = groupMorae.Count;
        var hasAttachedFunctionWord = groupCategory is "動詞" or "形容詞";

        ExtendPhraseAtoms(
            words,
            combinedAtoms,
            1,
            combinedAtoms.Count,
            baseMorae,
            ref phraseBaseAccent,
            ref phraseCategory,
            memberSlices,
            ref bestAccent,
            ref bestTotalMorae,
            ref hasAttachedFunctionWord);

        var trailingAssignments = new AtomPhraseAssignment?[trailingAtoms.Count];
        var nextPhraseId = 1;
        var absorbedTrailingCount = 0;

        if (bestAccent is int phraseAccent && (groupSlices.Count >= 2 || memberSlices.Count >= 2))
        {
            var fullPattern = PitchAccent.BuildPattern(phraseAccent, bestTotalMorae);
            var moraOffset = 0;
            foreach (var (wordOffset, (reading, moraCount)) in groupSlices.Select((slice, idx) => (idx, slice)))
            {
                var slice = fullPattern.Skip(moraOffset).Take(moraCount).ToArray();
                words[startIndex + wordOffset] = words[startIndex + wordOffset].WithPhrasePitch(
                    new AccentualPhrasePitch(reading, slice, phraseAccent, moraOffset, bestTotalMorae));
                moraOffset += moraCount;
            }

            if (memberSlices.Count >= 2)
            {
                var phraseId = nextPhraseId++;
                for (var s = 1; s < memberSlices.Count; s++)
                {
                    var (combinedIdx, reading, moraCount) = memberSlices[s];
                    var trailingIdx = combinedIdx - 1;
                    var slice = fullPattern.Skip(moraOffset).Take(moraCount).ToArray();
                    trailingAssignments[trailingIdx] = new AtomPhraseAssignment(
                        phraseId,
                        SpansMultipleWords: true,
                        reading,
                        slice,
                        phraseAccent,
                        moraOffset,
                        bestTotalMorae);
                    moraOffset += moraCount;
                    absorbedTrailingCount = Math.Max(absorbedTrailingCount, trailingIdx + 1);
                }
            }
        }

        // Re-resolve any unabsorbed trailing atoms that belonged to the cleared contour window (e.g. しか + ない or を + して + いる).
        if (clearEnd > endIndex && absorbedTrailingCount < trailingAtoms.Count)
        {
            var clearEndLocal = Math.Min(clearEnd, trailingEndExclusive - 1) - (endIndex + 1);
            var clearTrailingAtomEnd = trailingRanges[clearEndLocal].Start + trailingRanges[clearEndLocal].Count;
            if (absorbedTrailingCount < clearTrailingAtomEnd)
            {
                ResolveAtomPhrases(words, trailingAtoms, absorbedTrailingCount, clearTrailingAtomEnd, trailingAssignments, ref nextPhraseId);
            }
        }

        if (trailingAtoms.Count > 0)
            ProjectWords(words, endIndex + 1, trailingAtoms, trailingRanges, trailingAssignments);

        // Re-resolve any cleared words strictly to the left of the group so multi-token words recover their intra-span segments.
        if (clearStart < startIndex)
        {
            var (leftAtoms, leftRanges) = ExpandWords(words, clearStart, startIndex);
            var leftAssignments = new AtomPhraseAssignment?[leftAtoms.Count];
            ResolveAtomPhrases(words, leftAtoms, 0, leftAtoms.Count, leftAssignments, ref nextPhraseId);
            ProjectWords(words, clearStart, leftAtoms, leftRanges, leftAssignments);
        }
    }

    private static (int ClearStart, int ClearEnd) ClearIntersectingPhraseContours(
        GroupedWord[] words,
        int startIndex,
        int endIndex)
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

        return (clearStart, clearEnd);
    }

    internal static AccentualPhrasePitch? GetLeadingPhrasePitch(GroupedWord word)
        => word.PhrasePitch ?? (word.PhraseSegments.Count > 0 ? word.PhraseSegments[0].Pitch : null);

    internal static AccentualPhrasePitch? GetTrailingPhrasePitch(GroupedWord word)
        => word.PhrasePitch ?? (word.PhraseSegments.Count > 0 ? word.PhraseSegments[^1].Pitch : null);

    internal static bool AreContiguousPhraseSlices(GroupedWord previous, GroupedWord next)
        => GetTrailingPhrasePitch(previous) is { } prevPitch
            && GetLeadingPhrasePitch(next) is { } nextPitch
            && prevPitch.PhraseAccentPosition == nextPitch.PhraseAccentPosition
            && prevPitch.PhraseMoraCount == nextPitch.PhraseMoraCount
            && prevPitch.PhraseMoraOffset + prevPitch.HighMorae.Count == nextPitch.PhraseMoraOffset;

    private static void ExtendPhraseAtoms(
        GroupedWord[] words,
        IReadOnlyList<ProsodicAtom> atoms,
        int startNextIndex,
        int endExclusive,
        List<string> baseMorae,
        ref int phraseBaseAccent,
        ref string phraseCategory,
        List<(int AtomIndex, string Reading, int MoraCount)> memberSlices,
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

        while (j < endExclusive)
        {
            if (CanAttachSuffixOrFunctionAtom(
                    atoms[j - 1], atoms[j], hasAttachedFunctionWord,
                    out var memberReading, out var memberMoraCount, out var endsWithFunctionWord))
            {
                var candidateTokens = new List<Token>(attachedTokens.Count + atoms[j].Tokens.Count);
                candidateTokens.AddRange(attachedTokens);
                candidateTokens.AddRange(atoms[j].Tokens);

                int? resolvedAccent;
                if (verbalOriginMoraOffset is int vOffset && verbalBaseMorae is not null && verbalBaseCategory is not null)
                {
                    // Evaluate trailing auxiliaries (e.g. ます after split い, つつ after し/れ) against the attached verbal tail,
                    // keeping any accented host contour intact (verbalHostAccent > 0 takes priority over F4).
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

            if (TryResolveAttachedVerbalAtom(
                    words, atoms[j - 1], atoms[j], hasAttachedFunctionWord, phraseCategory, attachedTokens,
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

    private static void WriteAtomAssignments(
        IReadOnlyList<ProsodicAtom> atoms,
        AtomPhraseAssignment?[] assignments,
        List<(int AtomIndex, string Reading, int MoraCount)> memberSlices,
        int phraseAccent,
        int totalMorae,
        int phraseId)
    {
        var firstWordIndex = atoms[memberSlices[0].AtomIndex].WordIndex;
        var spansMultipleWords = false;
        for (var i = 1; i < memberSlices.Count; i++)
        {
            if (atoms[memberSlices[i].AtomIndex].WordIndex != firstWordIndex)
            {
                spansMultipleWords = true;
                break;
            }
        }

        var fullPattern = PitchAccent.BuildPattern(phraseAccent, totalMorae);
        var moraOffset = 0;
        foreach (var (atomIndex, reading, moraCount) in memberSlices)
        {
            var slice = fullPattern.Skip(moraOffset).Take(moraCount).ToArray();
            assignments[atomIndex] = new AtomPhraseAssignment(
                phraseId,
                spansMultipleWords,
                reading,
                slice,
                phraseAccent,
                moraOffset,
                totalMorae);
            moraOffset += moraCount;
        }
    }

    private static bool TryResolveHostAtom(
        GroupedWord[] words,
        ProsodicAtom atom,
        out string hostReading,
        out IReadOnlyList<string> hostMorae,
        out int hostAccent,
        out string hostCategory)
    {
        hostReading = string.Empty;
        hostMorae = [];
        hostAccent = 0;
        hostCategory = string.Empty;

        if (!atom.CanStartHost || atom.Tokens.Count == 0 || AllBoundOrSymbol(atom.Tokens))
            return false;

        if (!TryResolveAtomPitch(
                words,
                atom,
                includeMorphologicalRule: false,
                out var candidateReading,
                out var morae,
                out var candidateAccent))
        {
            return false;
        }

        var category = MorphologicalPitchRules.MapHostCategory(atom.Tokens);
        if (category is null)
            return false;

        hostReading = candidateReading;
        hostMorae = morae;
        hostAccent = candidateAccent;
        hostCategory = category;
        return true;
    }

    private static bool TryResolveAttachedVerbalAtom(
        GroupedWord[] words,
        ProsodicAtom previous,
        ProsodicAtom next,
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

        if (!AreContiguousAtoms(previous, next) || next.IsOverriddenWord)
            return false;

        var prevLast = previous.Tokens[^1];
        var nextFirst = next.Tokens[0];

        for (var i = 1; i < next.Tokens.Count; i++)
        {
            if (next.Tokens[i].PartsOfSpeech.Pos1 is not ("助詞" or "助動詞"))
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

        if (!TryResolveAtomPitch(
                words,
                next,
                includeMorphologicalRule: true,
                out verbalReading,
                out verbalMorae,
                out verbalAccent))
        {
            return false;
        }

        verbalCategory = MorphologicalPitchRules.MapHostCategory(next.Tokens) ?? "動詞";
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

    private static bool TryResolveAtomPitch(
        GroupedWord[] words,
        ProsodicAtom atom,
        bool includeMorphologicalRule,
        out string reading,
        out IReadOnlyList<string> morae,
        out int accent)
    {
        reading = string.Empty;
        morae = [];
        accent = 0;

        string candidateReading;
        int candidateAccent;
        if (atom.ExplicitAccent is int explicitAccent)
        {
            candidateReading = atom.Reading;
            candidateAccent = explicitAccent;
        }
        else if (includeMorphologicalRule && MorphologicalPitchRules.ResolvePosition(atom.Tokens) is int morphAccent)
        {
            candidateReading = atom.Reading;
            candidateAccent = morphAccent;
        }
        else if (!atom.IsOverriddenWord
            && atom.Tokens.Count == 1
            && (MorphologicalPitchRules.ResolvePosition(atom.Tokens) ?? atom.Tokens[0].PitchAccentPosition) is int tokenAccent)
        {
            candidateReading = atom.Reading;
            candidateAccent = tokenAccent;
        }
        else if (atom.Tokens.Count == 1
            && words[atom.WordIndex].WordPitch is { Positions.Count: > 0 } wordPitch)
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

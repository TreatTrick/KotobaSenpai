using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.WordGrouping;

/// <summary>
/// Projects connected Accentual Phrase (文節 / アクセント句) pitch slices over a unified Prosodic Atom Stream
/// without altering JMdict span boundaries or hover lexical pitch.
/// </summary>
internal static partial class AccentualPhrasePitchResolver
{
    private readonly record struct ProsodicAtom(
        int WordIndex,
        string? SegmentId,
        string Surface,
        int SurfaceOffset,
        string Reading,
        IReadOnlyList<Token> Tokens,
        int? ExplicitAccent,
        bool CanStartHost,
        bool CanAttachAsDependent,
        bool IsOverriddenWord,
        bool IsOverriddenUnit);

    private readonly record struct AtomPhraseAssignment(
        int PhraseId,
        bool SpansMultipleWords,
        string Reading,
        IReadOnlyList<bool> HighMorae,
        int PhraseAccentPosition,
        int PhraseMoraOffset,
        int PhraseMoraCount);

    public static void ApplyTo(GroupedWord[] words)
    {
        ArgumentNullException.ThrowIfNull(words);
        for (var i = 0; i < words.Length; i++)
        {
            if (words[i].PhrasePitch is not null || words[i].PhraseSegments.Count > 0)
                words[i] = words[i].WithPhrasePitch(null).WithPhraseSegments([]);
        }

        if (words.Length == 0)
            return;

        var (atoms, wordAtomRanges) = ExpandWords(words, 0, words.Length);
        var assignments = new AtomPhraseAssignment?[atoms.Count];
        var nextPhraseId = 1;
        ResolveAtomPhrases(words, atoms, 0, atoms.Count, assignments, ref nextPhraseId);
        ProjectWords(words, 0, atoms, wordAtomRanges, assignments);
    }

    private static (List<ProsodicAtom> Atoms, (int Start, int Count)[] WordAtomRanges) ExpandWords(
        GroupedWord[] words,
        int wordStart,
        int wordEndExclusive)
    {
        var count = Math.Max(0, wordEndExclusive - wordStart);
        var atoms = new List<ProsodicAtom>(count);
        var ranges = new (int Start, int Count)[count];

        for (var w = wordStart; w < wordEndExclusive; w++)
        {
            var word = words[w];
            var atomStart = atoms.Count;

            if (word.SpanPitch is { Positions.Count: > 0 } spanPitch)
            {
                atoms.Add(new ProsodicAtom(
                    w,
                    word.SegmentId,
                    word.Surface,
                    0,
                    Kana.ToHiragana(spanPitch.Reading),
                    word.SourceTokens,
                    spanPitch.Positions[0],
                    CanStartHost: true,
                    CanAttachAsDependent: !word.HasOverriddenReading,
                    IsOverriddenWord: word.HasOverriddenReading,
                    IsOverriddenUnit: false));
            }
            else if (word.SourceTokens.Count <= 1)
            {
                if (word.HasOverriddenReading)
                {
                    if (word.SourceTokens.Count == 1 && word.WordPitch is { Positions.Count: > 0 } wordPitch)
                    {
                        atoms.Add(new ProsodicAtom(
                            w,
                            word.SegmentId,
                            word.Surface,
                            0,
                            Kana.ToHiragana(wordPitch.Reading),
                            word.SourceTokens,
                            wordPitch.Positions[0],
                            CanStartHost: true,
                            CanAttachAsDependent: false,
                            IsOverriddenWord: true,
                            IsOverriddenUnit: false));
                    }
                    else
                    {
                        atoms.Add(new ProsodicAtom(
                            w,
                            word.SegmentId,
                            word.Surface,
                            0,
                            Kana.ToHiragana(word.Reading),
                            word.SourceTokens,
                            null,
                            CanStartHost: false,
                            CanAttachAsDependent: false,
                            IsOverriddenWord: true,
                            IsOverriddenUnit: false));
                    }
                }
                else
                {
                    atoms.Add(new ProsodicAtom(
                        w,
                        word.SegmentId,
                        word.Surface,
                        0,
                        Kana.ToHiragana(word.Reading),
                        word.SourceTokens,
                        null,
                        CanStartHost: true,
                        CanAttachAsDependent: true,
                        IsOverriddenWord: false,
                        IsOverriddenUnit: false));
                }
            }
            else if (word.HasOverriddenReading)
            {
                if (word.CorrectedPitchAccents.Count >= 2
                    && TryAlignCorrectedUnits(word.SourceTokens, word.CorrectedPitchAccents, out var units))
                {
                    foreach (var unit in units)
                    {
                        var reading = Kana.ToHiragana(unit.Summary.Reading);
                        var sourceReading = Kana.ToHiragana(string.Concat(unit.Tokens.Select(t => t.Reading)));
                        atoms.Add(new ProsodicAtom(
                            w,
                            word.SegmentId,
                            unit.Summary.Surface,
                            unit.Summary.SurfaceOffset,
                            reading,
                            unit.Tokens,
                            unit.Summary.AccentPosition,
                            CanStartHost: unit.Summary.AccentPosition is not null && !AllBoundOrSymbol(unit.Tokens),
                            CanAttachAsDependent: unit.Tokens.All(t => t.PartsOfSpeech.Pos1 is "助詞" or "助動詞")
                                && string.Equals(reading, sourceReading, StringComparison.Ordinal),
                            IsOverriddenWord: true,
                            IsOverriddenUnit: true));
                    }
                }
                else
                {
                    atoms.Add(new ProsodicAtom(
                        w,
                        word.SegmentId,
                        word.Surface,
                        0,
                        Kana.ToHiragana(word.Reading),
                        word.SourceTokens,
                        null,
                        CanStartHost: false,
                        CanAttachAsDependent: false,
                        IsOverriddenWord: true,
                        IsOverriddenUnit: false));
                }
            }
            else
            {
                var surfaceOffset = 0;
                foreach (var token in word.SourceTokens)
                {
                    atoms.Add(new ProsodicAtom(
                        w,
                        word.SegmentId,
                        token.Surface,
                        surfaceOffset,
                        Kana.ToHiragana(token.Reading),
                        [token],
                        null,
                        CanStartHost: true,
                        CanAttachAsDependent: true,
                        IsOverriddenWord: false,
                        IsOverriddenUnit: false));
                    surfaceOffset += token.Surface.Length;
                }
            }

            ranges[w - wordStart] = (atomStart, atoms.Count - atomStart);
        }

        return (atoms, ranges);
    }

    private static void ResolveAtomPhrases(
        GroupedWord[] words,
        IReadOnlyList<ProsodicAtom> atoms,
        int startIndex,
        int endExclusive,
        AtomPhraseAssignment?[] assignments,
        ref int nextPhraseId)
    {
        for (var i = startIndex; i < endExclusive;)
        {
            IReadOnlyList<string> phraseMorae;
            int phraseBaseAccent;
            string phraseCategory;
            List<(int AtomIndex, string Reading, int MoraCount)> memberSlices;
            int? bestAccent;
            int bestTotalMorae;
            int nextIndex;

            if (TryResolvePrefixedHostAtom(
                    words, atoms, i, endExclusive,
                    out phraseMorae, out phraseBaseAccent, out phraseCategory, out memberSlices, out nextIndex))
            {
                bestAccent = phraseBaseAccent;
                bestTotalMorae = phraseMorae.Count;
            }
            else if (TryResolveHostAtom(
                    words, atoms[i],
                    out var hostReading, out var hostMorae, out var hostAccent, out var hostCategory))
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
            var hasAttachedFunctionWord = false;
            ExtendPhraseAtoms(
                words,
                atoms,
                nextIndex,
                endExclusive,
                baseMorae,
                ref phraseBaseAccent,
                ref phraseCategory,
                memberSlices,
                ref bestAccent,
                ref bestTotalMorae,
                ref hasAttachedFunctionWord);

            if (memberSlices.Count >= 2 && bestAccent is int phraseAccent)
            {
                WriteAtomAssignments(atoms, assignments, memberSlices, phraseAccent, bestTotalMorae, nextPhraseId++);
                i = memberSlices[^1].AtomIndex + 1;
            }
            else
            {
                i++;
            }
        }
    }

    private static void ProjectWords(
        GroupedWord[] words,
        int wordStart,
        IReadOnlyList<ProsodicAtom> atoms,
        (int Start, int Count)[] wordAtomRanges,
        AtomPhraseAssignment?[] assignments)
    {
        for (var offset = 0; offset < wordAtomRanges.Length; offset++)
        {
            var wordIndex = wordStart + offset;
            var (atomStart, atomCount) = wordAtomRanges[offset];
            if (atomCount == 0)
                continue;

            var anyAssigned = false;
            var firstAssignment = assignments[atomStart];
            var allSameCrossWordPhrase = firstAssignment is { SpansMultipleWords: true };
            var firstPhraseId = firstAssignment?.PhraseId ?? 0;

            for (var k = atomStart; k < atomStart + atomCount; k++)
            {
                if (assignments[k] is { } assignment)
                {
                    anyAssigned = true;
                    if (!allSameCrossWordPhrase || assignment.PhraseId != firstPhraseId)
                        allSameCrossWordPhrase = false;
                }
                else
                {
                    allSameCrossWordPhrase = false;
                }
            }

            if (!anyAssigned)
                continue;

            if (allSameCrossWordPhrase && firstAssignment is { } first)
            {
                if (atomCount == 1)
                {
                    words[wordIndex] = words[wordIndex].WithPhrasePitch(new AccentualPhrasePitch(
                        first.Reading,
                        first.HighMorae,
                        first.PhraseAccentPosition,
                        first.PhraseMoraOffset,
                        first.PhraseMoraCount));
                }
                else
                {
                    var totalMorae = 0;
                    for (var k = atomStart; k < atomStart + atomCount; k++)
                        totalMorae += assignments[k]!.Value.HighMorae.Count;

                    var combinedHigh = new bool[totalMorae];
                    var readings = new string[atomCount];
                    var cursor = 0;
                    for (var k = 0; k < atomCount; k++)
                    {
                        var part = assignments[atomStart + k]!.Value;
                        readings[k] = part.Reading;
                        for (var m = 0; m < part.HighMorae.Count; m++)
                            combinedHigh[cursor++] = part.HighMorae[m];
                    }

                    words[wordIndex] = words[wordIndex].WithPhrasePitch(new AccentualPhrasePitch(
                        string.Concat(readings),
                        combinedHigh,
                        first.PhraseAccentPosition,
                        first.PhraseMoraOffset,
                        first.PhraseMoraCount));
                }
            }
            else
            {
                var segments = new AccentualPhraseSegment[atomCount];
                for (var k = 0; k < atomCount; k++)
                {
                    var atomIndex = atomStart + k;
                    var atom = atoms[atomIndex];
                    if (assignments[atomIndex] is { } assigned)
                    {
                        segments[k] = new AccentualPhraseSegment(
                            atom.Surface,
                            atom.SurfaceOffset,
                            assigned.Reading,
                            new AccentualPhrasePitch(
                                assigned.Reading,
                                assigned.HighMorae,
                                assigned.PhraseAccentPosition,
                                assigned.PhraseMoraOffset,
                                assigned.PhraseMoraCount));
                    }
                    else
                    {
                        var standaloneAccent = atom.IsOverriddenUnit
                            ? atom.ExplicitAccent
                            : (atom.ExplicitAccent
                                ?? MorphologicalPitchRules.ResolvePosition(atom.Tokens)
                                ?? (atom.Tokens.Count == 1 ? atom.Tokens[0].PitchAccentPosition : null));
                        segments[k] = BuildStandaloneSegment(atom.Surface, atom.SurfaceOffset, atom.Reading, standaloneAccent);
                    }
                }

                words[wordIndex] = words[wordIndex].WithPhraseSegments(segments);
            }
        }
    }

    private static bool TryResolvePrefixedHostAtom(
        GroupedWord[] words,
        IReadOnlyList<ProsodicAtom> atoms,
        int prefixIndex,
        int endExclusive,
        out IReadOnlyList<string> phraseMorae,
        out int phraseBaseAccent,
        out string phraseCategory,
        out List<(int AtomIndex, string Reading, int MoraCount)> memberSlices,
        out int nextIndex)
    {
        phraseMorae = [];
        phraseBaseAccent = 0;
        phraseCategory = string.Empty;
        memberSlices = [];
        nextIndex = prefixIndex + 1;

        if (prefixIndex + 1 >= endExclusive)
            return false;

        var prefixAtom = atoms[prefixIndex];
        var hostAtom = atoms[prefixIndex + 1];
        if (!AreContiguousAtoms(prefixAtom, hostAtom)
            || prefixAtom.IsOverriddenWord
            || hostAtom.IsOverriddenUnit
            || prefixAtom.Tokens.Count != 1
            || prefixAtom.Tokens[0].PartsOfSpeech.Pos1 != "接頭辞"
            || hostAtom.Tokens.Count == 0
            || hostAtom.Tokens[0].PartsOfSpeech.Pos1 == "接頭辞")
        {
            return false;
        }

        if (!TryGetHiraganaMoraCount(prefixAtom.Reading, out var prefixReading, out _))
            return false;

        var prefixMorae = PitchAccent.SplitMorae(prefixReading);
        if (prefixMorae.Count == 0)
            return false;

        if (!TryResolveHostAtom(words, hostAtom, out var hostReading, out var hostMorae, out var hostAccent, out var hostCategory))
            return false;

        if (MorphologicalPitchRules.ResolveAttachedPrefixPosition(
                prefixAtom.Tokens[0], prefixMorae, hostMorae, hostAccent) is not int combinedAccent)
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

    private static bool AreContiguousAtoms(ProsodicAtom previous, ProsodicAtom next)
        => string.Equals(previous.SegmentId, next.SegmentId, StringComparison.Ordinal)
            && previous.Tokens.Count > 0
            && next.Tokens.Count > 0
            && previous.Tokens[^1].StartOffset + previous.Tokens[^1].Surface.Length == next.Tokens[0].StartOffset;

    private static bool AllBoundOrSymbol(IReadOnlyList<Token> tokens)
        => tokens.All(token => token.PartsOfSpeech.Pos1 is "助詞" or "助動詞" or "接頭辞" or "接尾辞" or "補助記号" or "記号");

    private static bool CanAttachSuffixOrFunctionAtom(
        ProsodicAtom previous,
        ProsodicAtom next,
        bool hasAttachedFunctionWord,
        out string memberReading,
        out int memberMoraCount,
        out bool endsWithFunctionWord)
    {
        memberReading = string.Empty;
        memberMoraCount = 0;
        endsWithFunctionWord = hasAttachedFunctionWord;

        if (!AreContiguousAtoms(previous, next) || !next.CanAttachAsDependent)
            return false;

        // Corrected units from an overridden span may only attach inside their own span.
        if (next.IsOverriddenUnit && next.WordIndex != previous.WordIndex)
            return false;

        // Enforce monotonic ordering: zero or more 接尾辞 (suffixes) followed by zero or more 助詞/助動詞 (particles/auxiliaries).
        var sawFunctionWord = hasAttachedFunctionWord;
        foreach (var token in next.Tokens)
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

        if (!TryGetHiraganaMoraCount(next.Reading, out var reading, out var moraCount))
            return false;

        memberReading = reading;
        memberMoraCount = moraCount;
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

using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.WordGrouping;

/// <summary>
/// Projects connected Accentual Phrase (文节 / アクセント句) pitch slices onto contiguous
/// <c>host content word + function word(s)</c> spans without altering span boundaries or hover lexical pitch.
/// </summary>
internal static class AccentualPhrasePitchResolver
{
    public static void ApplyTo(GroupedWord[] words)
    {
        ArgumentNullException.ThrowIfNull(words);
        for (var i = 0; i < words.Length; i++)
        {
            if (words[i].PhrasePitch is not null)
                words[i] = words[i].WithPhrasePitch(null);
        }

        for (var i = 0; i < words.Length;)
        {
            if (!TryResolveHost(words[i], out var hostReading, out var hostMorae, out var hostAccent, out var hostCategory))
            {
                i++;
                continue;
            }

            var attachedTokens = new List<Token>();
            var memberSlices = new List<(int WordIndex, string Reading, int MoraCount)>
            {
                (i, hostReading, hostMorae.Count),
            };
            int? bestAccent = null;
            var bestTotalMorae = hostMorae.Count;

            var j = i + 1;
            while (j < words.Length)
            {
                if (!CanAttach(words[j - 1], words[j], out var memberReading, out var memberMoraCount))
                    break;

                var candidateTokens = new List<Token>(attachedTokens.Count + words[j].SourceTokens.Count);
                candidateTokens.AddRange(attachedTokens);
                candidateTokens.AddRange(words[j].SourceTokens);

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
            || word.SourceTokens.All(token => token.PartsOfSpeech.Pos1 is "助詞" or "助動詞" or "補助記号" or "記号"))
        {
            return false;
        }

        string candidateReading;
        int candidateAccent;
        if (word.SpanPitch is { Positions.Count: > 0 } spanPitch)
        {
            candidateReading = Kana.ToHiragana(spanPitch.Reading);
            candidateAccent = spanPitch.Positions[0];
        }
        else if (!word.HasOverriddenReading
            && word.SourceTokens.Count == 1
            && word.Token.PitchAccentPosition is int tokenAccent)
        {
            candidateReading = Kana.ToHiragana(word.Reading);
            candidateAccent = tokenAccent;
        }
        else if (word.SourceTokens.Count == 1
            && word.WordPitch is { Positions.Count: > 0 } wordPitch)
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

        var morae = PitchAccent.SplitMorae(candidateReading);
        if (morae.Count == 0 || candidateAccent < 0 || candidateAccent > morae.Count)
            return false;

        var category = MorphologicalPitchRules.MapHostCategory(word.SourceTokens);
        if (category is null)
            return false;

        hostReading = candidateReading;
        hostMorae = morae;
        hostAccent = candidateAccent;
        hostCategory = category;
        return true;
    }

    private static bool CanAttach(
        GroupedWord previous,
        GroupedWord next,
        out string memberReading,
        out int memberMoraCount)
    {
        memberReading = string.Empty;
        memberMoraCount = 0;

        if (!string.Equals(previous.SegmentId, next.SegmentId, StringComparison.Ordinal))
            return false;

        if (previous.SourceTokens.Count == 0 || next.SourceTokens.Count == 0)
            return false;

        var prevLast = previous.SourceTokens[^1];
        var nextFirst = next.SourceTokens[0];
        if (prevLast.StartOffset + prevLast.Surface.Length != nextFirst.StartOffset)
            return false;

        if (next.HasOverriddenReading
            || !next.SourceTokens.All(token => token.PartsOfSpeech.Pos1 is "助詞" or "助動詞"))
        {
            return false;
        }

        var reading = Kana.ToHiragana(next.Reading);
        if (!JapaneseText.IsHiraganaReading(reading))
            return false;

        var morae = PitchAccent.SplitMorae(reading);
        if (morae.Count == 0)
            return false;

        memberReading = reading;
        memberMoraCount = morae.Count;
        return true;
    }
}

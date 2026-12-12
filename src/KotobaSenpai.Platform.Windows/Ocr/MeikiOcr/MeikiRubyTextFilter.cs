namespace KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

/// <summary>Removes OCR lines that consist mostly of small kana positioned above kanji text.</summary>
internal static class MeikiRubyTextFilter
{
    private const int MinimumRubyKanaCount = 2;
    private const double MaxRubyHeightRatio = 0.72;
    private const double MaxRubyBottomRatio = 0.45;
    private const double MinRubyTopRatio = -0.75;
    private const double MinimumHorizontalOverlapRatio = 0.25;
    private static readonly HashSet<char> DialogueQuotes = ['「', '」', '『', '』', '“', '”', '"'];

    public static (IReadOnlyList<MeikiLine> Lines, int RemovedCharacterCount) RemoveRubyAnnotations(
        IReadOnlyList<MeikiLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count == 0)
            return (lines, 0);

        var allKanji = lines.SelectMany(line => line.Chars).Where(character => IsKanji(character.Char)).ToArray();
        if (allKanji.Length == 0)
            return (lines, 0);

        var removedCharacterCount = 0;
        var filtered = new List<MeikiLine>(lines.Count);
        foreach (var line in lines)
        {
            var kana = line.Chars.Where(character => IsKana(character.Char)).ToArray();
            if (kana.Length < MinimumRubyKanaCount || kana.Length * 2 < line.Chars.Count)
            {
                filtered.Add(line);
                continue;
            }

            var rubyKana = kana.Where(candidate => allKanji.Any(body => IsRubyAbove(candidate, body))).ToArray();
            if (rubyKana.Length * 2 < kana.Length)
            {
                filtered.Add(line);
                continue;
            }

            var rubyKanaSet = rubyKana.ToHashSet();
            var remainingCharacters = line.Chars.Where(character =>
                !rubyKanaSet.Contains(character)
                && (!char.IsPunctuation(character.Char) || DialogueQuotes.Contains(character.Char)))
                .ToArray();
            removedCharacterCount += line.Chars.Count - remainingCharacters.Length;
            if (remainingCharacters.Length > 0)
                filtered.Add(new MeikiLine(new string(remainingCharacters.Select(character => character.Char).ToArray()), remainingCharacters));
        }

        return removedCharacterCount == 0 ? (lines, 0) : (filtered, removedCharacterCount);
    }

    private static bool IsRubyAbove(MeikiChar candidate, MeikiChar body)
    {
        var candidateHeight = candidate.Y2 - candidate.Y1;
        var candidateWidth = candidate.X2 - candidate.X1;
        var bodyHeight = body.Y2 - body.Y1;
        if (candidateHeight <= 0 || candidateWidth <= 0 || bodyHeight <= 0
            || candidateHeight > bodyHeight * MaxRubyHeightRatio)
            return false;

        var candidateCenterY = (candidate.Y1 + candidate.Y2) / 2.0;
        var bodyCenterY = (body.Y1 + body.Y2) / 2.0;
        if (candidateCenterY >= bodyCenterY
            || candidate.Y2 > body.Y1 + bodyHeight * MaxRubyBottomRatio
            || candidate.Y2 < body.Y1 + bodyHeight * MinRubyTopRatio)
            return false;

        var overlap = Math.Max(0, Math.Min(candidate.X2, body.X2) - Math.Max(candidate.X1, body.X1));
        return overlap >= candidateWidth * MinimumHorizontalOverlapRatio;
    }

    private static bool IsKana(char character)
        => character is >= '\u3041' and <= '\u3096'
            or >= '\u309D' and <= '\u309F'
            or >= '\u30A1' and <= '\u30FA'
            or >= '\u30FD' and <= '\u30FF'
            or >= '\u31F0' and <= '\u31FF'
            or >= '\uFF66' and <= '\uFF9D';

    private static bool IsKanji(char character)
        => character is >= '\u3400' and <= '\u4DBF'
            or >= '\u4E00' and <= '\u9FFF'
            or >= '\uF900' and <= '\uFAFF';
}

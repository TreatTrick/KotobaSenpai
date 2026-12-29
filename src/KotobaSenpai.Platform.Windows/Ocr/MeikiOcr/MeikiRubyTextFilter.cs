using System.Text;
using KotobaSenpai.Core.Japanese;

namespace KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

/// <summary>Removes OCR lines that consist mostly of small kana positioned above kanji text.</summary>
internal static class MeikiRubyTextFilter
{
    private const int MinimumRubyKanaCount = 2;
    private const double MaxRubyHeightRatio = 0.72;
    private const double MaxRubyBottomRatio = 0.45;
    private const double MinRubyTopRatio = -0.75;
    private const double MinimumHorizontalOverlapRatio = 0.25;
    private static readonly HashSet<string> DialogueQuotes = new(StringComparer.Ordinal) { "「", "」", "『", "』", "“", "”", "\"" };

    public static (IReadOnlyList<MeikiLine> Lines, int RemovedCharacterCount) RemoveRubyAnnotations(
        IReadOnlyList<MeikiLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count == 0)
            return (lines, 0);

        var allKanji = lines.SelectMany(line => line.Chars).Where(character => IsKanji(character.Text)).ToArray();
        if (allKanji.Length == 0)
            return (lines, 0);

        var removedCharacterCount = 0;
        var filtered = new List<MeikiLine>(lines.Count);
        foreach (var line in lines)
        {
            var kana = line.Chars.Where(character => IsKana(character.Text)).ToArray();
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
                && (!IsPunctuation(character.Text) || DialogueQuotes.Contains(character.Text)))
                .ToArray();
            removedCharacterCount += line.Chars.Count - remainingCharacters.Length;
            if (remainingCharacters.Length > 0)
                filtered.Add(new MeikiLine(string.Concat(remainingCharacters.Select(character => character.Text)), remainingCharacters));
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

    private static bool IsKana(string text)
        => Rune.DecodeFromUtf16(text, out var rune, out _) == System.Buffers.OperationStatus.Done
            && rune.Value is >= 0x3041 and <= 0x3096
                or >= 0x309D and <= 0x309F
                or >= 0x30A1 and <= 0x30FA
                or >= 0x30FD and <= 0x30FF
                or >= 0x31F0 and <= 0x31FF
                or >= 0xFF66 and <= 0xFF9D;

    private static bool IsKanji(string text)
        => Rune.DecodeFromUtf16(text, out var rune, out _) == System.Buffers.OperationStatus.Done
            && JapaneseText.IsKanji(rune);

    private static bool IsPunctuation(string text)
        => Rune.DecodeFromUtf16(text, out var rune, out _) == System.Buffers.OperationStatus.Done
            && Rune.IsPunctuation(rune);
}

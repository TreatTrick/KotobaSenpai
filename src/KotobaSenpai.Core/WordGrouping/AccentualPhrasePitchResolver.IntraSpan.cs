using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.WordGrouping;

internal static partial class AccentualPhrasePitchResolver
{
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

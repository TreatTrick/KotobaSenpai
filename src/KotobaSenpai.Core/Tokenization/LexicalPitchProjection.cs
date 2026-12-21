using KotobaSenpai.Core.Japanese;

namespace KotobaSenpai.Core.Tokenization;

/// <summary>Builds the canonical <see cref="LexicalPitch"/> projection from pitch resolution outputs.</summary>
public static class LexicalPitchProjection
{
    public static LexicalPitch Build(
        string surface,
        SpanPitch? spanPitch,
        bool hasOverriddenReading,
        WordPitchReference? wordPitch,
        IReadOnlyList<PitchAccentSummary>? correctedPitchAccents,
        IReadOnlyList<PitchAccentSummary>? pitchAccents)
    {
        if (spanPitch is { Positions.Count: > 0 })
            return new LexicalPitch([new LexicalPitchEntry(surface, Kana.ToHiragana(spanPitch.Reading), spanPitch.Positions)]);

        if (hasOverriddenReading)
        {
            var entries = new List<LexicalPitchEntry>();
            if (correctedPitchAccents is { Count: > 0 })
            {
                foreach (var segment in correctedPitchAccents)
                {
                    if (segment.AccentPosition is not int primary)
                        continue;

                    var segmentReading = Kana.ToHiragana(segment.Reading);
                    var positions = wordPitch is not null
                        && string.Equals(wordPitch.Surface, segment.Surface, StringComparison.Ordinal)
                        && string.Equals(Kana.ToHiragana(wordPitch.Reading), segmentReading, StringComparison.Ordinal)
                        ? wordPitch.Positions
                        : [primary];
                    var entry = new LexicalPitchEntry(segment.Surface, segmentReading, positions);
                    if (entry.CreatePatterns().Count > 0)
                        entries.Add(entry);
                }
                if (entries.Count > 0)
                    return new LexicalPitch(entries, ShowComponentsWhenDistinct: true);
            }

            if (wordPitch is not null)
            {
                var entry = new LexicalPitchEntry(wordPitch.Surface, Kana.ToHiragana(wordPitch.Reading), wordPitch.Positions);
                if (entry.CreatePatterns().Count > 0)
                    return new LexicalPitch([entry], ShowComponentsWhenDistinct: true);
            }

            return LexicalPitch.Empty;
        }

        return FromTokenAccents(pitchAccents);
    }

    public static LexicalPitch FromTokenAccents(IReadOnlyList<PitchAccentSummary>? pitchAccents)
    {
        var tokenEntries = new List<LexicalPitchEntry>();
        foreach (var segment in pitchAccents ?? Array.Empty<PitchAccentSummary>())
        {
            if (segment.AccentPosition is not int primary)
                continue;

            var entry = new LexicalPitchEntry(segment.Surface, Kana.ToHiragana(segment.Reading), [primary]);
            if (entry.CreatePatterns().Count > 0)
                tokenEntries.Add(entry);
        }
        return tokenEntries.Count == 0 ? LexicalPitch.Empty : new LexicalPitch(tokenEntries);
    }
}

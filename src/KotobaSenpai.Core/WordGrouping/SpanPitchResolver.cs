using System.Collections.Frozen;
using KotobaSenpai.Core.Japanese;

namespace KotobaSenpai.Core.WordGrouping;

public sealed class SpanPitchResolver
{
    private readonly IPitchAccentDictionary _dictionary;
    private readonly IReadOnlyDictionary<(string Surface, string Reading), IReadOnlyList<int>> _overrides;

    public SpanPitchResolver(IPitchAccentDictionary dictionary)
        : this(dictionary, FrozenDictionary<(string Surface, string Reading), IReadOnlyList<int>>.Empty) { }

    internal SpanPitchResolver(IPitchAccentDictionary dictionary,
        IReadOnlyDictionary<(string Surface, string Reading), IReadOnlyList<int>> overrides)
    {
        _dictionary = dictionary;
        _overrides = overrides;
    }

    public IReadOnlyList<SpanPitch?> Resolve(IReadOnlyList<GroupedWord> words)
    {
        var results = new SpanPitch?[words.Count];
        var requests = new HashSet<(string Surface, string Reading)>();
        var pending = new List<(int Index, string Surface, string Normalized, string? KanjiHeadword, string Reading)>();
        for (var index = 0; index < words.Count; index++)
        {
            var word = words[index];
            var reading = Kana.ToHiragana(word.Reading);
            if (!JapaneseText.IsHiraganaReading(reading))
                continue;

            var normalized = JapaneseNumerals.Normalize(word.Surface);
            var manual = Find(_overrides, word.Surface, reading, SpanPitchSource.ManualOverride)
                ?? (word.Surface != normalized ? Find(_overrides, normalized, reading, SpanPitchSource.ManualOverride) : null);
            if (manual is not null)
            {
                results[index] = manual;
                continue;
            }

            if (IsPureBoundWord(word))
                continue;

            var kanjiHeadword = TryGetUniqueKanjiHeadword(word, reading);
            requests.Add((word.Surface, reading));
            requests.Add((normalized, reading));
            if (kanjiHeadword is not null)
                requests.Add((kanjiHeadword, reading));
            pending.Add((index, word.Surface, normalized, kanjiHeadword, reading));
        }

        if (requests.Count == 0)
            return results;

        var entries = _dictionary.FindByKeys(requests);
        foreach (var (index, surface, normalized, kanjiHeadword, reading) in pending)
        {
            results[index] = Find(entries, surface, reading, SpanPitchSource.Dictionary)
                ?? (surface != normalized ? Find(entries, normalized, reading, SpanPitchSource.Dictionary) : null)
                ?? (kanjiHeadword is not null ? Find(entries, kanjiHeadword, reading, SpanPitchSource.Dictionary) : null);
            var moraCount = PitchAccent.SplitMorae(reading).Count;
            if (results[index] is null && WhitelistedCounterPitchRules.ResolvePosition(surface, reading) is int position
                && position <= moraCount)
                results[index] = new SpanPitch(reading, [position], SpanPitchSource.CounterRule);
            if (results[index] is null && !words[index].HasOverriddenReading
                && MorphologicalPitchRules.ResolvePosition(words[index].SourceTokens) is int morphologicalPosition
                && morphologicalPosition <= moraCount)
                results[index] = new SpanPitch(reading, [morphologicalPosition], SpanPitchSource.MorphologicalRule);
        }
        return results;
    }

    internal int? ResolveGroupDictionaryPosition(string surface, string reading)
    {
        var normalizedReading = Kana.ToHiragana(reading);
        if (!JapaneseText.IsHiraganaReading(normalizedReading))
            return null;

        var moraCount = PitchAccent.SplitMorae(normalizedReading).Count;
        if (moraCount == 0)
            return null;

        var normalizedSurface = JapaneseNumerals.Normalize(surface);
        var manual = Find(_overrides, surface, normalizedReading, SpanPitchSource.ManualOverride)
            ?? (surface != normalizedSurface ? Find(_overrides, normalizedSurface, normalizedReading, SpanPitchSource.ManualOverride) : null);
        if (manual is not null)
            return manual.Positions[0];

        var keys = new HashSet<(string Surface, string Reading)> { (surface, normalizedReading) };
        if (surface != normalizedSurface)
            keys.Add((normalizedSurface, normalizedReading));

        var entries = _dictionary.FindByKeys(keys);
        var hit = Find(entries, surface, normalizedReading, SpanPitchSource.Dictionary)
            ?? (surface != normalizedSurface ? Find(entries, normalizedSurface, normalizedReading, SpanPitchSource.Dictionary) : null);
        return hit?.Positions[0];
    }

    private static bool IsPureBoundWord(GroupedWord word)
        => word.SourceTokens.Count > 0
            && word.SourceTokens.All(token => token.PartsOfSpeech.Pos1 is "助詞" or "助動詞" or "接頭辞" or "接尾辞" or "補助記号" or "記号");

    private static string? TryGetUniqueKanjiHeadword(GroupedWord word, string reading)
    {
        if (JapaneseText.ContainsKanji(word.Surface) || word.Entries.Count == 0)
            return null;

        if (IsPureBoundWord(word))
            return null;

        string? matchedHeadword = null;
        foreach (var entry in word.Entries)
        {
            if (!entry.Readings.Any(candidate => string.Equals(Kana.ToHiragana(candidate), reading, StringComparison.Ordinal)))
                continue;

            if (matchedHeadword is null)
                matchedHeadword = entry.Headword;
            else if (!string.Equals(matchedHeadword, entry.Headword, StringComparison.Ordinal))
                return null;
        }

        if (matchedHeadword is null)
            return null;

        if (JapaneseText.ContainsKanji(matchedHeadword))
            return matchedHeadword;

        return !string.IsNullOrWhiteSpace(word.LookupKey) && JapaneseText.ContainsKanji(word.LookupKey)
            ? word.LookupKey
            : null;
    }

    private static SpanPitch? Find(
        IReadOnlyDictionary<(string Surface, string Reading), IReadOnlyList<int>> entries,
        string surface, string reading, SpanPitchSource source)
    {
        if (!entries.TryGetValue((surface, reading), out var candidates))
            return null;
        var moraCount = PitchAccent.SplitMorae(reading).Count;
        var positions = candidates.Where(position => position >= 0 && position <= moraCount).Distinct().ToArray();
        return positions.Length == 0 ? null : new SpanPitch(reading, positions, source);
    }
}

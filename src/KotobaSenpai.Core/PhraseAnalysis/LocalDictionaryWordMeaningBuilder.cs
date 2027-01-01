using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.TextAnalysis;

namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>
/// Projects local JMdict <see cref="LookupSpan.Entries"/> directly into <see cref="WordMeaningView"/> items
/// for pure local dictionary mode without invoking an LLM or duplicating SQLite queries.
/// </summary>
public static class LocalDictionaryWordMeaningBuilder
{
    public const int MaxSenses = 5;

    // UniDic POS1 tag for auxiliary symbols (punctuation/brackets); skipped in favor of JMdict POS fallback.
    private const string AuxiliarySymbolPos = "\u88DC\u52A9\u8A18\u53F7";

    public static IReadOnlyList<WordMeaningView> Build(IReadOnlyList<AnalyzedSegment> analyzedSegments)
    {
        ArgumentNullException.ThrowIfNull(analyzedSegments);
        var result = new List<WordMeaningView>();

        foreach (var analyzed in analyzedSegments)
        {
            var segmentId = analyzed.Segment.SegmentId;
            foreach (var analyzedSpan in analyzed.Spans)
            {
                var view = BuildWord(segmentId, analyzedSpan);
                if (view is not null)
                    result.Add(view);
            }
        }

        return result;
    }

    private static WordMeaningView? BuildWord(string segmentId, AnalyzedSpan analyzedSpan)
    {
        var span = analyzedSpan.Span;
        if (span.Entries.Count == 0)
            return null;

        var orderedEntries = OrderEntries(span.Entries, span.LookupKey, span.Reading);
        var bestScore = orderedEntries[0].Score;
        var candidateEntries = bestScore < 3
            ? orderedEntries.Where(item => item.Score == bestScore).Select(item => item.Entry).ToArray()
            : orderedEntries.Select(item => item.Entry).ToArray();

        var (meaning, firstSenseWithGloss) = FormatMeaning(candidateEntries);
        if (meaning.Length == 0 && candidateEntries.Length < orderedEntries.Length)
            (meaning, firstSenseWithGloss) = FormatMeaning(orderedEntries.Select(item => item.Entry));
        if (meaning.Length == 0)
            return null;

        var pos = ResolvePos(span, firstSenseWithGloss);
        return new WordMeaningView(
            span.Surface,
            span.Reading,
            Truncate(pos, ParsedWordMeaning.MaxPosLength),
            meaning,
            string.Empty,
            span.PitchAccents)
        {
            SegmentId = segmentId,
            SpanIndex = analyzedSpan.SpanIndex,
            HasOverriddenReading = span.HasOverriddenReading,
        };
    }

    private static (DictionaryEntry Entry, int Score)[] OrderEntries(
        IReadOnlyList<DictionaryEntry> entries,
        string lookupKey,
        string reading)
    {
        var normalizedReading = Kana.ToHiragana(reading);
        var hasReading = !string.IsNullOrEmpty(normalizedReading);

        return entries
            .Select((entry, index) =>
            {
                var headwordMatch = string.Equals(entry.Headword, lookupKey, StringComparison.Ordinal);
                var readingMatch = hasReading && entry.Readings.Any(r =>
                    string.Equals(Kana.ToHiragana(r), normalizedReading, StringComparison.Ordinal));
                var score = (headwordMatch, readingMatch) switch
                {
                    (true, true) => 0,
                    (true, false) => 1,
                    (false, true) => 2,
                    _ => 3,
                };
                return (Entry: entry, Score: score, Index: index);
            })
            .OrderBy(item => item.Score)
            .ThenBy(item => item.Index)
            .Select(item => (item.Entry, item.Score))
            .ToArray();
    }

    private static (string Meaning, DictionarySense? FirstSense) FormatMeaning(IEnumerable<DictionaryEntry> entries)
    {
        var senseLines = new List<string>(MaxSenses);
        var seenLines = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        DictionarySense? firstSense = null;

        foreach (var entry in entries)
        {
            foreach (var sense in entry.Senses)
            {
                firstSense ??= sense;
                if (senseLines.Count >= MaxSenses)
                    break;

                var glosses = new List<string>();
                var seenGlosses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var rawGloss in sense.Glosses)
                {
                    var trimmed = rawGloss?.Trim();
                    if (!string.IsNullOrEmpty(trimmed) && seenGlosses.Add(trimmed))
                        glosses.Add(trimmed);
                }

                if (glosses.Count == 0)
                    continue;

                var line = string.Join("; ", glosses);
                if (seenLines.Add(line))
                    senseLines.Add(line);
            }

            if (senseLines.Count >= MaxSenses)
                break;
        }

        if (senseLines.Count == 0)
            return (string.Empty, firstSense);

        var formatted = senseLines.Count == 1
            ? senseLines[0]
            : string.Join('\n', senseLines.Select((line, index) => $"{index + 1}. {line}"));

        return (Truncate(formatted, ParsedWordMeaning.MaxMeaningLength), firstSense);
    }

    private static string ResolvePos(LookupSpan span, DictionarySense? firstSense)
    {
        var pos1 = span.Token.PartsOfSpeech?.Pos1?.Trim();
        if (!string.IsNullOrEmpty(pos1)
            && !string.Equals(pos1, "*", StringComparison.Ordinal)
            && !string.Equals(pos1, AuxiliarySymbolPos, StringComparison.Ordinal))
        {
            return pos1;
        }

        if (firstSense is null || firstSense.Pos.Count == 0)
            return string.Empty;

        var tags = firstSense.Pos
            .Select(tag => tag?.Trim())
            .Where(tag => !string.IsNullOrEmpty(tag))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return tags.Length == 0 ? string.Empty : string.Join(", ", tags);
    }

    private static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength)
            return value;

        return maxLength <= 1 ? value[..maxLength] : value[..(maxLength - 1)].TrimEnd() + "\u2026";
    }
}

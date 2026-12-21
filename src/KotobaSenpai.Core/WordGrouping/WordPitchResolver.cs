using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.WordGrouping;

/// <summary>
/// Resolves whole-span pitch, corrected-token references, and sentence-wide Accentual Phrase contours without mutating
/// caller-owned word lists.
/// </summary>
public sealed class WordPitchResolver
{
    private readonly SpanPitchResolver _spanPitchResolver;
    private readonly IWordPitchLookup _wordPitchLookup;

    public WordPitchResolver(IPitchAccentDictionary pitchDictionary, IWordPitchLookup wordPitchLookup)
        : this(new SpanPitchResolver(pitchDictionary ?? throw new ArgumentNullException(nameof(pitchDictionary))), wordPitchLookup)
    {
    }

    internal WordPitchResolver(SpanPitchResolver spanPitchResolver, IWordPitchLookup wordPitchLookup)
    {
        _spanPitchResolver = spanPitchResolver ?? throw new ArgumentNullException(nameof(spanPitchResolver));
        _wordPitchLookup = wordPitchLookup ?? throw new ArgumentNullException(nameof(wordPitchLookup));
    }

    /// <summary>Returns a new word list with span pitch, corrected word pitch, and accentual-phrase contours resolved.</summary>
    public IReadOnlyList<GroupedWord> Resolve(IReadOnlyList<GroupedWord> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        if (words.Count == 0)
            return words;

        var working = words.ToArray();
        ApplySpanAndCorrectedPitch(working);
        AccentualPhrasePitchResolver.ApplyTo(working);
        return working;
    }

    /// <summary>
    /// Applies contextual reading overrides to matching words, re-resolves span/corrected pitch only for those words,
    /// and recomputes Accentual Phrase contours once across the full sentence.
    /// </summary>
    public IReadOnlyList<GroupedWord> ResolveWithReadingOverrides(
        IReadOnlyList<GroupedWord> words,
        IReadOnlyDictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)> overrides)
    {
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(overrides);
        if (words.Count == 0 || overrides.Count == 0)
            return words;

        var changes = new List<(int Index, GroupedWord Word)>();
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];
            if (word.SegmentId is not { } segmentId || word.SegmentSpanIndex is not { } spanIndex
                || !overrides.TryGetValue((segmentId, spanIndex), out var entry)
                || entry.Headword != word.Surface || entry.Reading == word.Reading)
            {
                continue;
            }

            changes.Add((i, word.WithContextualReading(entry.Reading)));
        }
        if (changes.Count == 0)
            return words;

        var correctedWords = changes.Select(change => change.Word).ToArray();
        ApplySpanAndCorrectedPitch(correctedWords);

        var updatedWords = words.ToArray();
        for (var i = 0; i < changes.Count; i++)
            updatedWords[changes[i].Index] = correctedWords[i];
        AccentualPhrasePitchResolver.ApplyTo(updatedWords);
        return updatedWords;
    }

    private void ApplySpanAndCorrectedPitch(GroupedWord[] words)
    {
        var pitches = _spanPitchResolver.Resolve(words);
        for (var index = 0; index < words.Length; index++)
        {
            var word = words[index];
            words[index] = pitches[index] is { } pitch
                ? word.WithSpanPitch(pitch)
                : ResolveCorrectedWordPitch(word);
        }
    }

    private GroupedWord ResolveCorrectedWordPitch(GroupedWord word)
    {
        if (!word.HasOverriddenReading || word.SpanPitch is not null)
            return word;

        var resolved = CorrectedWordPitch.Resolve(word, _wordPitchLookup);
        if (resolved is null)
            return word.WithCorrectedWordPitch(null, []);
        if (resolved.SpanPitch is { } spanPitch)
            return word.WithSpanPitch(spanPitch);

        return word.WithCorrectedWordPitch(resolved.WordPitch, resolved.Segments);
    }
}

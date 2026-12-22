using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.WordGrouping;

/// <summary>
/// Resolves whole-span pitch, corrected-token references, sentence-wide Accentual Phrase contours, and optional
/// high-confidence Layer 5 neural fallbacks without mutating caller-owned word lists.
/// </summary>
public sealed class WordPitchResolver
{
    private readonly SpanPitchResolver _spanPitchResolver;
    private readonly IWordPitchLookup _wordPitchLookup;
    private readonly INeuralPitchPredictor? _neuralPredictor;

    public WordPitchResolver(
        IPitchAccentDictionary pitchDictionary,
        IWordPitchLookup wordPitchLookup,
        INeuralPitchPredictor? neuralPredictor = null)
        : this(
            new SpanPitchResolver(pitchDictionary ?? throw new ArgumentNullException(nameof(pitchDictionary))),
            wordPitchLookup,
            neuralPredictor)
    {
    }

    internal WordPitchResolver(
        SpanPitchResolver spanPitchResolver,
        IWordPitchLookup wordPitchLookup,
        INeuralPitchPredictor? neuralPredictor = null)
    {
        _spanPitchResolver = spanPitchResolver ?? throw new ArgumentNullException(nameof(spanPitchResolver));
        _wordPitchLookup = wordPitchLookup ?? throw new ArgumentNullException(nameof(wordPitchLookup));
        _neuralPredictor = neuralPredictor;
    }

    /// <summary>Returns a new word list with deterministic pitch layers, accentual phrases, and optional Layer 5 fallback.</summary>
    public IReadOnlyList<GroupedWord> Resolve(IReadOnlyList<GroupedWord> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        if (words.Count == 0)
            return words;

        var working = words.ToArray();
        ApplySpanAndCorrectedPitch(working);
        NeuralPitchFallbackResolver.ApplyCompoundFallback(working, _neuralPredictor);
        AccentualPhrasePitchResolver.ApplyTo(working);
        NeuralPitchFallbackResolver.ApplySentenceFallback(working, _neuralPredictor);
        return working;
    }

    /// <summary>
    /// Applies contextual reading overrides to matching words, re-resolves span/corrected pitch only for those words,
    /// recomputes Accentual Phrase contours once across the full sentence, applies contiguous LLM phrase group hints,
    /// and refreshes Layer 5 sentence fallback.
    /// </summary>
    public IReadOnlyList<GroupedWord> ResolveWithReadingOverrides(
        IReadOnlyList<GroupedWord> words,
        IReadOnlyDictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)> overrides,
        IReadOnlyList<ProsodyPhraseGroupHint>? phraseGroups = null)
    {
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(overrides);
        var hasPhraseGroups = phraseGroups is { Count: > 0 };
        if (words.Count == 0 || (overrides.Count == 0 && !hasPhraseGroups))
            return words;

        var changes = new List<(int Index, GroupedWord Word)>();
        if (overrides.Count > 0)
        {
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
        }
        if (changes.Count == 0 && !hasPhraseGroups)
            return words;

        var updatedWords = words.ToArray();
        if (changes.Count > 0)
        {
            var correctedWords = changes.Select(change => change.Word).ToArray();
            ApplySpanAndCorrectedPitch(correctedWords);
            NeuralPitchFallbackResolver.ApplyCompoundFallback(correctedWords, _neuralPredictor);
            for (var i = 0; i < changes.Count; i++)
                updatedWords[changes[i].Index] = correctedWords[i];
        }

        AccentualPhrasePitchResolver.ApplyTo(updatedWords);
        if (hasPhraseGroups)
            LlmPhraseGroupPitchResolver.ApplyTo(updatedWords, phraseGroups!, _spanPitchResolver, _wordPitchLookup, _neuralPredictor);
        NeuralPitchFallbackResolver.ApplySentenceFallback(updatedWords, _neuralPredictor);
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

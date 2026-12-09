using KotobaSenpai.Core.Tokenization;
namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>Summary of a locally resolved contiguous JMdict span, letting the LLM see the contiguous words already covered locally and avoid re-discovering them.</summary>
public sealed record LocalSpanSummary
{
    public LocalSpanSummary(
        string surface,
        string reading,
        string lookupKey,
        IReadOnlyList<SentenceTokenId> tokenIds,
        IReadOnlyList<PitchAccentSummary>? pitchAccents = null)
    {
        Surface = surface;
        Reading = reading;
        LookupKey = lookupKey;
        TokenIds = (tokenIds ?? throw new ArgumentNullException(nameof(tokenIds))).ToArray();
        PitchAccents = (pitchAccents ?? Array.Empty<PitchAccentSummary>()).ToArray();
    }

    /// <summary>The zero-based order within the sentence segment, when produced by the sentence tokenizer.</summary>
    public int? SpanIndex { get; init; }

    public bool HasOverriddenReading { get; init; }

    /// <summary>Distinct dictionary hiragana readings for exact kanji spans with multiple readings, used as disambiguation hints for the LLM.</summary>
    public IReadOnlyList<string> CandidateReadings { get; init; } = Array.Empty<string>();

    public string Surface { get; }
    public string Reading { get; }
    public string LookupKey { get; }
    public IReadOnlyList<SentenceTokenId> TokenIds { get; }
    public IReadOnlyList<PitchAccentSummary> PitchAccents { get; }
}

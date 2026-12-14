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

    /// <summary>UniDic <c>Pos1</c> of the span's head token, used when the model omits a redundant POS.</summary>
    public string LocalPos { get; init; } = string.Empty;

    /// <summary>Distinct dictionary hiragana readings for exact kanji spans with multiple readings, used as disambiguation hints for the LLM.</summary>
    public IReadOnlyList<string> CandidateReadings { get; init; } = Array.Empty<string>();

    /// <summary>
    /// True when this span is an unmerged basic particle or isolated basic auxiliary covered by
    /// <see cref="BasicParticleCatalog"/>. The prompt omits such spans from the requested <c>words[]</c> chunks once
    /// <see cref="PhraseAnalysisRequest.SkipsBasicParticles"/> is set, and the request's local glossary serves their
    /// hover explanation instead. Defaults to <c>false</c> so callers that build spans directly keep requesting every
    /// chunk from the LLM.
    /// </summary>
    public bool SkipLlmWordMeaning { get; init; }

    public string Surface { get; }
    public string Reading { get; }
    public string LookupKey { get; }
    public IReadOnlyList<SentenceTokenId> TokenIds { get; }
    public IReadOnlyList<PitchAccentSummary> PitchAccents { get; }
}

using KotobaSenpai.Core.Tokenization;
namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>
/// A single LLM phrase analysis request: the text of one sentence-level segment, stable token references, and
/// local contiguous span summaries. It carries only text and metadata, never screenshots, window coordinates,
/// window titles, or API keys.
/// </summary>
public sealed record PhraseAnalysisRequest
{
    public PhraseAnalysisRequest(
        Guid recognitionId,
        string segmentId,
        string segmentText,
        IReadOnlyList<SentenceTokenReference> tokens,
        IReadOnlyList<LocalSpanSummary> localSpans,
        string explanationLanguage = "English",
        bool includeSentenceTranslation = true)
    {
        if (recognitionId == Guid.Empty)
            throw new ArgumentException("Recognition id must not be empty.", nameof(recognitionId));
        if (string.IsNullOrWhiteSpace(segmentId))
            throw new ArgumentException("Segment id must not be empty.", nameof(segmentId));
        ArgumentNullException.ThrowIfNull(segmentText);
        tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
        localSpans = localSpans ?? throw new ArgumentNullException(nameof(localSpans));
        ArgumentException.ThrowIfNullOrWhiteSpace(explanationLanguage);

        RecognitionId = recognitionId;
        SegmentId = segmentId;
        SegmentText = segmentText;
        AnalysisText = segmentText;
        Tokens = tokens.ToArray();
        LocalSpans = localSpans.ToArray();
        ExplanationLanguage = explanationLanguage;
        IncludeSentenceTranslation = includeSentenceTranslation;
    }

    /// <summary>Application-owned recognition id used only for local diagnostic correlation.</summary>
    public Guid RecognitionId { get; }

    /// <summary>Request-scoped segment id (unique only within the request).</summary>
    public string SegmentId { get; }

    /// <summary>The segment's raw OCR text.</summary>
    public string SegmentText { get; }

    /// <summary>Original analysis identity retained across small OCR changes in the same segment.</summary>
    internal string AnalysisText { get; init; }

    /// <summary>The segment's stable token references in reading order.</summary>
    public IReadOnlyList<SentenceTokenReference> Tokens { get; }

    /// <summary>Locally resolved contiguous span summaries.</summary>
    public IReadOnlyList<LocalSpanSummary> LocalSpans { get; }

    /// <summary>The language name used for this request's explanations and cache entry.</summary>
    public string ExplanationLanguage { get; }

    public bool IncludeSentenceTranslation { get; }

    /// <summary>
    /// The local basic-particle glossary available when this request was prepared, or <c>null</c> when the explanation
    /// language has no ready glossary yet. Snapshotting it here keeps the prompt (which chunks to request) and the
    /// response assembly (which meanings to synthesize locally) perfectly consistent for one call, even if a background
    /// warmup finishes in between.
    /// </summary>
    public IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry>? BasicGlossary { get; init; }

    /// <summary>True when the prompt may omit the canonical basic particles/auxiliaries from the requested <c>words[]</c>.</summary>
    public bool SkipsBasicParticles => BasicGlossary is { Count: > 0 };
}

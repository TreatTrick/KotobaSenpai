using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.Japanese;
namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>
/// Overlay-visible word meaning with the effective reading and the identity of its local span when available.
/// </summary>
public sealed record WordMeaningView(
    string Headword,
    string Reading,
    string Pos,
    string Meaning,
    string Grammar,
    IReadOnlyList<PitchAccentSummary>? PitchAccents = null)
{
    public string? SegmentId { get; init; }
    public int? SpanIndex { get; init; }
    public bool HasOverriddenReading { get; init; }
    public SpanPitch? SpanPitch { get; init; }
    public WordPitchReference? WordPitch { get; init; }
    public IReadOnlyList<PitchAccentSummary> CorrectedPitchAccents { get; init; } = Array.Empty<PitchAccentSummary>();
    public LexicalPitch? LexicalPitch { get; init; }

    public LexicalPitch EffectiveLexicalPitch => LexicalPitch ?? BuildLegacyLexicalPitch();

    public string PitchAccentText => EffectiveLexicalPitch.FormatNotation();

    private LexicalPitch BuildLegacyLexicalPitch()
        => LexicalPitchProjection.Build(Headword, SpanPitch, HasOverriddenReading, WordPitch, CorrectedPitchAccents, PitchAccents);

}

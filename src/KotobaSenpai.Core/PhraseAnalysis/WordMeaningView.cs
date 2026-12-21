using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Tokenization;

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
    public LexicalPitch? LexicalPitch { get; init; }

    public LexicalPitch EffectiveLexicalPitch
        => LexicalPitch ?? (HasOverriddenReading ? LexicalPitch.Empty : LexicalPitchProjection.FromTokenAccents(PitchAccents));

    public string PitchAccentText => EffectiveLexicalPitch.FormatNotation();
}

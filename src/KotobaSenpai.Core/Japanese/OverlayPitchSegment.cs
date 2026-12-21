namespace KotobaSenpai.Core.Japanese;

/// <summary>
/// Canonical per-slice overlay pitch projection for rendering furigana, pitch dots, and Heiban markers
/// without exposing internal prosody-resolution stage fields to presentation code.
/// </summary>
public sealed record OverlayPitchSegment(
    string Surface,
    string Reading,
    int SpanSurfaceOffset,
    int? SourceTokenIndex,
    PitchAccentPattern? Pattern,
    bool ShowHeibanMarker)
{
    public bool Equals(OverlayPitchSegment? other)
    {
        if (ReferenceEquals(this, other))
            return true;
        if (other is null)
            return false;

        return string.Equals(Surface, other.Surface, StringComparison.Ordinal)
            && string.Equals(Reading, other.Reading, StringComparison.Ordinal)
            && SpanSurfaceOffset == other.SpanSurfaceOffset
            && SourceTokenIndex == other.SourceTokenIndex
            && ShowHeibanMarker == other.ShowHeibanMarker
            && PatternEquals(Pattern, other.Pattern);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Surface, StringComparer.Ordinal);
        hash.Add(Reading, StringComparer.Ordinal);
        hash.Add(SpanSurfaceOffset);
        hash.Add(SourceTokenIndex);
        hash.Add(ShowHeibanMarker);
        if (Pattern is not null)
        {
            hash.Add(Pattern.AccentPosition);
            hash.Add(Pattern.Notation, StringComparer.Ordinal);
            foreach (var mora in Pattern.Morae)
                hash.Add(mora, StringComparer.Ordinal);
            foreach (var high in Pattern.HighMorae)
                hash.Add(high);
        }
        return hash.ToHashCode();
    }

    private static bool PatternEquals(PitchAccentPattern? left, PitchAccentPattern? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null || right is null)
            return false;

        return left.AccentPosition == right.AccentPosition
            && string.Equals(left.Notation, right.Notation, StringComparison.Ordinal)
            && left.Morae.SequenceEqual(right.Morae, StringComparer.Ordinal)
            && left.HighMorae.SequenceEqual(right.HighMorae);
    }
}

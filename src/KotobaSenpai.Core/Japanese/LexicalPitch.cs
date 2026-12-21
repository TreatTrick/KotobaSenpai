namespace KotobaSenpai.Core.Japanese;

/// <summary>One lexical pitch entry for hover popups and notation formatting.</summary>
public sealed record LexicalPitchEntry(
    string Surface,
    string Reading,
    IReadOnlyList<int> Positions)
{
    public bool Equals(LexicalPitchEntry? other)
    {
        if (ReferenceEquals(this, other))
            return true;
        if (other is null)
            return false;

        return string.Equals(Surface, other.Surface, StringComparison.Ordinal)
            && string.Equals(Reading, other.Reading, StringComparison.Ordinal)
            && Positions.SequenceEqual(other.Positions);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Surface, StringComparer.Ordinal);
        hash.Add(Reading, StringComparer.Ordinal);
        foreach (var position in Positions)
            hash.Add(position);
        return hash.ToHashCode();
    }

    public IReadOnlyList<PitchAccentPattern> CreatePatterns()
    {
        var reading = Kana.ToHiragana(Reading);
        return Positions
            .Select(position => PitchAccent.CreatePattern(reading, position))
            .OfType<PitchAccentPattern>()
            .ToArray();
    }
}

/// <summary>
/// Canonical lexical pitch projection for hover popups and notation text.
/// Entries represent sequential clauses/tokens separated by <c>" | "</c>; positions inside one entry are alternatives
/// separated by <c>" / "</c>.
/// </summary>
public sealed record LexicalPitch(
    IReadOnlyList<LexicalPitchEntry> Entries,
    bool ShowComponentsWhenDistinct = false)
{
    public static LexicalPitch Empty { get; } = new([]);

    public bool IsEmpty => Entries.Count == 0;

    public string FormatNotation()
        => string.Join(" | ", Entries
            .Select(entry => string.Join(" / ", entry.CreatePatterns().Select(pattern => pattern.Notation)))
            .Where(text => text.Length > 0));

    public bool Equals(LexicalPitch? other)
    {
        if (ReferenceEquals(this, other))
            return true;
        if (other is null)
            return false;

        return ShowComponentsWhenDistinct == other.ShowComponentsWhenDistinct
            && Entries.SequenceEqual(other.Entries);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(ShowComponentsWhenDistinct);
        foreach (var entry in Entries)
            hash.Add(entry);
        return hash.ToHashCode();
    }
}

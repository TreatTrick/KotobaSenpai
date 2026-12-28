namespace KotobaSenpai.Core.Dictionary;

/// <summary>A dictionary entry: headword (orthography), primary or matched reading, senses, and all applicable readings in priority order.</summary>
public sealed record DictionaryEntry
{
    public DictionaryEntry(
        string headword,
        string reading,
        IReadOnlyList<DictionarySense> senses,
        IReadOnlyList<string>? readings = null)
    {
        Headword = headword;
        Reading = reading;
        Senses = senses;
        Readings = NormalizeReadings(reading, readings);
    }

    public string Headword { get; init; }
    public string Reading { get; init; }
    public IReadOnlyList<DictionarySense> Senses { get; init; }
    public IReadOnlyList<string> Readings { get; init; }

    public bool Equals(DictionaryEntry? other)
    {
        if (ReferenceEquals(this, other))
            return true;
        if (other is null)
            return false;

        return string.Equals(Headword, other.Headword, StringComparison.Ordinal)
            && string.Equals(Reading, other.Reading, StringComparison.Ordinal)
            && Readings.SequenceEqual(other.Readings, StringComparer.Ordinal)
            && Senses.SequenceEqual(other.Senses);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Headword, StringComparer.Ordinal);
        hash.Add(Reading, StringComparer.Ordinal);
        foreach (var reading in Readings)
            hash.Add(reading, StringComparer.Ordinal);
        foreach (var sense in Senses)
            hash.Add(sense);
        return hash.ToHashCode();
    }

    private static IReadOnlyList<string> NormalizeReadings(string primaryReading, IReadOnlyList<string>? readings)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (!string.IsNullOrEmpty(primaryReading) && seen.Add(primaryReading))
            result.Add(primaryReading);

        if (readings is not null)
        {
            foreach (var reading in readings)
            {
                if (!string.IsNullOrEmpty(reading) && seen.Add(reading))
                    result.Add(reading);
            }
        }

        return result.ToArray();
    }
}
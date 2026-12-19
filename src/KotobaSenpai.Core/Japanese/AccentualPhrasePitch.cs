namespace KotobaSenpai.Core.Japanese;

/// <summary>One word's mora slice of its enclosing Accentual Phrase connected pitch contour.</summary>
public sealed record AccentualPhrasePitch(
    string Reading,
    IReadOnlyList<bool> HighMorae,
    int PhraseAccentPosition,
    int PhraseMoraOffset,
    int PhraseMoraCount)
{
    public bool EndsHeibanPhrase
        => PhraseAccentPosition == 0
            && PhraseMoraCount > 1
            && PhraseMoraOffset + HighMorae.Count == PhraseMoraCount;
}

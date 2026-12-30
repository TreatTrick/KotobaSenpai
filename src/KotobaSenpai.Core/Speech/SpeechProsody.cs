namespace KotobaSenpai.Core.Speech;

/// <summary>One katakana mora with optional standard Tokyo vowel devoicing.</summary>
public sealed record SpeechMora(string Katakana, bool Devoiced = false);

/// <summary>One accentual phrase carrying mora pronunciation, downstep nucleus (0=heiban, 1..N=drop after mora N), pause, and question intonation.</summary>
public sealed record SpeechAccentPhrase(
    IReadOnlyList<SpeechMora> Morae,
    int AccentPosition,
    bool HasPauseAfter = false,
    bool IsInterrogative = false);

/// <summary>Engine-agnostic prosody sequence for one spoken word, phrase, or sentence.</summary>
public sealed record SpeechUtterance(
    string DisplayText,
    IReadOnlyList<SpeechAccentPhrase> Phrases)
{
    public static SpeechUtterance Empty { get; } = new(string.Empty, []);

    public bool HasContent => Phrases.Count > 0;
}

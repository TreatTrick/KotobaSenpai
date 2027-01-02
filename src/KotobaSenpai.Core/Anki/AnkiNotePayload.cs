using KotobaSenpai.Core.Speech;

namespace KotobaSenpai.Core.Anki;

/// <summary>Domain card draft captured from the active word or phrase lookup popup.</summary>
public sealed record AnkiCardDraft(
    string Word,
    string Reading = "",
    string PitchAccent = "",
    string Sentence = "",
    string Meaning = "",
    IReadOnlyList<string>? ExtraTags = null,
    SpeechUtterance? WordUtterance = null,
    SpeechUtterance? SentenceUtterance = null);

/// <summary>Screenshot image payload prepared for AnkiConnect <c>storeMediaFile</c>.</summary>
public sealed record AnkiScreenshotData(string FileName, string Base64Data);

/// <summary>AnkiConnect note payload ready to pass to <c>canAddNotes</c> or <c>addNote</c>.</summary>
public sealed record AnkiNotePayload(
    string DeckName,
    string ModelName,
    IReadOnlyDictionary<string, string> Fields,
    IReadOnlyList<string> Tags,
    bool AllowDuplicate = false);

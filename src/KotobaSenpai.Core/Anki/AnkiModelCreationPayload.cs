namespace KotobaSenpai.Core.Anki;

/// <summary>Single Anki card template entry for the AnkiConnect v6 createModel action.</summary>
public sealed record AnkiCardTemplateDefinition(string Name, string Front, string Back);

/// <summary>Payload for creating a note type via the AnkiConnect v6 createModel action.</summary>
public sealed record AnkiModelCreationPayload(
    string ModelName,
    IReadOnlyList<string> InOrderFields,
    string Css,
    IReadOnlyList<AnkiCardTemplateDefinition> CardTemplates,
    bool IsCloze = false);

namespace KotobaSenpai.Core.Anki;

/// <summary>Result of reconciling discovered Anki decks and note types against live user draft selections.</summary>
public sealed record AnkiSelectionMerge(
    string SelectedDeck,
    string SelectedModel,
    bool DeckChanged,
    bool ModelChanged);

/// <summary>Action to take for note type fields after a connection refresh completes.</summary>
public enum AnkiModelFieldsAction
{
    Clear,
    ApplyPrefetched,
    Reload,
}

/// <summary>Decision describing how to update model fields once deck/model discovery has been merged.</summary>
public sealed record AnkiModelFieldsPlan(
    AnkiModelFieldsAction Action,
    IReadOnlyList<string> Fields,
    string ModelToReload = "");

/// <summary>Snapshot of the eight editable Anki note field mappings.</summary>
public sealed record AnkiFieldMappings(
    string WordField,
    string ReadingField,
    string PitchField,
    string SentenceField,
    string MeaningField,
    string ScreenshotField,
    string WordAudioField = "",
    string SentenceAudioField = "");

/// <summary>Result of reconciling configured field mappings against discovered note type fields.</summary>
public sealed record AnkiFieldMappingResolution(
    AnkiFieldMappings Mappings,
    bool Changed);

/// <summary>Summary of active mapped fields and any names missing from the connected note type.</summary>
public sealed record AnkiFieldMappingHealth(
    int MappedCount,
    int TotalCount,
    IReadOnlyList<string> MissingFields)
{
    public bool HasMissingFields => MissingFields.Count > 0;
}

/// <summary>
/// Pure draft state, write-suppression batch scopes, and remote-discovery merge rules for
/// editing <see cref="AnkiConnectConfiguration"/> without presentation-layer dependencies.
/// </summary>
public sealed class AnkiConnectSettingsEditor
{
    private static readonly string[] WordAliases =
        ["Word", "Expression", "Vocab", "Vocabulary", "TargetWord", "Kanji", "Term", "Front"];

    private static readonly string[] ReadingAliases =
        ["Reading", "Kana", "Furigana", "Pronunciation", "Yomi", "WordReading"];

    private static readonly string[] PitchAliases =
        ["Pitch", "PitchAccent", "Pitch Accent", "Accent", "PitchPosition", "PitchNumber"];

    private static readonly string[] SentenceAliases =
        ["Sentence", "Context", "Example", "ExampleSentence", "MainSentence"];

    private static readonly string[] MeaningAliases =
        ["Meaning", "Glossary", "Definition", "Translation", "English", "Explanation", "Notes", "Back"];

    private static readonly string[] ScreenshotAliases =
        ["Picture", "Image", "Screenshot", "Snapshot", "Screen", "Photo", "Media"];

    private static readonly string[] SentenceAudioAliases =
        ["SentenceAudio", "Sentence Audio", "ExampleAudio", "ContextAudio"];

    private static readonly string[] WordAudioAliases =
        ["WordAudio", "Word Audio", "ExpressionAudio", "VocabAudio", "Audio", "Sound"];

    private int _selectionSyncDepth;
    private int _fieldSyncDepth;

    public AnkiConnectSettingsEditor(AnkiConnectConfiguration initial)
    {
        Draft = initial ?? throw new ArgumentNullException(nameof(initial));
    }

    public AnkiConnectConfiguration Draft { get; private set; }

    public bool IsSyncingSelections => _selectionSyncDepth > 0;

    public bool IsSyncingFields => _fieldSyncDepth > 0;

    /// <summary>Replaces the current draft with a committed configuration snapshot.</summary>
    public void Load(AnkiConnectConfiguration configuration)
        => Draft = configuration ?? throw new ArgumentNullException(nameof(configuration));

    /// <summary>Updates the draft using a pure transform function.</summary>
    public void UpdateDraft(Func<AnkiConnectConfiguration, AnkiConnectConfiguration> transform)
    {
        ArgumentNullException.ThrowIfNull(transform);
        Draft = transform(Draft);
    }

    /// <summary>
    /// Enters a nestable scope that suppresses selection writes triggered by bound list replacement.
    /// </summary>
    public IDisposable BeginSelectionSync()
    {
        _selectionSyncDepth++;
        return new Scope(() => _selectionSyncDepth--);
    }

    /// <summary>
    /// Enters a nestable scope that suppresses field mapping writes triggered by bound list replacement.
    /// </summary>
    public IDisposable BeginFieldSync()
    {
        _fieldSyncDepth++;
        return new Scope(() => _fieldSyncDepth--);
    }

    /// <summary>
    /// Chooses the note type whose fields should be prefetched during a connection test.
    /// Only auto-selects the first discovered note type when the user has not configured one.
    /// </summary>
    public static string ResolvePrefetchModel(string configuredModel, IReadOnlyList<string> discoveredModels)
    {
        ArgumentNullException.ThrowIfNull(discoveredModels);
        var candidate = string.IsNullOrWhiteSpace(configuredModel) && discoveredModels.Count > 0
            ? discoveredModels[0]
            : configuredModel;
        return discoveredModels.Contains(candidate, StringComparer.Ordinal) ? candidate : string.Empty;
    }

    /// <summary>
    /// Merges discovered decks and note types against the live draft so concurrent edits
    /// and explicitly configured missing names are preserved.
    /// </summary>
    public AnkiSelectionMerge MergeSelections(IReadOnlyList<string> discoveredDecks, IReadOnlyList<string> discoveredModels)
    {
        ArgumentNullException.ThrowIfNull(discoveredDecks);
        ArgumentNullException.ThrowIfNull(discoveredModels);

        var currentDeck = Draft.DeckName;
        var currentModel = Draft.ModelName;
        var selectedDeck = string.IsNullOrWhiteSpace(currentDeck) && discoveredDecks.Count > 0
            ? discoveredDecks[0]
            : currentDeck;
        var selectedModel = string.IsNullOrWhiteSpace(currentModel) && discoveredModels.Count > 0
            ? discoveredModels[0]
            : currentModel;

        return new AnkiSelectionMerge(
            selectedDeck,
            selectedModel,
            DeckChanged: !string.Equals(currentDeck, selectedDeck, StringComparison.Ordinal),
            ModelChanged: !string.Equals(currentModel, selectedModel, StringComparison.Ordinal));
    }

    /// <summary>
    /// Determines whether to apply prefetched fields, reload fields for a concurrently edited note type,
    /// or clear fields when the selected note type is missing or prefetching failed.
    /// </summary>
    public static AnkiModelFieldsPlan PlanModelFields(
        string selectedModel,
        string prefetchedModel,
        IReadOnlyList<string> availableModels,
        AnkiConnectResult<IReadOnlyList<string>>? prefetchedFields)
    {
        ArgumentNullException.ThrowIfNull(availableModels);

        if (string.Equals(selectedModel, prefetchedModel, StringComparison.Ordinal))
        {
            return prefetchedFields is { IsSuccess: true } okFields
                ? new AnkiModelFieldsPlan(AnkiModelFieldsAction.ApplyPrefetched, okFields.Value ?? [])
                : new AnkiModelFieldsPlan(AnkiModelFieldsAction.Clear, []);
        }

        if (!string.IsNullOrWhiteSpace(selectedModel)
            && availableModels.Contains(selectedModel, StringComparer.Ordinal))
        {
            return new AnkiModelFieldsPlan(AnkiModelFieldsAction.Reload, [], selectedModel);
        }

        return new AnkiModelFieldsPlan(AnkiModelFieldsAction.Clear, []);
    }

    /// <summary>
    /// Computes smart default mappings for the given note type fields, handling two-field
    /// Basic-style (Front/Back) models and multi-field Japanese models heuristically.
    /// </summary>
    public static AnkiFieldMappings AutoMapFields(IReadOnlyList<string> modelFields)
    {
        ArgumentNullException.ThrowIfNull(modelFields);
        if (modelFields.Count == 0)
            return new AnkiFieldMappings(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);

        if (TryGetBasicFrontBack(modelFields, out var front, out var back))
            return new AnkiFieldMappings(front, back, back, front, back, front);

        var word = FindBestMatch(modelFields, WordAliases);
        if (string.IsNullOrEmpty(word))
            word = modelFields[0];

        var sentenceAudio = FindBestMatch(modelFields, SentenceAudioAliases);
        var wordAudio = FindBestMatch(modelFields, WordAudioAliases, excludeField: sentenceAudio);

        return new AnkiFieldMappings(
            word,
            FindBestMatch(modelFields, ReadingAliases),
            FindBestMatch(modelFields, PitchAliases),
            FindBestMatch(modelFields, SentenceAliases),
            FindBestMatch(modelFields, MeaningAliases),
            FindBestMatch(modelFields, ScreenshotAliases),
            wordAudio,
            sentenceAudio);
    }

    /// <summary>
    /// Reconciles configured field mappings against discovered note type fields.
    /// Preserves all mappings when <paramref name="modelFields"/> is empty.
    /// When <paramref name="replaceStaleFields"/> is true (note type switch), invalid mappings
    /// are cleared or remapped using <see cref="AutoMapFields"/> while valid ones are preserved.
    /// When false (initial connect or refresh), existing mappings are preserved unless all slots are blank.
    /// </summary>
    public AnkiFieldMappingResolution ReconcileFieldMappings(IReadOnlyList<string> modelFields, bool replaceStaleFields)
    {
        ArgumentNullException.ThrowIfNull(modelFields);

        var current = new AnkiFieldMappings(
            Draft.WordField,
            Draft.ReadingField,
            Draft.PitchField,
            Draft.SentenceField,
            Draft.MeaningField,
            Draft.ScreenshotField,
            Draft.WordAudioField,
            Draft.SentenceAudioField);

        if (modelFields.Count == 0)
            return new AnkiFieldMappingResolution(current, Changed: false);

        var suggested = AutoMapFields(modelFields);
        AnkiFieldMappings updated;

        if (replaceStaleFields)
        {
            var available = new HashSet<string>(modelFields, StringComparer.Ordinal);
            updated = new AnkiFieldMappings(
                ResolveSwitchedSlot(current.WordField, suggested.WordField, available),
                ResolveSwitchedSlot(current.ReadingField, suggested.ReadingField, available),
                ResolveSwitchedSlot(current.PitchField, suggested.PitchField, available),
                ResolveSwitchedSlot(current.SentenceField, suggested.SentenceField, available),
                ResolveSwitchedSlot(current.MeaningField, suggested.MeaningField, available),
                ResolveSwitchedSlot(current.ScreenshotField, suggested.ScreenshotField, available),
                ResolveSwitchedSlot(current.WordAudioField, suggested.WordAudioField, available),
                ResolveSwitchedSlot(current.SentenceAudioField, suggested.SentenceAudioField, available));
        }
        else if (!Draft.HasAnyFieldMapping)
        {
            updated = suggested;
        }
        else
        {
            updated = string.IsNullOrWhiteSpace(current.WordField)
                ? current with { WordField = suggested.WordField }
                : current;
        }

        return new AnkiFieldMappingResolution(updated, Changed: updated != current);
    }

    /// <summary>
    /// Evaluates active mapped field count and any mapped field names missing from the connected note type.
    /// ScreenshotField is ignored when <see cref="AnkiConnectConfiguration.IncludeScreenshot"/> is false.
    /// </summary>
    public AnkiFieldMappingHealth EvaluateFieldMappingHealth(IReadOnlyList<string> modelFields, bool isConnected)
    {
        ArgumentNullException.ThrowIfNull(modelFields);

        List<string> activeSlots =
        [
            Draft.WordField,
            Draft.ReadingField,
            Draft.PitchField,
            Draft.SentenceField,
            Draft.MeaningField,
        ];

        if (Draft.IncludeScreenshot)
            activeSlots.Add(Draft.ScreenshotField);

        activeSlots.Add(Draft.WordAudioField);
        activeSlots.Add(Draft.SentenceAudioField);

        var mappedCount = 0;
        foreach (var value in activeSlots)
        {
            if (!string.IsNullOrWhiteSpace(value))
                mappedCount++;
        }

        if (!isConnected || modelFields.Count == 0)
            return new AnkiFieldMappingHealth(mappedCount, activeSlots.Count, []);

        var available = new HashSet<string>(modelFields, StringComparer.Ordinal);
        var missing = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var rawValue in activeSlots)
        {
            var value = rawValue.Trim();
            if (value.Length == 0 || available.Contains(value) || !seen.Add(value))
                continue;
            missing.Add(value);
        }

        return new AnkiFieldMappingHealth(mappedCount, activeSlots.Count, missing);
    }

    private static string ResolveSwitchedSlot(string currentValue, string suggestedValue, HashSet<string> available)
    {
        var trimmed = currentValue.Trim();
        return trimmed.Length > 0 && available.Contains(trimmed) ? trimmed : suggestedValue;
    }

    private static bool TryGetBasicFrontBack(IReadOnlyList<string> modelFields, out string front, out string back)
    {
        front = string.Empty;
        back = string.Empty;

        if (modelFields.Count != 2)
            return false;

        foreach (var field in modelFields)
        {
            if (string.Equals(field, "Front", StringComparison.OrdinalIgnoreCase))
                front = field;
            else if (string.Equals(field, "Back", StringComparison.OrdinalIgnoreCase))
                back = field;
        }

        return front.Length > 0 && back.Length > 0;
    }

    private static string FindBestMatch(IReadOnlyList<string> modelFields, string[] aliases, string? excludeField = null)
    {
        // Pass 1: exact case-insensitive match in alias priority order.
        foreach (var alias in aliases)
        {
            foreach (var field in modelFields)
            {
                if (IsExcluded(field, excludeField))
                    continue;
                if (string.Equals(field, alias, StringComparison.OrdinalIgnoreCase))
                    return field;
            }
        }

        // Pass 2: separator-normalized exact match (ignoring spaces, underscores, and hyphens).
        foreach (var alias in aliases)
        {
            var normalizedAlias = NormalizeFieldToken(alias);
            foreach (var field in modelFields)
            {
                if (IsExcluded(field, excludeField))
                    continue;
                if (string.Equals(NormalizeFieldToken(field), normalizedAlias, StringComparison.Ordinal))
                    return field;
            }
        }

        // Pass 3: separator-normalized substring fallback in alias priority order.
        foreach (var alias in aliases)
        {
            var normalizedAlias = NormalizeFieldToken(alias);
            if (normalizedAlias.Length < 4)
                continue;

            foreach (var field in modelFields)
            {
                if (IsExcluded(field, excludeField))
                    continue;
                if (NormalizeFieldToken(field).Contains(normalizedAlias, StringComparison.Ordinal))
                    return field;
            }
        }

        return string.Empty;
    }

    private static bool IsExcluded(string field, string? excludeField)
        => !string.IsNullOrEmpty(excludeField) && string.Equals(field, excludeField, StringComparison.Ordinal);

    private static string NormalizeFieldToken(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return string.Empty;

        var buffer = new char[raw.Length];
        var length = 0;
        foreach (var ch in raw)
        {
            if (ch is ' ' or '_' or '-' or '\t')
                continue;
            buffer[length++] = char.ToLowerInvariant(ch);
        }

        return new string(buffer, 0, length);
    }

    private sealed class Scope(Action onDispose) : IDisposable
    {
        private Action? _onDispose = onDispose;

        public void Dispose()
            => Interlocked.Exchange(ref _onDispose, null)?.Invoke();
    }
}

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

/// <summary>
/// Pure draft state, write-suppression batch scopes, and remote-discovery merge rules for
/// editing <see cref="AnkiConnectConfiguration"/> without presentation-layer dependencies.
/// </summary>
public sealed class AnkiConnectSettingsEditor
{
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
    /// Returns the field name to auto-select for WordField when requested and no WordField is configured yet.
    /// </summary>
    public string? ResolveAutoWordField(IReadOnlyList<string> fields, bool autoSelectWordField)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (autoSelectWordField && string.IsNullOrWhiteSpace(Draft.WordField) && fields.Count > 0)
            return fields[0];
        return null;
    }

    private sealed class Scope(Action onDispose) : IDisposable
    {
        private Action? _onDispose = onDispose;

        public void Dispose()
            => Interlocked.Exchange(ref _onDispose, null)?.Invoke();
    }
}

using KotobaSenpai.Core.Anki;

namespace KotobaSenpai.Core.Tests.Anki;

public sealed class AnkiConnectSettingsEditorTests
{
    [Fact]
    public void ResolvePrefetchModel_auto_selects_first_only_when_unconfigured_and_present()
    {
        Assert.Equal("Basic", AnkiConnectSettingsEditor.ResolvePrefetchModel(string.Empty, ["Basic", "Kaishi"]));
        Assert.Equal("Kaishi", AnkiConnectSettingsEditor.ResolvePrefetchModel("Kaishi", ["Basic", "Kaishi"]));
        Assert.Equal(string.Empty, AnkiConnectSettingsEditor.ResolvePrefetchModel("Missing", ["Basic", "Kaishi"]));
        Assert.Equal(string.Empty, AnkiConnectSettingsEditor.ResolvePrefetchModel(string.Empty, []));
    }

    [Fact]
    public void MergeSelections_auto_selects_when_blank_and_preserves_existing_or_missing_choices()
    {
        var editor = new AnkiConnectSettingsEditor(new AnkiConnectConfiguration());

        var initial = editor.MergeSelections(["Default", "Mining"], ["Basic", "Kaishi"]);
        Assert.Equal("Default", initial.SelectedDeck);
        Assert.Equal("Basic", initial.SelectedModel);
        Assert.True(initial.DeckChanged);
        Assert.True(initial.ModelChanged);

        editor.UpdateDraft(d => d with { DeckName = "CustomMissing", ModelName = "MissingModel" });
        var preserved = editor.MergeSelections(["Default", "Mining"], ["Basic", "Kaishi"]);
        Assert.Equal("CustomMissing", preserved.SelectedDeck);
        Assert.Equal("MissingModel", preserved.SelectedModel);
        Assert.False(preserved.DeckChanged);
        Assert.False(preserved.ModelChanged);
    }

    [Fact]
    public void PlanModelFields_handles_apply_reload_and_clear_outcomes()
    {
        var prefetched = AnkiConnectResult<IReadOnlyList<string>>.Success(["Front", "Back"]);

        var apply = AnkiConnectSettingsEditor.PlanModelFields("Basic", "Basic", ["Basic", "Kaishi"], prefetched);
        Assert.Equal(AnkiModelFieldsAction.ApplyPrefetched, apply.Action);
        Assert.Equal(["Front", "Back"], apply.Fields);

        var reload = AnkiConnectSettingsEditor.PlanModelFields("Kaishi", "Basic", ["Basic", "Kaishi"], prefetched);
        Assert.Equal(AnkiModelFieldsAction.Reload, reload.Action);
        Assert.Equal("Kaishi", reload.ModelToReload);

        var removed = AnkiConnectSettingsEditor.PlanModelFields("Kaishi", "Basic", ["Basic"], prefetched);
        Assert.Equal(AnkiModelFieldsAction.Clear, removed.Action);

        var failed = AnkiConnectSettingsEditor.PlanModelFields(
            "Basic",
            "Basic",
            ["Basic"],
            AnkiConnectResult<IReadOnlyList<string>>.Failure(AnkiErrorCode.ApiError, "fail"));
        Assert.Equal(AnkiModelFieldsAction.Clear, failed.Action);
    }

    [Fact]
    public void Sync_scopes_support_nesting_and_idempotent_disposal()
    {
        var editor = new AnkiConnectSettingsEditor(new AnkiConnectConfiguration());
        Assert.False(editor.IsSyncingSelections);
        Assert.False(editor.IsSyncingFields);

        var outer = editor.BeginSelectionSync();
        var inner = editor.BeginSelectionSync();
        Assert.True(editor.IsSyncingSelections);

        outer.Dispose();
        outer.Dispose();
        Assert.True(editor.IsSyncingSelections);

        inner.Dispose();
        Assert.False(editor.IsSyncingSelections);

        using (editor.BeginFieldSync())
            Assert.True(editor.IsSyncingFields);
        Assert.False(editor.IsSyncingFields);
    }

    [Fact]
    public void ResolveAutoWordField_only_populates_when_blank_and_requested()
    {
        var editor = new AnkiConnectSettingsEditor(new AnkiConnectConfiguration());

        Assert.Equal("Expression", editor.ResolveAutoWordField(["Expression", "Reading"], autoSelectWordField: true));
        Assert.Null(editor.ResolveAutoWordField(["Expression", "Reading"], autoSelectWordField: false));
        Assert.Null(editor.ResolveAutoWordField([], autoSelectWordField: true));

        editor.UpdateDraft(d => d with { WordField = "Front" });
        Assert.Null(editor.ResolveAutoWordField(["Expression", "Reading"], autoSelectWordField: true));
    }

    [Fact]
    public void AutoMapFields_maps_Basic_two_field_models_and_preserves_casing()
    {
        var standard = AnkiConnectSettingsEditor.AutoMapFields(["Front", "Back"]);
        Assert.Equal("Front", standard.WordField);
        Assert.Equal("Back", standard.ReadingField);
        Assert.Equal("Back", standard.PitchField);
        Assert.Equal("Front", standard.SentenceField);
        Assert.Equal("Back", standard.MeaningField);
        Assert.Equal("Front", standard.ScreenshotField);

        var lowerReversed = AnkiConnectSettingsEditor.AutoMapFields(["back", "front"]);
        Assert.Equal("front", lowerReversed.WordField);
        Assert.Equal("back", lowerReversed.ReadingField);
        Assert.Equal("back", lowerReversed.PitchField);
        Assert.Equal("front", lowerReversed.SentenceField);
        Assert.Equal("back", lowerReversed.MeaningField);
        Assert.Equal("front", lowerReversed.ScreenshotField);
    }

    [Fact]
    public void AutoMapFields_matches_Japanese_aliases_template_and_fallback()
    {
        var japanese = AnkiConnectSettingsEditor.AutoMapFields(
            ["Expression", "Kana", "PitchAccent", "Context", "Glossary", "Image"]);
        Assert.Equal("Expression", japanese.WordField);
        Assert.Equal("Kana", japanese.ReadingField);
        Assert.Equal("PitchAccent", japanese.PitchField);
        Assert.Equal("Context", japanese.SentenceField);
        Assert.Equal("Glossary", japanese.MeaningField);
        Assert.Equal("Image", japanese.ScreenshotField);

        var recommended = AnkiConnectSettingsEditor.AutoMapFields(KotobaSenpaiAnkiTemplate.Fields);
        Assert.Equal("Word", recommended.WordField);
        Assert.Equal("Reading", recommended.ReadingField);
        Assert.Equal("Pitch", recommended.PitchField);
        Assert.Equal("Sentence", recommended.SentenceField);
        Assert.Equal("Meaning", recommended.MeaningField);
        Assert.Equal("Picture", recommended.ScreenshotField);

        var normalized = AnkiConnectSettingsEditor.AutoMapFields(
            ["Target_Word", "Word_Reading", "Pitch Accent", "Example-Sentence", "English_Definition", "Card Screenshot"]);
        Assert.Equal("Target_Word", normalized.WordField);
        Assert.Equal("Word_Reading", normalized.ReadingField);
        Assert.Equal("Pitch Accent", normalized.PitchField);
        Assert.Equal("Example-Sentence", normalized.SentenceField);
        Assert.Equal("English_Definition", normalized.MeaningField);
        Assert.Equal("Card Screenshot", normalized.ScreenshotField);

        var unknown = AnkiConnectSettingsEditor.AutoMapFields(["FieldA", "FieldB", "FieldC"]);
        Assert.Equal("FieldA", unknown.WordField);
        Assert.Equal(string.Empty, unknown.ReadingField);
        Assert.Equal(string.Empty, unknown.PitchField);
        Assert.Equal(string.Empty, unknown.SentenceField);
        Assert.Equal(string.Empty, unknown.MeaningField);
        Assert.Equal(string.Empty, unknown.ScreenshotField);
    }

    [Fact]
    public void ReconcileFieldMappings_switches_cleanly_preserves_valid_and_keeps_mappings_when_empty()
    {
        // Fresh setup auto-maps all six fields for Basic.
        var fresh = new AnkiConnectSettingsEditor(new AnkiConnectConfiguration());
        var freshBasic = fresh.ReconcileFieldMappings(["Front", "Back"], replaceStaleFields: false);
        Assert.True(freshBasic.Changed);
        Assert.Equal("Front", freshBasic.Mappings.WordField);
        Assert.Equal("Back", freshBasic.Mappings.MeaningField);

        // Switching from Basic to ArchiveModel clears unmatched slots and remaps Word/Reading.
        var switching = new AnkiConnectSettingsEditor(new AnkiConnectConfiguration
        {
            WordField = "Front",
            ReadingField = "Back",
            SentenceField = "Front",
            MeaningField = "Back",
            PitchField = "Back",
            ScreenshotField = "Front",
        });
        var toArchive = switching.ReconcileFieldMappings(["Expression", "Reading"], replaceStaleFields: true);
        Assert.True(toArchive.Changed);
        Assert.Equal("Expression", toArchive.Mappings.WordField);
        Assert.Equal("Reading", toArchive.Mappings.ReadingField);
        Assert.Equal(string.Empty, toArchive.Mappings.PitchField);
        Assert.Equal(string.Empty, toArchive.Mappings.SentenceField);
        Assert.Equal(string.Empty, toArchive.Mappings.MeaningField);
        Assert.Equal(string.Empty, toArchive.Mappings.ScreenshotField);

        // Switching from Japanese model to Basic replaces incompatible fields.
        var toBasic = new AnkiConnectSettingsEditor(new AnkiConnectConfiguration
        {
            WordField = "Expression",
            ReadingField = "Reading",
        }).ReconcileFieldMappings(["Front", "Back"], replaceStaleFields: true);
        Assert.True(toBasic.Changed);
        Assert.Equal("Front", toBasic.Mappings.WordField);
        Assert.Equal("Back", toBasic.Mappings.ReadingField);
        Assert.Equal("Back", toBasic.Mappings.PitchField);
        Assert.Equal("Front", toBasic.Mappings.SentenceField);
        Assert.Equal("Back", toBasic.Mappings.MeaningField);
        Assert.Equal("Front", toBasic.Mappings.ScreenshotField);

        // Overlapping valid fields are preserved; stale MeaningField is remapped heuristically.
        var overlap = new AnkiConnectSettingsEditor(new AnkiConnectConfiguration
        {
            WordField = "Word",
            ReadingField = "Reading",
            MeaningField = "OldNotes",
        }).ReconcileFieldMappings(["Word", "Reading", "Definition"], replaceStaleFields: true);
        Assert.True(overlap.Changed);
        Assert.Equal("Word", overlap.Mappings.WordField);
        Assert.Equal("Reading", overlap.Mappings.ReadingField);
        Assert.Equal("Definition", overlap.Mappings.MeaningField);

        // Empty modelFields (disconnect / invalidation) preserves all mappings unchanged.
        var disconnected = switching.ReconcileFieldMappings([], replaceStaleFields: true);
        Assert.False(disconnected.Changed);
        Assert.Equal("Front", disconnected.Mappings.WordField);
        Assert.Equal("Back", disconnected.Mappings.ReadingField);

        // Refresh (replaceStaleFields: false) preserves existing missing mappings so warnings surface.
        var refresh = new AnkiConnectSettingsEditor(new AnkiConnectConfiguration
        {
            WordField = "LegacyWord",
            ReadingField = "Reading",
        }).ReconcileFieldMappings(["Word", "Reading"], replaceStaleFields: false);
        Assert.False(refresh.Changed);
        Assert.Equal("LegacyWord", refresh.Mappings.WordField);
    }

    [Fact]
    public void EvaluateFieldMappingHealth_counts_active_slots_and_detects_missing_fields()
    {
        var editor = new AnkiConnectSettingsEditor(new AnkiConnectConfiguration
        {
            WordField = "Word",
            ReadingField = "MissingReading",
            PitchField = "",
            SentenceField = "Sentence",
            MeaningField = "MissingMeaning",
            ScreenshotField = "MissingPicture",
            IncludeScreenshot = true,
        });

        var connected = editor.EvaluateFieldMappingHealth(["Word", "Sentence"], isConnected: true);
        Assert.Equal(5, connected.MappedCount);
        Assert.Equal(6, connected.TotalCount);
        Assert.True(connected.HasMissingFields);
        Assert.Equal(["MissingReading", "MissingMeaning", "MissingPicture"], connected.MissingFields);

        // Disconnected clears missing-field warnings while keeping the mapped count.
        var disconnected = editor.EvaluateFieldMappingHealth(["Word", "Sentence"], isConnected: false);
        Assert.Equal(5, disconnected.MappedCount);
        Assert.Equal(6, disconnected.TotalCount);
        Assert.False(disconnected.HasMissingFields);
        Assert.Empty(disconnected.MissingFields);

        // Turning IncludeScreenshot off reduces total to 5 and ignores MissingPicture.
        editor.UpdateDraft(d => d with { IncludeScreenshot = false });
        var noScreenshot = editor.EvaluateFieldMappingHealth(["Word", "Sentence"], isConnected: true);
        Assert.Equal(4, noScreenshot.MappedCount);
        Assert.Equal(5, noScreenshot.TotalCount);
        Assert.True(noScreenshot.HasMissingFields);
        Assert.Equal(["MissingReading", "MissingMeaning"], noScreenshot.MissingFields);
    }
}

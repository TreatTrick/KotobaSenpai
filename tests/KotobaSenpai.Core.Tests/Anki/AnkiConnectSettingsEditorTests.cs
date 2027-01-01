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
}

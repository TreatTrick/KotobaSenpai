using System.Globalization;
using System.IO;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Resources;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Settings;

namespace KotobaSenpai.App.Tests;

public sealed class AnkiConnectSettingsViewModelTests
{
    [Fact]
    public async Task TestConnectionAsync_loads_decks_models_fields_and_preserves_existing_missing_selection()
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        var client = new StubAnkiClient();
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        using var vm = new AnkiConnectSettingsViewModel(prefs, client, localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger, _ => { });

        await vm.TestConnectionCommand.ExecuteAsync(null);

        Assert.True(vm.IsConnected);
        Assert.Equal(["Default", "Mining"], vm.Decks);
        Assert.Equal(["Basic", "Kaishi"], vm.Models);
        Assert.Equal("Default", vm.DeckName);
        Assert.Equal("Basic", vm.ModelName);
        Assert.Equal(["Front", "Back"], vm.ModelFields);
        Assert.Equal("Front", vm.WordField);
        Assert.Equal(localizer.Get(ResourceKeys.Anki_Status_Connected, 6), vm.ConnectionStatus);

        // If the user explicitly configured a deck/model missing on the server, keep the name and clear fields.
        vm.DeckName = "CustomMissing";
        vm.ModelName = "MissingModel";
        await vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.Equal("CustomMissing", vm.DeckName);
        Assert.Equal("MissingModel", vm.ModelName);
        Assert.Empty(vm.ModelFields);
    }

    [Fact]
    public async Task TestConnectionAsync_rejects_protocol_below_6_and_clears_stale_fields()
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        var client = new StubAnkiClient();
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        using var vm = new AnkiConnectSettingsViewModel(prefs, client, localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger, _ => { });

        await vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.NotEmpty(vm.ModelFields);

        client.VersionResult = AnkiConnectResult<int>.Success(5);
        await vm.TestConnectionCommand.ExecuteAsync(null);

        Assert.False(vm.IsConnected);
        Assert.Empty(vm.ModelFields);
        Assert.Equal(localizer.Get(ResourceKeys.Anki_Status_AddOnMissing), vm.ConnectionStatus);
    }

    [Theory]
    [InlineData(AnkiErrorCode.InvalidApiKey, ResourceKeys.Anki_Status_InvalidApiKey)]
    [InlineData(AnkiErrorCode.AddOnMissing, ResourceKeys.Anki_Status_AddOnMissing)]
    [InlineData(AnkiErrorCode.ConnectionRefused, ResourceKeys.Anki_Status_ConnectionFailed)]
    public async Task TestConnectionAsync_maps_error_codes_and_clears_fields(AnkiErrorCode errorCode, string expectedKey)
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        var client = new StubAnkiClient { VersionResult = AnkiConnectResult<int>.Failure(errorCode, "fail") };
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        using var vm = new AnkiConnectSettingsViewModel(prefs, client, localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger, _ => { });

        await vm.TestConnectionCommand.ExecuteAsync(null);

        Assert.False(vm.IsConnected);
        Assert.Empty(vm.ModelFields);
        Assert.Equal(localizer.Get(expectedKey), vm.ConnectionStatus);
    }

    [Fact]
    public async Task ModelName_switch_cancels_previous_fetch_prevents_stale_overwrite_and_clears_on_failure()
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        var firstCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstGate = new TaskCompletionSource<AnkiConnectResult<IReadOnlyList<string>>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var callCount = 0;

        var client = new StubAnkiClient
        {
            ModelNames = ["Basic", "Kaishi", "Broken"],
            FieldsHandler = async (model, ct) =>
            {
                if (model == "Basic" && callCount++ == 0)
                    return AnkiConnectResult<IReadOnlyList<string>>.Success(["Front", "Back"]);
                if (model == "Kaishi")
                {
                    ct.Register(() => firstCancelled.TrySetResult());
                    return await firstGate.Task;
                }
                if (model == "Broken")
                    return AnkiConnectResult<IReadOnlyList<string>>.Failure(AnkiErrorCode.ApiError, "boom");
                return AnkiConnectResult<IReadOnlyList<string>>.Success(["Expr", "Meaning"]);
            },
        };

        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        using var vm = new AnkiConnectSettingsViewModel(prefs, client, localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger, _ => { });

        await vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.Equal(["Front", "Back"], vm.ModelFields);

        // Start a slow fetch for Kaishi, then immediately switch back to Basic.
        vm.ModelName = "Kaishi";
        vm.ModelName = "Basic";
        await firstCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        firstGate.TrySetResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["StaleField"]));
        await Task.Delay(50);
        Assert.Equal(["Expr", "Meaning"], vm.ModelFields);

        // Switching to a model whose field fetch fails clears ModelFields.
        vm.ModelName = "Broken";
        await Task.Delay(50);
        Assert.Empty(vm.ModelFields);
    }

    [Fact]
    public void SaveCurrent_surfaces_IOException_via_SaveError_and_reverts_to_committed_state()
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        using var vm = new AnkiConnectSettingsViewModel(prefs, new StubAnkiClient(), localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger, _ => { });

        settings.ThrowOnWrite = true;
        vm.Enabled = true;

        Assert.False(vm.Enabled);
        Assert.Equal(localizer.Get(ResourceKeys.Anki_Error_SaveFailed), vm.SaveError);

        settings.ThrowOnWrite = false;
        vm.Enabled = true;
        Assert.True(vm.Enabled);
        Assert.Empty(vm.SaveError);
    }

    [Fact]
    public void CopyAddOnCode_RefreshLanguage_and_Dispose_behave_cleanly()
    {
        string? copied = null;
        var shouldThrow = false;
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new CultureInfo("en"));
        var vm = new AnkiConnectSettingsViewModel(prefs, new StubAnkiClient(), localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger,
            text =>
            {
                if (shouldThrow) throw new InvalidOperationException("clipboard locked");
                copied = text;
            });

        vm.CopyAddOnCodeCommand.Execute(null);
        Assert.Equal(AnkiConnectConfiguration.AddOnCode, copied);
        var englishStatus = vm.CopyCodeStatus;
        Assert.Contains(AnkiConnectConfiguration.AddOnCode, englishStatus, StringComparison.Ordinal);

        localizer.ApplyCulture(new CultureInfo("zh-CN"));
        vm.RefreshLanguage();
        Assert.NotEqual(englishStatus, vm.CopyCodeStatus);

        shouldThrow = true;
        vm.CopyAddOnCodeCommand.Execute(null);
        Assert.Equal(localizer.Get(ResourceKeys.Anki_CodeCopyFailed), vm.CopyCodeStatus);

        vm.Dispose();
        // Double dispose must be safe.
        vm.Dispose();
    }

    private sealed class StubAnkiClient : IAnkiConnectClient
    {
        public AnkiConnectResult<int> VersionResult { get; set; } = AnkiConnectResult<int>.Success(6);
        public IReadOnlyList<string> ModelNames { get; set; } = ["Basic", "Kaishi"];
        public Func<string, CancellationToken, Task<AnkiConnectResult<IReadOnlyList<string>>>>? FieldsHandler { get; set; }

        public Task<AnkiConnectResult<int>> GetVersionAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(VersionResult);

        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetDeckNamesAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Default", "Mining"]));

        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetModelNamesAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(ModelNames));

        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetModelFieldNamesAsync(AnkiConnectEndpoint endpoint, string modelName, CancellationToken cancellationToken = default)
            => FieldsHandler is not null
                ? FieldsHandler(modelName, cancellationToken)
                : Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Front", "Back"]));

        public Task<AnkiConnectResult<string>> StoreMediaFileAsync(AnkiConnectEndpoint endpoint, string filename, string base64Data, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<string>.Success(filename));

        public Task<AnkiConnectResult<IReadOnlyList<bool>>> CanAddNotesAsync(AnkiConnectEndpoint endpoint, IReadOnlyList<AnkiNotePayload> notes, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<bool>>.Success(notes.Select(_ => true).ToArray()));

        public Task<AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>> CanAddNotesWithErrorDetailAsync(AnkiConnectEndpoint endpoint, IReadOnlyList<AnkiNotePayload> notes, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success(notes.Select(_ => new CanAddNoteDetail(true)).ToArray()));

        public Task<AnkiConnectResult<long>> AddNoteAsync(AnkiConnectEndpoint endpoint, AnkiNotePayload note, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<long>.Success(1));
    }

    private sealed class DictionarySettings : ISettingsService
    {
        private readonly Dictionary<string, string?> _values = new(StringComparer.Ordinal);
        public bool ThrowOnWrite { get; set; }

        public string? GetValue(string key) => _values.GetValueOrDefault(key);

        public void SetValue(string key, string? value)
        {
            if (ThrowOnWrite)
                throw new IOException("disk full");
            if (value is null)
                _values.Remove(key);
            else
                _values[key] = value;
        }

        public IReadOnlyDictionary<string, string?> GetSnapshot(IEnumerable<string> keys)
            => keys.ToDictionary(key => key, key => _values.GetValueOrDefault(key), StringComparer.Ordinal);

        public bool TryUpdate(IReadOnlyDictionary<string, string?> expected, IReadOnlyDictionary<string, string?> changes)
        {
            if (ThrowOnWrite)
                throw new IOException("disk full");
            foreach (var (key, value) in changes)
            {
                if (value is null)
                    _values.Remove(key);
                else
                    _values[key] = value;
            }
            return true;
        }
    }
}

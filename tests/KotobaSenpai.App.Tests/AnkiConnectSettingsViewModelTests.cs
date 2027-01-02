using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Resources;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Speech;
using KotobaSenpai.Core.Threading;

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
        using var vm = new AnkiConnectSettingsViewModel(prefs, client, new FakeSpeechSynthesizer(), localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger, _ => { });

        await vm.TestConnectionCommand.ExecuteAsync(null);

        Assert.True(vm.IsConnected);
        Assert.Equal(["Default", "Mining"], vm.Decks);
        Assert.Equal(["Basic", "Kaishi"], vm.Models);
        Assert.Equal("Default", vm.DeckName);
        Assert.Equal("Basic", vm.ModelName);
        Assert.Equal(["Front", "Back"], vm.ModelFields);
        Assert.Equal("Front", vm.WordField);
        Assert.Equal("Back", vm.ReadingField);
        Assert.Equal("Back", vm.PitchField);
        Assert.Equal("Front", vm.SentenceField);
        Assert.Equal("Back", vm.MeaningField);
        Assert.Equal("Front", vm.ScreenshotField);
        Assert.Equal(localizer.Get(ResourceKeys.Anki_FieldMappingSummary, 6, 8), vm.FieldMappingSummary);
        Assert.False(vm.HasMissingMappedFields);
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
        using var vm = new AnkiConnectSettingsViewModel(prefs, client, new FakeSpeechSynthesizer(), localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger, _ => { });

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
        using var vm = new AnkiConnectSettingsViewModel(prefs, client, new FakeSpeechSynthesizer(), localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger, _ => { });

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
        var secondCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var brokenCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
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
                {
                    brokenCompleted.TrySetResult();
                    return AnkiConnectResult<IReadOnlyList<string>>.Failure(AnkiErrorCode.ApiError, "boom");
                }
                secondCompleted.TrySetResult();
                return AnkiConnectResult<IReadOnlyList<string>>.Success(["Expr", "Meaning"]);
            },
        };

        var ui = new QueuedUiThread();
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        using var vm = new AnkiConnectSettingsViewModel(prefs, client, new FakeSpeechSynthesizer(), localizer, ui, ViewModelDependencies.Logger, _ => { });

        await vm.TestConnectionCommand.ExecuteAsync(null);
        ui.Flush();
        Assert.Equal(["Front", "Back"], vm.ModelFields);

        // Start a slow fetch for Kaishi, then immediately switch back to Basic.
        vm.ModelName = "Kaishi";
        vm.ModelName = "Basic";
        await firstCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await secondCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Complete the cancelled Kaishi call with stale data before flushing UI callbacks.
        firstGate.TrySetResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["StaleField"]));
        ui.Flush();
        Assert.Equal(["Expr", "Meaning"], vm.ModelFields);

        // Switching to a model whose field fetch fails clears ModelFields.
        vm.ModelName = "Broken";
        await brokenCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Flush();
        Assert.Empty(vm.ModelFields);
    }

    [Fact]
    public async Task Queued_ui_thread_applies_TestConnectionAsync_success_and_LoadModelFieldsAsync_after_finally()
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        var modelLoaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new StubAnkiClient
        {
            ModelNames = ["Basic", "Kaishi"],
            FieldsHandler = (model, _) =>
            {
                if (model == "Kaishi")
                    modelLoaded.TrySetResult();
                return Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(
                    model == "Kaishi" ? ["Expression", "Reading"] : ["Front", "Back"]));
            },
        };
        var ui = new QueuedUiThread();
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        using var vm = new AnkiConnectSettingsViewModel(prefs, client, new FakeSpeechSynthesizer(), localizer, ui, ViewModelDependencies.Logger, _ => { });

        // TestConnectionAsync finishes its finally block before queued WPF BeginInvoke callbacks execute.
        await vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.True(vm.IsBusy);
        Assert.False(vm.IsConnected);
        Assert.Empty(vm.Decks);

        ui.Flush();
        Assert.False(vm.IsBusy);
        Assert.True(vm.CanTestConnection);
        Assert.True(vm.IsConnected);
        Assert.Equal(["Default", "Mining"], vm.Decks);
        Assert.Equal(["Basic", "Kaishi"], vm.Models);
        Assert.Equal(["Front", "Back"], vm.ModelFields);
        Assert.Equal("Front", vm.WordField);
        Assert.Equal("Back", vm.ReadingField);
        Assert.Equal("Back", vm.PitchField);
        Assert.Equal("Front", vm.SentenceField);
        Assert.Equal("Back", vm.MeaningField);
        Assert.Equal("Front", vm.ScreenshotField);
        Assert.Equal(localizer.Get(ResourceKeys.Anki_FieldMappingSummary, 6, 8), vm.FieldMappingSummary);
        Assert.False(vm.HasMissingMappedFields);
        Assert.Equal(localizer.Get(ResourceKeys.Anki_Status_Connected, 6), vm.ConnectionStatus);

        // LoadModelFieldsAsync also finishes its finally block before queued callbacks execute.
        vm.WordField = string.Empty;
        vm.ModelName = "Kaishi";
        await modelLoaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Flush();
        Assert.Equal(["Expression", "Reading"], vm.ModelFields);
        Assert.Equal("Expression", vm.WordField);
    }

    [Theory]
    [InlineData("version-fail", ResourceKeys.Anki_Status_InvalidApiKey)]
    [InlineData("version-old", ResourceKeys.Anki_Status_AddOnMissing)]
    [InlineData("decks-fail", ResourceKeys.Anki_Status_ConnectionFailed)]
    [InlineData("models-fail", ResourceKeys.Anki_Status_AddOnMissing)]
    [InlineData("version-throw", ResourceKeys.Anki_Status_ConnectionFailed)]
    public async Task Queued_ui_thread_applies_early_TestConnectionAsync_failures_after_finally(string scenario, string expectedKey)
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        var client = new StubAnkiClient();
        switch (scenario)
        {
            case "version-fail":
                client.VersionResult = AnkiConnectResult<int>.Failure(AnkiErrorCode.InvalidApiKey, "bad key");
                break;
            case "version-old":
                client.VersionResult = AnkiConnectResult<int>.Success(5);
                break;
            case "decks-fail":
                client.DecksResult = AnkiConnectResult<IReadOnlyList<string>>.Failure(AnkiErrorCode.Timeout, "timeout");
                break;
            case "models-fail":
                client.ModelsResult = AnkiConnectResult<IReadOnlyList<string>>.Failure(AnkiErrorCode.AddOnMissing, "missing");
                break;
            case "version-throw":
                client.VersionHandler = _ => throw new InvalidOperationException("unexpected socket error");
                break;
        }
        var ui = new QueuedUiThread();
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        using var vm = new AnkiConnectSettingsViewModel(prefs, client, new FakeSpeechSynthesizer(), localizer, ui, ViewModelDependencies.Logger, _ => { });

        await vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.True(vm.IsBusy);

        ui.Flush();
        Assert.False(vm.IsBusy);
        Assert.False(vm.IsConnected);
        Assert.Empty(vm.ModelFields);
        Assert.Equal(localizer.Get(expectedKey), vm.ConnectionStatus);
    }

    [Fact]
    public async Task TestConnectionAsync_clears_fields_on_field_fetch_failure_and_validates_endpoint_and_reentrancy()
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        var gate = new TaskCompletionSource<AnkiConnectResult<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var versionCalls = 0;
        var client = new StubAnkiClient
        {
            VersionHandler = _ =>
            {
                Interlocked.Increment(ref versionCalls);
                return gate.Task;
            },
            FieldsHandler = (_, _) => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Failure(AnkiErrorCode.ApiError, "no fields")),
        };
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        using var vm = new AnkiConnectSettingsViewModel(prefs, client, new FakeSpeechSynthesizer(), localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger, _ => { });

        // Invalid endpoint rejects immediately without hitting the client.
        vm.EndpointUrl = "ftp://127.0.0.1:8765";
        await vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.False(vm.IsConnected);
        Assert.Equal(localizer.Get(ResourceKeys.Anki_Error_InvalidEndpoint), vm.ConnectionStatus);
        Assert.Equal(localizer.Get(ResourceKeys.Anki_Hint_Endpoint), vm.ConnectionHint);
        Assert.Equal(0, versionCalls);

        // Busy re-entrancy guard ignores a second concurrent call.
        vm.EndpointUrl = AnkiConnectConfiguration.DefaultEndpointUrl;
        var first = vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.True(vm.IsBusy);
        await vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.Equal(1, versionCalls);

        gate.SetResult(AnkiConnectResult<int>.Success(6));
        await first;
        Assert.False(vm.IsBusy);
        Assert.True(vm.IsConnected);
        Assert.Empty(vm.ModelFields);
    }

    [Fact]
    public async Task Auto_populating_WordField_notifies_all_six_field_bindings_and_preserves_siblings()
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        prefs.Save(new AnkiConnectConfiguration
        {
            ReadingField = "MyReading",
            PitchField = "MyPitch",
            SentenceField = "MySentence",
            MeaningField = "MyMeaning",
            ScreenshotField = "MyImage",
        });
        var changedProps = new HashSet<string>(StringComparer.Ordinal);
        var modelLoaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new StubAnkiClient
        {
            ModelNames = ["Basic", "Kaishi"],
            FieldsHandler = (model, _) =>
            {
                if (model == "Kaishi")
                    modelLoaded.TrySetResult();
                return Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(
                    model == "Kaishi" ? ["Expr", "Read"] : ["Front", "Back"]));
            },
        };
        var ui = new QueuedUiThread();
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        using var vm = new AnkiConnectSettingsViewModel(prefs, client, new FakeSpeechSynthesizer(), localizer, ui, ViewModelDependencies.Logger, _ => { });
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not null)
                changedProps.Add(e.PropertyName);
        };

        await vm.TestConnectionCommand.ExecuteAsync(null);
        ui.Flush();
        Assert.Equal("Front", vm.WordField);
        Assert.Equal("MyReading", vm.ReadingField);
        Assert.Equal("MyPitch", vm.PitchField);
        Assert.Equal("MySentence", vm.SentenceField);
        Assert.Equal("MyMeaning", vm.MeaningField);
        Assert.Equal("MyImage", vm.ScreenshotField);
        Assert.Contains(nameof(AnkiConnectSettingsViewModel.WordField), changedProps);
        Assert.Contains(nameof(AnkiConnectSettingsViewModel.ReadingField), changedProps);
        Assert.Contains(nameof(AnkiConnectSettingsViewModel.PitchField), changedProps);
        Assert.Contains(nameof(AnkiConnectSettingsViewModel.SentenceField), changedProps);
        Assert.Contains(nameof(AnkiConnectSettingsViewModel.MeaningField), changedProps);
        Assert.Contains(nameof(AnkiConnectSettingsViewModel.ScreenshotField), changedProps);

        changedProps.Clear();
        vm.WordField = string.Empty;
        vm.ModelName = "Kaishi";
        await modelLoaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Flush();
        // Switching to Kaishi (["Expr", "Read"]) clears stale My* fields; unrecognized "Read" stays empty while Word falls back to "Expr".
        Assert.Equal("Expr", vm.WordField);
        Assert.Equal(string.Empty, vm.ReadingField);
        Assert.Equal(string.Empty, vm.PitchField);
        Assert.Equal(string.Empty, vm.SentenceField);
        Assert.Equal(string.Empty, vm.MeaningField);
        Assert.Equal(string.Empty, vm.ScreenshotField);
        Assert.Contains(nameof(AnkiConnectSettingsViewModel.ReadingField), changedProps);
        Assert.Contains(nameof(AnkiConnectSettingsViewModel.PitchField), changedProps);
        Assert.Contains(nameof(AnkiConnectSettingsViewModel.SentenceField), changedProps);
        Assert.Contains(nameof(AnkiConnectSettingsViewModel.MeaningField), changedProps);
        Assert.Contains(nameof(AnkiConnectSettingsViewModel.ScreenshotField), changedProps);
    }

    [Fact]
    public async Task Missing_field_warnings_and_IncludeScreenshot_update_summary_and_clear_on_disconnect()
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        prefs.Save(new AnkiConnectConfiguration
        {
            WordField = "Word",
            ReadingField = "NonExistentReading",
            ScreenshotField = "NonExistentPicture",
            IncludeScreenshot = true,
        });
        var client = new StubAnkiClient
        {
            FieldsHandler = (_, _) => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Word", "Reading"])),
        };
        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new CultureInfo("en"));
        using var vm = new AnkiConnectSettingsViewModel(prefs, client, new FakeSpeechSynthesizer(), localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger, _ => { });

        await vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.True(vm.IsConnected);
        Assert.True(vm.HasMissingMappedFields);
        Assert.Equal(["NonExistentReading", "NonExistentPicture"], vm.MissingMappedFields);
        Assert.Contains("NonExistentReading", vm.MissingFieldsWarning, StringComparison.Ordinal);
        Assert.Contains("NonExistentPicture", vm.MissingFieldsWarning, StringComparison.Ordinal);
        Assert.Equal(localizer.Get(ResourceKeys.Anki_FieldMappingSummary, 3, 8), vm.FieldMappingSummary);
        Assert.Equal(localizer.Get(ResourceKeys.Anki_FieldMappingWarningBadge, 2), vm.FieldMappingWarningBadge);

        // Turning IncludeScreenshot off drops denominator to 7 and ignores NonExistentPicture.
        vm.IncludeScreenshot = false;
        Assert.Equal(localizer.Get(ResourceKeys.Anki_FieldMappingSummary, 2, 7), vm.FieldMappingSummary);
        Assert.Equal(["NonExistentReading"], vm.MissingMappedFields);
        Assert.Equal("NonExistentPicture", vm.ScreenshotField);
        Assert.Equal("NonExistentPicture", prefs.Current.ScreenshotField);

        // Switching culture refreshes summary and warning strings.
        localizer.ApplyCulture(new CultureInfo("zh-CN"));
        vm.RefreshLanguage();
        Assert.Equal(localizer.Get(ResourceKeys.Anki_FieldMappingSummary, 2, 7), vm.FieldMappingSummary);
        Assert.Equal(localizer.Get(ResourceKeys.Anki_FieldMappingWarningBadge, 1), vm.FieldMappingWarningBadge);

        // Turning IncludeScreenshot back on restores denominator 8 and picture warning.
        vm.IncludeScreenshot = true;
        Assert.Equal(localizer.Get(ResourceKeys.Anki_FieldMappingSummary, 3, 8), vm.FieldMappingSummary);
        Assert.Equal(["NonExistentReading", "NonExistentPicture"], vm.MissingMappedFields);

        // Fixing the missing fields clears the warning.
        vm.ReadingField = "Reading";
        vm.ScreenshotField = string.Empty;
        Assert.False(vm.HasMissingMappedFields);
        Assert.Empty(vm.MissingFieldsWarning);
        Assert.Empty(vm.FieldMappingWarningBadge);

        // Disconnect clears warnings while preserving mappings.
        vm.ReadingField = "AnotherMissing";
        Assert.True(vm.HasMissingMappedFields);
        vm.EndpointUrl = "http://127.0.0.1:9998";
        Assert.False(vm.IsConnected);
        Assert.False(vm.HasMissingMappedFields);
        Assert.Equal("AnotherMissing", vm.ReadingField);
        Assert.Equal("AnotherMissing", prefs.Current.ReadingField);
    }

    [Fact]
    public async Task CreateRecommendedTemplateCommand_creates_selects_existing_and_recovers_from_race()
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        prefs.Save(new AnkiConnectConfiguration
        {
            WordField = "Front",
            ReadingField = "Back",
            MeaningField = "Back",
        });

        var modelList = new List<string> { "Basic" };
        var createCalls = 0;
        var client = new StubAnkiClient
        {
            FieldsHandler = (model, _) => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(
                model == KotobaSenpaiAnkiTemplate.ModelName
                    ? KotobaSenpaiAnkiTemplate.Fields
                    : ["Front", "Back"])),
            ModelsHandler = () => AnkiConnectResult<IReadOnlyList<string>>.Success(modelList.ToArray()),
            CreateModelHandler = (model, _) =>
            {
                createCalls++;
                Assert.Equal(KotobaSenpaiAnkiTemplate.ModelName, model.ModelName);
                modelList.Add(KotobaSenpaiAnkiTemplate.ModelName);
                return Task.FromResult(AnkiConnectResult<bool>.Success(true));
            },
        };
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        using var vm = new AnkiConnectSettingsViewModel(prefs, client, new FakeSpeechSynthesizer(), localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger, _ => { });

        // First call creates the template and auto-maps all 8 fields.
        await vm.CreateRecommendedTemplateCommand.ExecuteAsync(null);
        Assert.Equal(1, createCalls);
        Assert.True(vm.IsConnected);
        Assert.Equal("Default", vm.DeckName);
        Assert.Equal(KotobaSenpaiAnkiTemplate.ModelName, vm.ModelName);
        Assert.Equal("Word", vm.WordField);
        Assert.Equal("Reading", vm.ReadingField);
        Assert.Equal("Pitch", vm.PitchField);
        Assert.Equal("Sentence", vm.SentenceField);
        Assert.Equal("Meaning", vm.MeaningField);
        Assert.Equal("Picture", vm.ScreenshotField);
        Assert.Equal("WordAudio", vm.WordAudioField);
        Assert.Equal("SentenceAudio", vm.SentenceAudioField);
        Assert.Equal(localizer.Get(ResourceKeys.Anki_Status_TemplateCreated), vm.ConnectionStatus);
        Assert.Equal(localizer.Get(ResourceKeys.Anki_FieldMappingSummary, 8, 8), vm.FieldMappingSummary);

        // Second call sees existing model, skips CreateModelAsync, and clears stale mappings.
        vm.ReadingField = "StaleField";
        await vm.CreateRecommendedTemplateCommand.ExecuteAsync(null);
        Assert.Equal(1, createCalls);
        Assert.Equal("Reading", vm.ReadingField);
        Assert.Equal(localizer.Get(ResourceKeys.Anki_Status_TemplateSelected), vm.ConnectionStatus);

        // Concurrent creation race: absent in initial modelNames, CreateModelAsync returns ModelAlreadyExists.
        modelList.Remove(KotobaSenpaiAnkiTemplate.ModelName);
        client.CreateModelHandler = (_, _) =>
        {
            createCalls++;
            modelList.Add(KotobaSenpaiAnkiTemplate.ModelName);
            return Task.FromResult(AnkiConnectResult<bool>.Failure(AnkiErrorCode.ModelAlreadyExists, "Model name already exists"));
        };
        await vm.CreateRecommendedTemplateCommand.ExecuteAsync(null);
        Assert.Equal(2, createCalls);
        Assert.True(vm.IsConnected);
        Assert.Equal(KotobaSenpaiAnkiTemplate.ModelName, vm.ModelName);
        Assert.Equal(localizer.Get(ResourceKeys.Anki_Status_TemplateSelected), vm.ConnectionStatus);
    }

    [Theory]
    [InlineData(AnkiErrorCode.InvalidApiKey, ResourceKeys.Anki_Status_InvalidApiKey)]
    [InlineData(AnkiErrorCode.AddOnMissing, ResourceKeys.Anki_Status_AddOnMissing)]
    [InlineData(AnkiErrorCode.ConnectionRefused, ResourceKeys.Anki_Status_ConnectionFailed)]
    [InlineData(AnkiErrorCode.ApiError, ResourceKeys.Anki_Status_TemplateFailed)]
    public async Task CreateRecommendedTemplateCommand_surfaces_errors_and_preserves_saved_mappings(
        AnkiErrorCode errorCode,
        string expectedKey)
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        prefs.Save(new AnkiConnectConfiguration
        {
            WordField = "SavedWord",
            MeaningField = "SavedMeaning",
        });

        var client = new StubAnkiClient
        {
            ModelNames = ["Basic"],
            CreateModelHandler = (_, _) => Task.FromResult(AnkiConnectResult<bool>.Failure(errorCode, "create failed")),
        };
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        using var vm = new AnkiConnectSettingsViewModel(prefs, client, new FakeSpeechSynthesizer(), localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger, _ => { });

        await vm.CreateRecommendedTemplateCommand.ExecuteAsync(null);
        Assert.False(vm.IsBusy);
        Assert.False(vm.IsConnected);
        Assert.Equal(localizer.Get(expectedKey), vm.ConnectionStatus);
        Assert.Equal("SavedWord", vm.WordField);
        Assert.Equal("SavedMeaning", vm.MeaningField);
        Assert.Equal("SavedWord", prefs.Current.WordField);
        Assert.Equal("SavedMeaning", prefs.Current.MeaningField);
    }

    [Fact]
    public async Task CreateRecommendedTemplateCommand_respects_busy_guard_cancellation_and_disposal()
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        var ui = new QueuedUiThread();
        var gate = new TaskCompletionSource<AnkiConnectResult<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var versionCalls = 0;
        var client = new StubAnkiClient
        {
            VersionHandler = _ =>
            {
                Interlocked.Increment(ref versionCalls);
                return gate.Task;
            },
        };
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        var vm = new AnkiConnectSettingsViewModel(prefs, client, new FakeSpeechSynthesizer(), localizer, ui, ViewModelDependencies.Logger, _ => { });

        var first = vm.CreateRecommendedTemplateCommand.ExecuteAsync(null);
        Assert.True(vm.IsBusy);
        Assert.False(vm.CanCreateRecommendedTemplate);
        await vm.CreateRecommendedTemplateCommand.ExecuteAsync(null);
        Assert.Equal(1, versionCalls);

        // Editing EndpointUrl cancels in-flight callback and drops stale results.
        vm.EndpointUrl = "http://127.0.0.1:9997";
        gate.TrySetResult(AnkiConnectResult<int>.Success(6));
        await first;
        ui.Flush();
        Assert.False(vm.IsConnected);
        Assert.False(vm.IsBusy);

        vm.Dispose();
        await vm.CreateRecommendedTemplateCommand.ExecuteAsync(null);
        Assert.Equal(1, versionCalls);
    }

    [Fact]
    public async Task CreateRecommendedTemplateCommand_aborts_field_update_and_status_when_save_fails()
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        prefs.Save(new AnkiConnectConfiguration
        {
            DeckName = "Default",
            ModelName = "Basic",
            WordField = "Front",
            ReadingField = "Back",
        });

        var client = new StubAnkiClient
        {
            ModelNames = ["Basic", KotobaSenpaiAnkiTemplate.ModelName],
            FieldsHandler = (model, _) => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(
                model == KotobaSenpaiAnkiTemplate.ModelName
                    ? KotobaSenpaiAnkiTemplate.Fields
                    : ["Front", "Back"])),
        };
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        using var vm = new AnkiConnectSettingsViewModel(prefs, client, new FakeSpeechSynthesizer(), localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger, _ => { });

        settings.ThrowOnWrite = true;
        await vm.CreateRecommendedTemplateCommand.ExecuteAsync(null);

        Assert.False(vm.IsBusy);
        Assert.False(vm.IsConnected);
        Assert.Equal("Basic", vm.ModelName);
        Assert.Equal("Front", vm.WordField);
        Assert.Equal("Back", vm.ReadingField);
        Assert.Equal(localizer.Get(ResourceKeys.Anki_Error_SaveFailed), vm.SaveError);
        Assert.Empty(vm.ConnectionStatus);
        Assert.Empty(vm.ModelFields);
    }

    [Fact]
    public async Task Editing_EndpointUrl_or_ApiKey_resets_connection_cancels_in_flight_and_drops_stale_callbacks()
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        var ui = new QueuedUiThread();
        var client = new StubAnkiClient();
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        using var vm = new AnkiConnectSettingsViewModel(prefs, client, new FakeSpeechSynthesizer(), localizer, ui, ViewModelDependencies.Logger, _ => { });

        await vm.TestConnectionCommand.ExecuteAsync(null);
        ui.Flush();
        Assert.True(vm.IsConnected);
        Assert.NotEmpty(vm.ModelFields);

        vm.EndpointUrl = "http://127.0.0.1:9999";
        Assert.False(vm.IsConnected);
        Assert.Empty(vm.ModelFields);
        Assert.Empty(vm.ConnectionStatus);
        Assert.Empty(vm.ConnectionHint);

        // Start a test, edit ApiKey before flushing queued callbacks; stale callbacks must be dropped.
        await vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.True(vm.IsBusy);
        vm.ApiKey = "new-key";
        Assert.False(vm.IsBusy);
        Assert.True(vm.CanTestConnection);
        Assert.False(vm.IsConnected);
        ui.Flush();
        Assert.False(vm.IsConnected);
        Assert.Empty(vm.ModelFields);
        Assert.Empty(vm.ConnectionStatus);
    }

    [Fact]
    public void SaveCurrent_surfaces_CryptographicException_and_UnauthorizedAccessException()
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        using var vm = new AnkiConnectSettingsViewModel(prefs, new StubAnkiClient(), new FakeSpeechSynthesizer(), localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger, _ => { });

        settings.WriteException = new CryptographicException("DPAPI unavailable");
        vm.ApiKey = "secret";
        Assert.Equal(string.Empty, vm.ApiKey);
        Assert.Equal(localizer.Get(ResourceKeys.Anki_Error_SaveFailed), vm.SaveError);

        settings.WriteException = new UnauthorizedAccessException("denied");
        vm.Enabled = true;
        Assert.False(vm.Enabled);
        Assert.Equal(localizer.Get(ResourceKeys.Anki_Error_SaveFailed), vm.SaveError);
    }

    [Fact]
    public async Task Concurrent_Dispose_drops_pending_callbacks_and_never_throws()
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        var ui = new QueuedUiThread();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<AnkiConnectResult<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new StubAnkiClient
        {
            VersionHandler = _ =>
            {
                entered.TrySetResult();
                return gate.Task;
            },
        };
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        var vm = new AnkiConnectSettingsViewModel(prefs, client, new FakeSpeechSynthesizer(), localizer, ui, ViewModelDependencies.Logger, _ => { });

        var testTask = vm.TestConnectionCommand.ExecuteAsync(null);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.Dispose();
        gate.TrySetResult(AnkiConnectResult<int>.Success(6));
        await testTask.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Flush();

        Assert.False(vm.IsConnected);
        Assert.Empty(vm.Decks);
        Assert.Empty(vm.ModelFields);
    }

    [Fact]
    public async Task Concurrent_DeckName_and_ModelName_edits_during_TestConnectionAsync_are_preserved_and_reload_fields()
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        var ui = new QueuedUiThread();
        var basicFieldsEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var basicFieldsGate = new TaskCompletionSource<AnkiConnectResult<IReadOnlyList<string>>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var kaishiFieldsRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new StubAnkiClient
        {
            ModelNames = ["Basic", "Kaishi"],
            FieldsHandler = (model, _) =>
            {
                if (model == "Basic")
                {
                    basicFieldsEntered.TrySetResult();
                    return basicFieldsGate.Task;
                }

                kaishiFieldsRequested.TrySetResult();
                return Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Expression", "Reading"]));
            },
        };
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        using var vm = new AnkiConnectSettingsViewModel(prefs, client, new FakeSpeechSynthesizer(), localizer, ui, ViewModelDependencies.Logger, _ => { });

        var testTask = vm.TestConnectionCommand.ExecuteAsync(null);
        await basicFieldsEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // User selects Mining and Kaishi while TestConnectionAsync is awaiting Basic's fields.
        vm.DeckName = "Mining";
        vm.ModelName = "Kaishi";

        basicFieldsGate.TrySetResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Front", "Back"]));
        await testTask.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Flush();

        await kaishiFieldsRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Flush();

        Assert.True(vm.IsConnected);
        Assert.Equal("Mining", vm.DeckName);
        Assert.Equal("Kaishi", vm.ModelName);
        Assert.Equal("Mining", prefs.Current.DeckName);
        Assert.Equal("Kaishi", prefs.Current.ModelName);
        Assert.Equal(["Expression", "Reading"], vm.ModelFields);
        Assert.Equal("Expression", vm.WordField);
    }

    [Fact]
    public async Task TestConnectionAsync_failure_cancels_in_flight_LoadModelFieldsAsync_and_drops_late_fields()
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        var ui = new QueuedUiThread();
        var versionCalls = 0;
        var secondVersionEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondVersionGate = new TaskCompletionSource<AnkiConnectResult<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var kaishiEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var kaishiCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var kaishiGate = new TaskCompletionSource<AnkiConnectResult<IReadOnlyList<string>>>();

        var client = new StubAnkiClient
        {
            ModelNames = ["Basic", "Kaishi"],
            VersionHandler = _ =>
            {
                if (Interlocked.Increment(ref versionCalls) == 1)
                    return Task.FromResult(AnkiConnectResult<int>.Success(6));

                secondVersionEntered.TrySetResult();
                return secondVersionGate.Task;
            },
            FieldsHandler = (model, ct) =>
            {
                if (model == "Kaishi")
                {
                    ct.Register(() => kaishiCancelled.TrySetResult());
                    kaishiEntered.TrySetResult();
                    return kaishiGate.Task;
                }

                return Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Front", "Back"]));
            },
        };
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        using var vm = new AnkiConnectSettingsViewModel(prefs, client, new FakeSpeechSynthesizer(), localizer, ui, ViewModelDependencies.Logger, _ => { });

        await vm.TestConnectionCommand.ExecuteAsync(null);
        ui.Flush();
        Assert.True(vm.IsConnected);
        Assert.Equal("Basic", vm.ModelName);
        Assert.Equal(["Front", "Back"], vm.ModelFields);

        vm.WordField = string.Empty;
        var secondTest = vm.TestConnectionCommand.ExecuteAsync(null);
        await secondVersionEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Change ModelName while the second connection test is blocked and IsConnected is still true.
        vm.ModelName = "Kaishi";
        await kaishiEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        secondVersionGate.TrySetResult(AnkiConnectResult<int>.Failure(AnkiErrorCode.ConnectionRefused, "refused"));
        await secondTest.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Flush();

        Assert.False(vm.IsConnected);
        Assert.Empty(vm.ModelFields);
        Assert.Equal(string.Empty, vm.WordField);
        await kaishiCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Release the cancelled field load with data and ensure it is dropped without populating ModelFields or WordField.
        kaishiGate.TrySetResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Expression", "Reading"]));
        await Task.Yield();
        ui.Flush();

        Assert.False(vm.IsConnected);
        Assert.Empty(vm.ModelFields);
        Assert.Equal(string.Empty, vm.WordField);
    }

    [Fact]
    public async Task TestConnectionAsync_success_with_removed_model_cancels_in_flight_LoadModelFieldsAsync_and_drops_late_fields()
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        var ui = new QueuedUiThread();
        var versionCalls = 0;
        var secondVersionEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondVersionGate = new TaskCompletionSource<AnkiConnectResult<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var kaishiEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var kaishiCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var kaishiGate = new TaskCompletionSource<AnkiConnectResult<IReadOnlyList<string>>>();

        var client = new StubAnkiClient
        {
            ModelNames = ["Basic", "Kaishi"],
            VersionHandler = _ =>
            {
                if (Interlocked.Increment(ref versionCalls) == 1)
                    return Task.FromResult(AnkiConnectResult<int>.Success(6));

                secondVersionEntered.TrySetResult();
                return secondVersionGate.Task;
            },
            FieldsHandler = (model, ct) =>
            {
                if (model == "Kaishi")
                {
                    ct.Register(() => kaishiCancelled.TrySetResult());
                    kaishiEntered.TrySetResult();
                    return kaishiGate.Task;
                }

                return Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Front", "Back"]));
            },
        };
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        using var vm = new AnkiConnectSettingsViewModel(prefs, client, new FakeSpeechSynthesizer(), localizer, ui, ViewModelDependencies.Logger, _ => { });

        await vm.TestConnectionCommand.ExecuteAsync(null);
        ui.Flush();
        Assert.True(vm.IsConnected);
        Assert.Equal("Basic", vm.ModelName);

        vm.WordField = string.Empty;
        var secondTest = vm.TestConnectionCommand.ExecuteAsync(null);
        await secondVersionEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        vm.ModelName = "Kaishi";
        await kaishiEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Refreshed model list no longer contains Kaishi.
        client.ModelNames = ["Basic"];
        secondVersionGate.TrySetResult(AnkiConnectResult<int>.Success(6));
        await secondTest.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Flush();

        Assert.True(vm.IsConnected);
        Assert.Equal(["Basic"], vm.Models);
        Assert.Equal("Kaishi", vm.ModelName);
        Assert.Empty(vm.ModelFields);
        Assert.Equal(string.Empty, vm.WordField);
        await kaishiCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Release the cancelled field load with data and ensure it is dropped without populating ModelFields or WordField.
        kaishiGate.TrySetResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Expression", "Reading"]));
        await Task.Yield();
        ui.Flush();

        Assert.True(vm.IsConnected);
        Assert.Empty(vm.ModelFields);
        Assert.Equal(string.Empty, vm.WordField);
    }

    [Fact]
    public void SaveCurrent_surfaces_IOException_via_SaveError_and_reverts_to_committed_state()
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        var localizer = LocalizerFactory.Create(new CultureInfo("en"));
        using var vm = new AnkiConnectSettingsViewModel(prefs, new StubAnkiClient(), new FakeSpeechSynthesizer(), localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger, _ => { });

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
        var vm = new AnkiConnectSettingsViewModel(prefs, new StubAnkiClient(), new FakeSpeechSynthesizer(), localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger,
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

    [Fact]
    public async Task ScreenshotQuality_audio_fields_and_voice_pack_hint_persist_localize_and_update_dynamically()
    {
        var settings = new DictionarySettings();
        var prefs = new AnkiConnectPreferences(settings);
        var speech = new FakeSpeechSynthesizer { IsAvailable = false };
        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new CultureInfo("en"));
        var vm = new AnkiConnectSettingsViewModel(
            prefs,
            new StubAnkiClient(),
            speech,
            localizer,
            ViewModelDependencies.UiThread(),
            ViewModelDependencies.Logger,
            _ => { });

        // Defaults and Enum.IsDefined guard.
        Assert.Equal(AnkiScreenshotQuality.Balanced720p, vm.ScreenshotQuality);
        Assert.False(vm.IsVoicePackAvailable);
        Assert.True(vm.ShowAudioVoicePackHint);
        var englishHint = vm.AudioVoicePackHint;
        var english720 = vm.ScreenshotQualityOptions.Single(o => o.Quality == AnkiScreenshotQuality.Balanced720p).DisplayLabel;

        vm.ScreenshotQuality = (AnkiScreenshotQuality)999;
        Assert.Equal(AnkiScreenshotQuality.Balanced720p, vm.ScreenshotQuality);

        vm.ScreenshotQuality = AnkiScreenshotQuality.Compact480p;
        Assert.Equal(AnkiScreenshotQuality.Compact480p, prefs.Current.ScreenshotQuality);

        // Audio field mappings persist and survive model refresh.
        vm.WordAudioField = "WordAudio";
        vm.SentenceAudioField = "SentenceAudio";
        await vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.Equal("WordAudio", vm.WordAudioField);
        Assert.Equal("SentenceAudio", vm.SentenceAudioField);
        Assert.Equal("WordAudio", prefs.Current.WordAudioField);
        Assert.Equal("SentenceAudio", prefs.Current.SentenceAudioField);

        // Culture change updates quality labels and voice-pack hint.
        localizer.ApplyCulture(new CultureInfo("zh-CN"));
        vm.RefreshLanguage();
        Assert.NotEqual(englishHint, vm.AudioVoicePackHint);
        Assert.NotEqual(english720, vm.ScreenshotQualityOptions.Single(o => o.Quality == AnkiScreenshotQuality.Balanced720p).DisplayLabel);

        // Voice-pack availability updates dynamically and unsubscribes on Dispose.
        var hintNotifications = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AnkiConnectSettingsViewModel.ShowAudioVoicePackHint))
                hintNotifications++;
        };
        speech.SetAvailable(true);
        Assert.True(vm.IsVoicePackAvailable);
        Assert.False(vm.ShowAudioVoicePackHint);
        Assert.Equal(1, hintNotifications);

        vm.Dispose();
        speech.SetAvailable(false);
        Assert.Equal(1, hintNotifications);
    }

    private sealed class FakeSpeechSynthesizer : ISpeechSynthesizer
    {
        private bool _isAvailable;
        public bool IsAvailable
        {
            get => _isAvailable;
            set => _isAvailable = value;
        }
        public event EventHandler? AvailabilityChanged;
        public void SetAvailable(bool available)
        {
            _isAvailable = available;
            AvailabilityChanged?.Invoke(this, EventArgs.Empty);
        }
        public Task<byte[]> SynthesizeWavAsync(SpeechUtterance utterance, int styleId, CancellationToken cancellationToken = default)
            => Task.FromResult<byte[]>([]);
    }

    private sealed class QueuedUiThread : IUiThread
    {
        private readonly Queue<Action> _queue = new();
        private readonly object _gate = new();

        public bool CheckAccess() => true;

        public void Post(Action action)
        {
            lock (_gate)
                _queue.Enqueue(action);
        }

        public T Invoke<T>(Func<T> action) => action();

        public void Flush()
        {
            while (true)
            {
                Action next;
                lock (_gate)
                {
                    if (_queue.Count == 0)
                        return;
                    next = _queue.Dequeue();
                }
                next();
            }
        }
    }

    private sealed class StubAnkiClient : IAnkiConnectClient
    {
        public AnkiConnectResult<int> VersionResult { get; set; } = AnkiConnectResult<int>.Success(6);
        public Func<CancellationToken, Task<AnkiConnectResult<int>>>? VersionHandler { get; set; }
        public AnkiConnectResult<IReadOnlyList<string>> DecksResult { get; set; } = AnkiConnectResult<IReadOnlyList<string>>.Success(["Default", "Mining"]);
        public AnkiConnectResult<IReadOnlyList<string>>? ModelsResult { get; set; }
        public Func<AnkiConnectResult<IReadOnlyList<string>>>? ModelsHandler { get; set; }
        public IReadOnlyList<string> ModelNames { get; set; } = ["Basic", "Kaishi"];
        public Func<string, CancellationToken, Task<AnkiConnectResult<IReadOnlyList<string>>>>? FieldsHandler { get; set; }
        public Func<AnkiModelCreationPayload, CancellationToken, Task<AnkiConnectResult<bool>>>? CreateModelHandler { get; set; }

        public Task<AnkiConnectResult<int>> GetVersionAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => VersionHandler is not null ? VersionHandler(cancellationToken) : Task.FromResult(VersionResult);

        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetDeckNamesAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(DecksResult);

        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetModelNamesAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => ModelsHandler is not null
                ? Task.FromResult(ModelsHandler())
                : Task.FromResult(ModelsResult ?? AnkiConnectResult<IReadOnlyList<string>>.Success(ModelNames));

        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetModelFieldNamesAsync(AnkiConnectEndpoint endpoint, string modelName, CancellationToken cancellationToken = default)
            => FieldsHandler is not null
                ? FieldsHandler(modelName, cancellationToken)
                : Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Front", "Back"]));

        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetMediaFilesNamesAsync(AnkiConnectEndpoint endpoint, string pattern, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success([]));

        public Task<AnkiConnectResult<string>> StoreMediaFileAsync(AnkiConnectEndpoint endpoint, string filename, string base64Data, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<string>.Success(filename));

        public Task<AnkiConnectResult<IReadOnlyList<bool>>> CanAddNotesAsync(AnkiConnectEndpoint endpoint, IReadOnlyList<AnkiNotePayload> notes, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<bool>>.Success(notes.Select(_ => true).ToArray()));

        public Task<AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>> CanAddNotesWithErrorDetailAsync(AnkiConnectEndpoint endpoint, IReadOnlyList<AnkiNotePayload> notes, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success(notes.Select(_ => new CanAddNoteDetail(true)).ToArray()));

        public Task<AnkiConnectResult<long>> AddNoteAsync(AnkiConnectEndpoint endpoint, AnkiNotePayload note, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<long>.Success(1));

        public Task<AnkiConnectResult<bool>> CreateModelAsync(AnkiConnectEndpoint endpoint, AnkiModelCreationPayload model, CancellationToken cancellationToken = default)
            => CreateModelHandler is not null
                ? CreateModelHandler(model, cancellationToken)
                : Task.FromResult(AnkiConnectResult<bool>.Success(true));
    }

    private sealed class DictionarySettings : ISettingsService
    {
        private readonly Dictionary<string, string?> _values = new(StringComparer.Ordinal);
        public bool ThrowOnWrite { get; set; }
        public Exception? WriteException { get; set; }

        public string? GetValue(string key) => _values.GetValueOrDefault(key);

        public void SetValue(string key, string? value)
        {
            if (WriteException is not null)
                throw WriteException;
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
            if (WriteException is not null)
                throw WriteException;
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

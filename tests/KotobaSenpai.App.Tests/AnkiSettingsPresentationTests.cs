using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Onboarding;
using KotobaSenpai.App.Shortcuts;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.App.Views;
using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Shortcuts;
using KotobaSenpai.Core.Speech;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace KotobaSenpai.App.Tests;

[Collection("DesktopPresentation")]
public sealed class AnkiSettingsPresentationTests
{
    [Fact]
    public Task Anki_editable_comboboxes_update_immediately_survive_refresh_and_password_box_syncs_two_way()
        => DesktopScenarioRunner.RunAsync("anki-settings");

    internal static void CheckAnkiSettings(Application application)
    {
        var previousLocalization = application.Resources[LocalizationHost.ResourceKey];
        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new CultureInfo("en"));
        using var localization = new LocalizationHost(localizer);
        application.Resources[LocalizationHost.ResourceKey] = localization;

        var settings = new DesktopPresentationFixture.MemorySettings();
        var prefs = new AnkiConnectPreferences(settings);
        var client = new StubAnkiClient();
        var language = new LanguageService(localizer, settings, applyGlobalCulture: _ => { });
        var catalog = new DesktopPresentationFixture.EmptyCatalog();
        using var llm = ViewModelDependencies.Llm(settings, catalog, localizer);
        using var shortcuts = new ReadingShortcutCoordinator(settings, new PreviewShortcutRegistrar());
        shortcuts.Start();
        using var shortcutSettings = new ShortcutSettingsViewModel(shortcuts, localizer);
        using var anki = new AnkiConnectSettingsViewModel(prefs, client, new UnavailableSpeechSynthesizer(), localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger, _ => { });
        using var viewModel = new SettingsPageViewModel(settings, language, llm, localizer, language,
            new OverlayAppearanceViewModel(settings, localizer),
            new CaptureBorderPreferences(settings),
            new SentenceTranslationPreferences(settings),
            shortcuts: shortcutSettings,
            speech: ViewModelDependencies.Speech(settings, localizer),
            anki: anki,
            diagnosticBundleExporter: ViewModelDependencies.DiagnosticBundleExporter(),
            logger: ViewModelDependencies.Logger,
            ocr: ViewModelDependencies.Ocr(settings, localizer),
            assets: ViewModelDependencies.Assets(localizer));

        Window? preview = null;
        try
        {
            KotobaSenpai.App.Themes.BrandAccentManager.Apply(ApplicationTheme.Light);
            ApplicationThemeManager.Apply(ApplicationTheme.Light, WindowBackdropType.Mica, false);
            KotobaSenpai.App.Themes.BrandAccentManager.Apply(ApplicationTheme.Light);
            var page = new SettingsPage { DataContext = viewModel };
            preview = new Window
            {
                Content = page,
                Width = 1000,
                Height = 800,
                Left = -10000,
                Top = -10000,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
                ShowInTaskbar = false,
            };
            preview.Show();
            Pump();

            anki.TestConnectionCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Pump();

            var deckCombo = Assert.IsType<ComboBox>(page.FindName("AnkiDeckComboBox"));
            var modelCombo = Assert.IsType<ComboBox>(page.FindName("AnkiModelComboBox"));
            var createTemplateButton = Assert.IsType<Wpf.Ui.Controls.Button>(page.FindName("AnkiCreateTemplateButton"));
            var fieldMappingExpander = Assert.IsType<Expander>(page.FindName("AnkiFieldMappingExpander"));
            var advancedExpander = Assert.IsType<Expander>(page.FindName("AnkiAdvancedExpander"));
            var wordCombo = Assert.IsType<ComboBox>(page.FindName("AnkiWordFieldComboBox"));
            var readingCombo = Assert.IsType<ComboBox>(page.FindName("AnkiReadingFieldComboBox"));
            var includeScreenshotSwitch = Assert.IsType<ToggleSwitch>(page.FindName("AnkiIncludeScreenshotSwitch"));
            var screenshotCombo = Assert.IsType<ComboBox>(page.FindName("AnkiScreenshotFieldComboBox"));
            var endpointBox = Assert.IsType<Wpf.Ui.Controls.TextBox>(page.FindName("AnkiEndpointTextBox"));

            // Progressive disclosure: both secondary expanders default to collapsed.
            Assert.False(fieldMappingExpander.IsExpanded);
            Assert.False(advancedExpander.IsExpanded);
            Assert.True(createTemplateButton.IsVisible);

            // Expand both sections before interacting with or asserting layout of collapsed child controls.
            fieldMappingExpander.IsExpanded = true;
            advancedExpander.IsExpanded = true;
            Pump();

            // Dropdown selection updates VM immediately without requiring LostFocus.
            deckCombo.SelectedItem = "Mining";
            Pump();
            Assert.Equal("Mining", anki.DeckName);
            Assert.Equal("Mining", deckCombo.Text);

            modelCombo.SelectedItem = "Kaishi";
            Pump();
            Assert.Equal("Kaishi", anki.ModelName);
            Assert.Equal("Kaishi", modelCombo.Text);

            // Re-running connection test with changed item lists must not leave bound ComboBox text blanked.
            client.Decks = ["Archive", "Mining", "NewDeck"];
            client.Models = ["ArchiveModel", "Kaishi"];
            anki.TestConnectionCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Pump();
            Assert.Equal("Mining", anki.DeckName);
            Assert.Equal("Mining", deckCombo.Text);
            Assert.Equal("Kaishi", anki.ModelName);
            Assert.Equal("Kaishi", modelCombo.Text);
            Assert.Equal("Front", anki.WordField);
            Assert.Equal("Front", wordCombo.Text);
            Assert.Equal("Back", anki.ReadingField);
            Assert.Equal("Back", readingCombo.Text);

            // Screenshot toggle disables ScreenshotField input while preserving the saved field name.
            Assert.True(screenshotCombo.IsEnabled);
            Assert.Equal("Front", anki.ScreenshotField);
            includeScreenshotSwitch.IsChecked = false;
            Pump();
            Assert.False(screenshotCombo.IsEnabled);
            Assert.Equal("Front", anki.ScreenshotField);
            Assert.Equal("Front", prefs.Current.ScreenshotField);
            includeScreenshotSwitch.IsChecked = true;
            Pump();
            Assert.True(screenshotCombo.IsEnabled);
            Assert.Equal("Front", anki.ScreenshotField);

            // Select field mappings via dropdown and verify switching to ArchiveModel remaps stale fields cleanly.
            wordCombo.SelectedItem = "Front";
            readingCombo.SelectedItem = "Back";
            Pump();
            Assert.Equal("Front", anki.WordField);
            Assert.Equal("Back", anki.ReadingField);
            Assert.Equal("Front", prefs.Current.WordField);
            Assert.Equal("Back", prefs.Current.ReadingField);

            client.FieldsByModel["ArchiveModel"] = ["Expression", "Reading"];
            modelCombo.SelectedItem = "ArchiveModel";
            Pump();
            Assert.Equal("ArchiveModel", anki.ModelName);
            Assert.Equal(["Expression", "Reading"], anki.ModelFields);
            Assert.Equal("Expression", anki.WordField);
            Assert.Equal("Reading", anki.ReadingField);
            Assert.Equal(string.Empty, anki.PitchField);
            Assert.Equal(string.Empty, anki.SentenceField);
            Assert.Equal(string.Empty, anki.MeaningField);
            Assert.Equal(string.Empty, anki.ScreenshotField);
            Assert.Equal("Expression", prefs.Current.WordField);
            Assert.Equal("Reading", prefs.Current.ReadingField);
            Assert.Equal("Expression", wordCombo.Text);
            Assert.Equal("Reading", readingCombo.Text);

            // Editing the endpoint triggers InvalidateConnectionState() -> ClearModelFields() and must preserve mappings.
            endpointBox.Text = "http://127.0.0.1:9876";
            Pump();
            Assert.False(anki.IsConnected);
            Assert.Empty(anki.ModelFields);
            Assert.Equal("Expression", anki.WordField);
            Assert.Equal("Reading", anki.ReadingField);
            Assert.Equal("Expression", prefs.Current.WordField);
            Assert.Equal("Reading", prefs.Current.ReadingField);
            Assert.Equal("Expression", wordCombo.Text);
            Assert.Equal("Reading", readingCombo.Text);

            // Verify ui:PasswordBox TwoWay binding stays synchronized including reveal toggle.
            var passwordBox = Assert.IsType<Wpf.Ui.Controls.PasswordBox>(page.FindName("AnkiApiKeyPasswordBox"));
            passwordBox.ApplyTemplate();
            passwordBox.Password = "typed-secret";
            Pump();
            Assert.Equal("typed-secret", anki.ApiKey);

            var revealButton = DesktopPresentationFixture.Descendants(passwordBox)
                .OfType<System.Windows.Controls.Primitives.ButtonBase>()
                .FirstOrDefault(b => b.Name == "RevealButton" || b.Name == "PART_RevealButton");
            Assert.NotNull(revealButton);
            revealButton!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Pump();
            Assert.Equal("typed-secret", passwordBox.Password);
            Assert.Equal("typed-secret", anki.ApiKey);

            anki.ApiKey = "vm-updated-secret";
            Pump();
            Assert.Equal("vm-updated-secret", passwordBox.Password);

            revealButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Pump();
            Assert.Equal("vm-updated-secret", passwordBox.Password);
            Assert.Equal("vm-updated-secret", anki.ApiKey);

            // Verify media settings controls exist, bind properly, and follow IncludeScreenshot / voice-pack availability.
            var qualityCombo = Assert.IsType<ComboBox>(page.FindName("AnkiScreenshotQualityComboBox"));
            var wordAudioCombo = Assert.IsType<ComboBox>(page.FindName("AnkiWordAudioFieldComboBox"));
            var sentenceAudioCombo = Assert.IsType<ComboBox>(page.FindName("AnkiSentenceAudioFieldComboBox"));
            var voicePackHint = Assert.IsType<System.Windows.Controls.TextBlock>(page.FindName("AnkiAudioVoicePackHintText"));

            Assert.True(qualityCombo.IsEnabled);
            Assert.Equal(AnkiScreenshotQuality.Balanced720p, qualityCombo.SelectedValue);
            includeScreenshotSwitch.IsChecked = false;
            Pump();
            Assert.False(qualityCombo.IsEnabled);
            includeScreenshotSwitch.IsChecked = true;
            Pump();
            Assert.True(qualityCombo.IsEnabled);
            wordAudioCombo.Text = "WordAudio";
            sentenceAudioCombo.Text = "SentenceAudio";
            Pump();
            Assert.Equal("WordAudio", anki.WordAudioField);
            Assert.Equal("SentenceAudio", anki.SentenceAudioField);
            Assert.Equal(Visibility.Visible, voicePackHint.Visibility);

            // Restore collapsed progressive-disclosure default state and let expander animations settle before preview capture.
            fieldMappingExpander.IsExpanded = false;
            advancedExpander.IsExpanded = false;
            WaitForMs(300);
            Pump();
        }
        finally
        {
            preview?.Close();
            if (previousLocalization is null) application.Resources.Remove(LocalizationHost.ResourceKey);
            else application.Resources[LocalizationHost.ResourceKey] = previousLocalization;
        }
    }

    private static void Pump()
        => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

    private static void WaitForMs(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private sealed class StubAnkiClient : IAnkiConnectClient
    {
        public IReadOnlyList<string> Decks { get; set; } = ["Default", "Mining"];
        public IReadOnlyList<string> Models { get; set; } = ["Basic", "Kaishi"];
        public Dictionary<string, IReadOnlyList<string>> FieldsByModel { get; } = new(StringComparer.Ordinal);

        public Task<AnkiConnectResult<int>> GetVersionAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<int>.Success(6));

        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetDeckNamesAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(Decks));

        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetModelNamesAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(Models));

        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetModelFieldNamesAsync(AnkiConnectEndpoint endpoint, string modelName, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(
                FieldsByModel.TryGetValue(modelName, out var fields) ? fields : ["Front", "Back"]));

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
            => Task.FromResult(AnkiConnectResult<bool>.Success(true));
    }

    private sealed class UnavailableSpeechSynthesizer : ISpeechSynthesizer
    {
        public bool IsAvailable => false;
        public event EventHandler? AvailabilityChanged { add { } remove { } }
        public Task<byte[]> SynthesizeWavAsync(SpeechUtterance utterance, int styleId, CancellationToken cancellationToken = default)
            => Task.FromResult<byte[]>([]);
    }

    private sealed class PreviewShortcutRegistrar : IGlobalShortcutRegistrar
    {
        public event EventHandler<int>? Triggered { add { } remove { } }
        public bool TryRegister(int registrationId, ShortcutGesture gesture, out int error) { error = 0; return true; }
        public void Unregister(int registrationId) { }
        public void Dispose() { }
    }
}

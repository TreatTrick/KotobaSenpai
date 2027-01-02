using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Shortcuts;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.App.Views;
using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Shortcuts;
using KotobaSenpai.Core.Speech;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace KotobaSenpai.App.Tests;

[Collection("DesktopPresentation")]
public sealed class OcrSettingsPresentationTests
{
    [Fact]
    public Task Ocr_orientation_combobox_and_ndlocr_model_card_bind_properly()
        => DesktopScenarioRunner.RunAsync("ocr-settings");

    internal static void CheckOcrSettings(Application application)
    {
        var previousLocalization = application.Resources[LocalizationHost.ResourceKey];
        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new CultureInfo("en"));
        using var localization = new LocalizationHost(localizer);
        application.Resources[LocalizationHost.ResourceKey] = localization;

        var settings = new DesktopPresentationFixture.MemorySettings();
        var ocrPrefs = new OcrOrientationPreferences(settings);
        using var ocr = new OcrSettingsViewModel(ocrPrefs, new NoOpInstaller(), localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger);
        var language = new LanguageService(localizer, settings, applyGlobalCulture: _ => { });
        using var llm = ViewModelDependencies.Llm(settings, new DesktopPresentationFixture.EmptyCatalog(), localizer);
        using var shortcuts = new ReadingShortcutCoordinator(settings, new NoOpShortcutRegistrar());
        shortcuts.Start();
        using var shortcutSettings = new ShortcutSettingsViewModel(shortcuts, localizer);
        using var anki = new AnkiConnectSettingsViewModel(new AnkiConnectPreferences(settings), new NoOpAnkiClient(), new UnavailableSpeechSynthesizer(), localizer, ViewModelDependencies.UiThread(), ViewModelDependencies.Logger, _ => { });
        using var viewModel = new SettingsPageViewModel(settings, language, llm, localizer, language,
            new OverlayAppearanceViewModel(settings, localizer),
            new CaptureBorderPreferences(settings),
            new SentenceTranslationPreferences(settings),
            shortcuts: shortcutSettings,
            speech: ViewModelDependencies.Speech(settings, localizer),
            anki: anki,
            diagnosticBundleExporter: ViewModelDependencies.DiagnosticBundleExporter(),
            logger: ViewModelDependencies.Logger,
            ocr: ocr,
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

            var combo = Assert.IsType<ComboBox>(page.FindName("OcrOrientationComboBox"));
            var status = Assert.IsType<System.Windows.Controls.TextBlock>(page.FindName("OcrVerticalModelStatusText"));
            var installButton = Assert.IsType<Wpf.Ui.Controls.Button>(page.FindName("OcrInstallVerticalModelButton"));

            Assert.Null(page.FindName("OcrVerticalModelAttributionText"));
            Assert.Null(page.FindName("OcrVerticalModelSizeText"));
            Assert.Equal(OcrOrientationMode.Auto, combo.SelectedValue);
            combo.SelectedValue = OcrOrientationMode.Vertical;
            Pump();
            Assert.Equal(OcrOrientationMode.Vertical, ocrPrefs.Current);
            combo.SelectedValue = OcrOrientationMode.Horizontal;
            Pump();
            Assert.Equal(OcrOrientationMode.Horizontal, ocrPrefs.Current);
            Assert.Contains("Not installed", status.Text, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(Visibility.Visible, installButton.Visibility);
            Assert.Null(page.FindName("OptionalAssetsList"));
        }
        finally
        {
            preview?.Close();
            application.Resources[LocalizationHost.ResourceKey] = previousLocalization;
        }
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private sealed class NoOpInstaller : INdlocrLiteModelInstaller
    {
        public event EventHandler? AvailabilityChanged { add { } remove { } }
        public bool IsInstalled => false;
        public Task InstallAsync(IProgress<NdlocrLiteInstallProgress>? progress, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class NoOpShortcutRegistrar : IGlobalShortcutRegistrar
    {
        public event EventHandler<int>? Triggered { add { } remove { } }
        public bool TryRegister(int registrationId, ShortcutGesture gesture, out int error) { error = 0; return true; }
        public void Unregister(int registrationId) { }
        public void Dispose() { }
    }

    private sealed class UnavailableSpeechSynthesizer : ISpeechSynthesizer
    {
        public bool IsAvailable => false;
        public event EventHandler? AvailabilityChanged { add { } remove { } }
        public Task<byte[]> SynthesizeWavAsync(SpeechUtterance utterance, int styleId, CancellationToken cancellationToken = default)
            => Task.FromResult<byte[]>([]);
    }

    private sealed class NoOpAnkiClient : IAnkiConnectClient
    {
        public Task<AnkiConnectResult<int>> GetVersionAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<int>.Success(6));
        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetDeckNamesAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success([]));
        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetModelNamesAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success([]));
        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetModelFieldNamesAsync(AnkiConnectEndpoint endpoint, string modelName, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success([]));
        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetMediaFilesNamesAsync(AnkiConnectEndpoint endpoint, string pattern, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success([]));
        public Task<AnkiConnectResult<string>> StoreMediaFileAsync(AnkiConnectEndpoint endpoint, string filename, string base64Data, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<string>.Success(filename));
        public Task<AnkiConnectResult<IReadOnlyList<bool>>> CanAddNotesAsync(AnkiConnectEndpoint endpoint, IReadOnlyList<AnkiNotePayload> notes, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<bool>>.Success(notes.Select(_ => true).ToArray()));
        public Task<AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>> CanAddNotesWithErrorDetailAsync(AnkiConnectEndpoint endpoint, IReadOnlyList<AnkiNotePayload> notes, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success(notes.Select(_ => new CanAddNoteDetail(true)).ToArray()));
        public Task<AnkiConnectResult<long>> AddNoteAsync(AnkiConnectEndpoint endpoint, AnkiNotePayload note, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<long>.Success(1L));
        public Task<AnkiConnectResult<bool>> CreateModelAsync(AnkiConnectEndpoint endpoint, AnkiModelCreationPayload model, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<bool>.Success(true));
    }
}

using System.IO;
using System.Net.Http;
using System.Windows;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Logging;
using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Diagnostics;
using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Shortcuts;
using KotobaSenpai.Core.Speech;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Threading;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.Updates;
using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Core.Workflow;
using KotobaSenpai.Platform.Windows.Anki;
using KotobaSenpai.Platform.Windows.Assets;
using KotobaSenpai.Platform.Windows.AutoRecognition;
using KotobaSenpai.Platform.Windows.Capture;
using KotobaSenpai.Platform.Windows.Diagnostics;
using KotobaSenpai.Platform.Windows.Dictionary;
using KotobaSenpai.Platform.Windows.Japanese;
using KotobaSenpai.Platform.Windows.Llm;
using KotobaSenpai.Platform.Windows.Logging;
using KotobaSenpai.Platform.Windows.Ocr;
using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;
using KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;
using KotobaSenpai.Platform.Windows.Overlay;
using KotobaSenpai.Platform.Windows.Settings;
using KotobaSenpai.Platform.Windows.Shortcuts;
using KotobaSenpai.Platform.Windows.Speech;
using KotobaSenpai.Platform.Windows.Updates;
using Microsoft.Extensions.DependencyInjection;

namespace KotobaSenpai.App.Composition;

/// <summary>Registers Windows infrastructure adapters implementing Core ports.</summary>
internal static class PlatformAdapterRegistration
{
    public static IServiceCollection AddWindowsPlatformAdapters(this IServiceCollection services)
    {
        services.AddSingleton<IAppElevationService>(_ => new WindowsAppElevationService(() =>
            Application.Current?.Dispatcher.Invoke(() => Application.Current.Shutdown())));
        services.AddScoped<IWindowFrameCapture, WgcWindowFrameCapture>();
        // One carrier per window scope: the recognizer publishes the frame it recognized and the poller adopts it as the
        // next pixel-difference baseline, so a settled dialogue is not recognized twice.
        services.AddScoped<LatestRecognizedFrame>();
        var appDataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KotobaSenpai");
        var logsDirectory = Path.Combine(appDataRoot, "logs");
        var diagnosticsDirectory = Path.Combine(appDataRoot, "diag");
        var assetCacheDirectory = Path.Combine(appDataRoot, "assets");

        services.AddSingleton<AppUpdateHttpClient>();
        services.AddSingleton<IAssetPackageStore>(_ => new VersionedAssetPackageStore());
        services.AddSingleton<IAssetMigrationService>(sp => new LegacyAssetMigrator(
            sp.GetRequiredService<IAssetPackageStore>()));
        services.AddSingleton<IAssetCatalogSource>(sp => new RemoteAssetCatalogSource(
            sp.GetRequiredService<AppUpdateHttpClient>().Client,
            assetCacheDirectory));
        services.AddSingleton<DualSourceAssetDownloader>(sp => new DualSourceAssetDownloader(
            sp.GetRequiredService<AppUpdateHttpClient>().Client,
            sp.GetRequiredService<IAssetPackageStore>().RootDirectory));
        services.AddSingleton<IAssetPackageManager>(sp => new AssetPackageManager(
            sp.GetRequiredService<IAssetPackageStore>(),
            sp.GetRequiredService<IAssetCatalogSource>(),
            sp.GetRequiredService<DualSourceAssetDownloader>()));

        // One shared text detector per window scope lets Auto orientation probing and horizontal meikiocr reuse one pass.
        services.AddScoped<MeikiTextDetector>(sp => new MeikiTextDetector(
            () => MeikiOcrWordRecognizer.ResolveDetectModelDirectory(sp.GetRequiredService<IAssetPackageStore>()),
            logger: sp.GetRequiredService<ILogger>(),
            packageManager: sp.GetRequiredService<IAssetPackageManager>()));
        services.AddScoped<ITextBoxDetector>(sp => sp.GetRequiredService<MeikiTextDetector>());
        services.AddScoped<IOcrOrientationDetector>(sp => new TextBoxOrientationDetector(
            sp.GetRequiredService<ITextBoxDetector>(),
            sp.GetRequiredService<ILogger>()));
        services.AddScoped<MeikiOcrWordRecognizer>(sp => new MeikiOcrWordRecognizer(
            sp.GetRequiredService<IWindowFrameCapture>(),
            sp.GetRequiredService<ILogger>(),
            sp.GetRequiredService<ISettingsService>(),
            () => MeikiOcrWordRecognizer.ResolveDetectModelDirectory(sp.GetRequiredService<IAssetPackageStore>()),
            () => MeikiOcrWordRecognizer.ResolveRecModelDirectory(sp.GetRequiredService<IAssetPackageStore>()),
            () => MeikiOcrWordRecognizer.ResolvePpOcrV5ModelDirectory(sp.GetRequiredService<IAssetPackageStore>()),
            sp.GetRequiredService<LatestRecognizedFrame>(),
            sp.GetRequiredService<MeikiTextDetector>(),
            sp.GetRequiredService<IAssetPackageManager>()));
        services.AddSingleton<NdlocrLiteModelAvailability>(sp => new NdlocrLiteModelAvailability(
            sp.GetRequiredService<IAssetPackageStore>(),
            sp.GetRequiredService<IAssetPackageManager>()));
        services.AddSingleton<INdlocrLiteModelInstaller>(sp => new NdlocrLiteModelInstaller(
            sp.GetRequiredService<IAssetPackageManager>(),
            sp.GetRequiredService<NdlocrLiteModelAvailability>(),
            sp.GetRequiredService<ILogger>()));
        services.AddScoped<NdlocrLiteWordRecognizer>(sp => new NdlocrLiteWordRecognizer(
            sp.GetRequiredService<IWindowFrameCapture>(),
            sp.GetRequiredService<ILogger>(),
            modelDirectory: null,
            sp.GetRequiredService<LatestRecognizedFrame>(),
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<NdlocrLiteModelAvailability>()));
        services.AddScoped<IWindowWordRecognizer>(sp =>
        {
            var orientationPreferences = sp.GetRequiredService<OcrOrientationPreferences>();
            var availability = sp.GetRequiredService<NdlocrLiteModelAvailability>();
            var router = new RoutingWindowWordRecognizer(
                sp.GetRequiredService<MeikiOcrWordRecognizer>(),
                sp.GetRequiredService<NdlocrLiteWordRecognizer>(),
                () => orientationPreferences.Current,
                ownsChildren: false,
                isVerticalAvailable: () => availability.IsAvailable,
                capture: sp.GetRequiredService<IWindowFrameCapture>(),
                latestRecognizedFrame: sp.GetRequiredService<LatestRecognizedFrame>(),
                orientationDetector: sp.GetRequiredService<IOcrOrientationDetector>(),
                orientationObserver: sp.GetRequiredService<IOcrOrientationObserver>());
            var logger = sp.GetRequiredService<ILogger>();
            var capture = sp.GetRequiredService<IWindowFrameCapture>();
            var latestRecognizedFrame = sp.GetRequiredService<LatestRecognizedFrame>();
            var ankiPreferences = sp.GetRequiredService<AnkiConnectPreferences>();
            var stabilized = new StableWindowWordRecognizer(router, logger: logger);
            return new FullFrameCapturingWordRecognizer(
                stabilized,
                capture,
                latestRecognizedFrame,
                shouldCaptureFullFrame: () =>
                {
                    var cfg = ankiPreferences.Current;
                    return cfg.Enabled && cfg.IncludeScreenshot && !string.IsNullOrWhiteSpace(cfg.ScreenshotField);
                },
                logger: logger);
        });
        services.AddScoped<ITargetWindowTracker, WinEventTargetWindowTracker>();
        services.AddSingleton<ISupportWindowHost, Win32SupportWindowHost>();
        services.AddSingleton<IPopupMouseHook, Win32PopupMouseHook>();
        services.AddSingleton<IOverlayNativeHost>(Win32OverlayNativeHost.Instance);
        services.AddSingleton<IWindowPickerNativeHost>(Win32WindowPickerNativeHost.Instance);
        services.AddScoped<IAutoRecognitionController>(sp => new AutoRecognitionController(
            sp.GetRequiredService<IWindowFrameCapture>(),
            sp.GetRequiredService<ITargetWindowTracker>(),
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<IUiThread>(),
            sp.GetRequiredService<ILogger>(),
            sp.GetRequiredService<LatestRecognizedFrame>()));
        services.AddScoped<IGlobalShortcutRegistrar, Win32GlobalShortcutRegistrar>();

        services.AddSingleton<PhrasePromptBuilder>();
        services.AddSingleton<PhraseResponseParser>();
        services.AddSingleton(_ => LlmHttpClient.Create());
        services.AddSingleton<LlmProtocolRegistry>();
        services.AddSingleton<LlmRequestDispatcher>();
        services.AddSingleton<ILlmModelCatalog, HttpLlmModelCatalog>();
        services.AddSingleton<ILlmPhraseAnalyzer>(sp => new LlmPhraseAnalyzer(
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<LlmRequestDispatcher>(),
            promptBuilder: sp.GetRequiredService<PhrasePromptBuilder>(),
            parser: sp.GetRequiredService<PhraseResponseParser>(),
            diagnostics: sp.GetRequiredService<IDiagnosticReporter>(),
            logger: sp.GetRequiredService<ILogger>()));
        services.AddSingleton<ILlmConnectionDetector>(sp => new LlmConnectionDetector(
            sp.GetRequiredService<LlmRequestDispatcher>(),
            sp.GetRequiredService<LlmProtocolRegistry>(),
            sp.GetRequiredService<SentenceTranslationPreferences>(),
            sp.GetRequiredService<PhrasePromptBuilder>(),
            sp.GetRequiredService<PhraseResponseParser>()));

        // Persistent per-language basic-particle glossaries: the store keeps them across restarts, the generator warms an
        // unknown custom language once through the configured provider.
        services.AddSingleton<IParticleGlossaryStore>(sp => new JsonFileParticleGlossaryStore(
            JsonFileParticleGlossaryStore.DefaultDirectory, sp.GetRequiredService<ILogger>()));
        services.AddSingleton<IParticleGlossaryGenerator>(sp => new LlmParticleGlossaryGenerator(
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<LlmRequestDispatcher>(),
            sp.GetRequiredService<PhraseResponseParser>(),
            sp.GetRequiredService<ILogger>()));

        services.AddSingleton<IDiagnosticReporter>(sp => new FileDiagnosticReporter(
            sp.GetRequiredService<ISettingsService>(), diagnosticsDirectory));
        services.AddSingleton<IDiagnosticBundleExporter>(_ => new DiagnosticBundleExporter(
            logsDirectory, diagnosticsDirectory));

        services.AddSingleton<IJmdictRepository>(sp => new JmdictSqliteRepository(
            () => JmdictSqliteRepository.ResolveDatabasePath(sp.GetRequiredService<IAssetPackageStore>()),
            sp.GetRequiredService<ILogger>()));
        services.AddSingleton<IPitchAccentDictionary>(sp => new PitchAccentSqliteRepository(
            () => PitchAccentSqliteRepository.ResolveDatabasePath(sp.GetRequiredService<IAssetPackageStore>()),
            sp.GetRequiredService<ILogger>()));

        services.AddSingleton<UniDicTokenizer>(sp => new UniDicTokenizer(
            sp.GetRequiredService<ILogger>(),
            sp.GetRequiredService<IAssetPackageStore>(),
            sp.GetRequiredService<IAssetPackageManager>()));
        services.AddSingleton<ITokenizer>(sp => sp.GetRequiredService<UniDicTokenizer>());
        services.AddSingleton<IWordPitchLookup>(sp => sp.GetRequiredService<UniDicTokenizer>());
        services.AddSingleton<OnnxPitchAccentPredictor>(sp => OnnxPitchAccentPredictor.CreateOrDisabled(
            sp.GetRequiredService<ILogger>(),
            () => OnnxPitchAccentPredictor.ResolveModelDirectory(null, sp.GetRequiredService<IAssetPackageStore>()),
            sp.GetRequiredService<IAssetPackageManager>()));
        services.AddSingleton<INeuralPitchPredictor>(sp => sp.GetRequiredService<OnnxPitchAccentPredictor>());
        services.AddSingleton<IUniDicDictionaryInstaller>(sp => new UniDicDictionaryInstaller(
            sp.GetRequiredService<IAssetPackageStore>()));

        services.AddSingleton<ISettingsService>(_ => new SettingsService());

        services.AddSingleton(_ => new LogRetentionPolicy(logsDirectory));
        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<ISettingsService>();
            return new FileLogger(logsDirectory, () => LogConfiguration.LoadMinimumLevel(settings),
                sp.GetRequiredService<LogRetentionPolicy>());
        });
        services.AddSingleton<ILogger>(sp => sp.GetRequiredService<FileLogger>());

        services.AddSingleton<AnkiConnectHttpClientHandle>();
        services.AddSingleton<IAnkiConnectClient>(sp => new AnkiConnectHttpClient(
            sp.GetRequiredService<AnkiConnectHttpClientHandle>().Client));
        services.AddScoped<IAnkiScreenshotProvider>(sp => new LatestFrameAnkiScreenshotProvider(
            sp.GetRequiredService<LatestRecognizedFrame>(),
            sp.GetRequiredService<ILogger>()));
        services.AddSingleton<IAudioMp3Transcoder>(sp => new MediaFoundationMp3Transcoder(
            sp.GetRequiredService<ILogger>()));
        services.AddSingleton<IAnkiAudioProvider>(sp => new VoicevoxAnkiAudioProvider(
            sp.GetRequiredService<SpeechPlaybackCoordinator>(),
            sp.GetRequiredService<IAudioMp3Transcoder>(),
            sp.GetRequiredService<ILogger>()));
        services.AddSingleton<VoicevoxNemoSynthesizer>(sp => new VoicevoxNemoSynthesizer(
            sp.GetRequiredService<ILogger>(),
            sp.GetRequiredService<IAssetPackageStore>(),
            sp.GetRequiredService<IAssetPackageManager>()));
        services.AddSingleton<ISpeechSynthesizer>(sp => sp.GetRequiredService<VoicevoxNemoSynthesizer>());
        services.AddSingleton<IAudioPlayer, WaveOutAudioPlayer>();
        services.AddSingleton<IVoicePackInstaller>(sp => new VoicevoxVoicePackInstaller(
            sp.GetRequiredService<IAssetPackageManager>(),
            sp.GetRequiredService<VoicevoxNemoSynthesizer>(),
            sp.GetRequiredService<ILogger>()));
        services.AddScoped<IAppUpdateSource>(sp => new GitHubAppUpdateSource(
            sp.GetRequiredService<AppUpdateHttpClient>().Client,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KotobaSenpai", "updates"),
            ownsHttpClient: false));
        services.AddScoped<IAppUpdateInstaller>(_ => new InnoSetupUpdateInstaller(AppContext.BaseDirectory));
        return services;
    }
}

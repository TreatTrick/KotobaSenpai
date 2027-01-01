using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Diagnostics;
using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Session;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Speech;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.TextAnalysis;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Core.Workflow;
using Microsoft.Extensions.DependencyInjection;

namespace KotobaSenpai.App.Composition;

/// <summary>Registers platform-independent Core domain workflows, grouping, and preference services.</summary>
internal static class CoreDomainRegistration
{
    public static IServiceCollection AddCoreDomainServices(this IServiceCollection services)
    {
        services.AddScoped<SessionEpoch>();
        services.AddSingleton<IOverlayWindowRegistry, OverlayWindowRegistry>();

        services.AddSingleton<LlmAnalysisPreferences>();
        services.AddSingleton<LlmConfigurationService>();
        services.AddSingleton<SentenceSegmenter>();
        services.AddSingleton<LocalSegmentAnalyzer>();
        services.AddSingleton(sp => new SentenceTokenBuilder(sp.GetRequiredService<LocalSegmentAnalyzer>()));
        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<ISettingsService>();
            return new ParticleGlossaryService(
                sp.GetRequiredService<IParticleGlossaryStore>(),
                sp.GetRequiredService<IParticleGlossaryGenerator>(),
                sp.GetRequiredService<ILogger>(),
                () => LlmConfiguration.Read(settings).Fingerprint());
        });
        services.AddScoped(sp => new PhraseAnalysisOrchestrator(
            sp.GetRequiredService<ILlmPhraseAnalyzer>(),
            sp.GetRequiredService<SentenceSegmenter>(),
            sp.GetRequiredService<SentenceTokenBuilder>(),
            sp.GetRequiredService<IExplanationLanguagePreferences>(),
            sp.GetRequiredService<ILogger>(),
            sp.GetRequiredService<SentenceTranslationPreferences>(),
            sp.GetRequiredService<SessionEpoch>(),
            sp.GetRequiredService<ParticleGlossaryService>(),
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<LlmAnalysisPreferences>()));

        services.AddSingleton<IOcrLineAuthenticityFilter, OcrLineAuthenticityFilter>();
        services.AddScoped(sp => new WordOverlayApplicationService(
            sp.GetRequiredService<IWindowWordRecognizer>(),
            sp.GetRequiredService<IOcrWordGroupingService>(),
            sp.GetRequiredService<IOverlayRenderer>(),
            sp.GetRequiredService<PhraseAnalysisOrchestrator>(),
            new WordOverlayWorkflowOptions(
                Diagnostics: sp.GetRequiredService<IDiagnosticReporter>(),
                Settings: sp.GetRequiredService<ISettingsService>(),
                Tracker: sp.GetRequiredService<ITargetWindowTracker>(),
                ExplanationLanguage: sp.GetRequiredService<IExplanationLanguagePreferences>(),
                SentenceTranslation: sp.GetRequiredService<SentenceTranslationPreferences>(),
                PitchResolver: sp.GetRequiredService<WordPitchResolver>(),
                LineAuthenticityFilter: sp.GetRequiredService<IOcrLineAuthenticityFilter>(),
                OcrOrientation: sp.GetRequiredService<OcrOrientationPreferences>(),
                LlmPreferences: sp.GetRequiredService<LlmAnalysisPreferences>())));
        services.AddScoped<RecognitionSessionController>();

        services.AddSingleton<IBatchDictionaryLookup, JmdictLookupService>();
        services.AddSingleton<ITokenSpanResolver, TokenBoundarySpanResolver>();
        services.AddSingleton<WordPitchResolver>();

        services.AddSingleton<IOcrWordGroupingService>(sp => new WordGroupingService(
            sp.GetRequiredService<LocalSegmentAnalyzer>(),
            sp.GetRequiredService<SentenceSegmenter>()));

        services.AddSingleton<CaptureBorderPreferences>();
        services.AddSingleton<SentenceTranslationPreferences>();
        services.AddSingleton<OcrOrientationPreferences>();
        services.AddSingleton<SceneRecommendationPreferences>();
        services.AddScoped<VerticalSceneRecommendationPolicy>();
        services.AddSingleton<SpeechPreferences>();
        services.AddSingleton<SpeechPlaybackCoordinator>();
        services.AddSingleton<AnkiConnectPreferences>();
        services.AddScoped<AnkiExportCoordinator>();
        return services;
    }
}

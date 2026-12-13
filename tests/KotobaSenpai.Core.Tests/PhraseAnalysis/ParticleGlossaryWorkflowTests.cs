using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.Tests.PhraseAnalysis;

public sealed class ParticleGlossaryWorkflowTests
{
    [Fact]
    public void The_first_recognition_in_an_uncached_language_keeps_particles_and_starts_one_warmup()
    {
        var generator = new ParticleGlossaryServiceTests.FakeGenerator();
        using var service = new ParticleGlossaryService(new ParticleGlossaryServiceTests.FakeStore(), generator);
        var orchestrator = Create(new NoWordAnalyzer(), new FixedLanguage("French"), service);

        var plan = orchestrator.PrepareAnalysis(Guid.NewGuid(), [Line("友達は")]);

        var request = Assert.Single(plan.Requests);
        Assert.False(request.SkipsBasicParticles);
        Assert.Null(request.BasicGlossary);
        Assert.True(Assert.Single(request.LocalSpans, span => span.Surface == "は").SkipLlmWordMeaning);
        Assert.Equal(1, generator.CallCount);
    }

    [Fact]
    public async Task Later_sentences_skip_particles_and_resolve_them_from_the_warmed_glossary()
    {
        var generator = new ParticleGlossaryServiceTests.FakeGenerator();
        using var service = new ParticleGlossaryService(new ParticleGlossaryServiceTests.FakeStore(), generator);
        var orchestrator = Create(new NoWordAnalyzer(), new FixedLanguage("French"), service);

        var firstPlan = orchestrator.PrepareAnalysis(Guid.NewGuid(), [Line("友達は")]);
        var firstRun = await orchestrator.AnalyzeAsync(firstPlan);
        Assert.False(Assert.Single(firstPlan.Requests).SkipsBasicParticles);
        Assert.Empty(firstRun.Words);

        generator.Complete(ParticleGlossaryServiceTests.CompleteGlossary("marqueur"));
        await WaitForWarmupAsync(service, "French");

        var warmedPlan = orchestrator.PrepareAnalysis(Guid.NewGuid(), [Line("友達は")]);
        Assert.True(Assert.Single(warmedPlan.Requests).SkipsBasicParticles);
        var warmedRun = await orchestrator.AnalyzeAsync(warmedPlan);

        var particle = Assert.Single(warmedRun.Words, word => word.Headword == "は");
        Assert.Equal("marqueur", particle.Meaning);
        Assert.Single(warmedRun.SuccessfulSegmentIds);
        Assert.Equal(1, generator.CallCount);
    }

    [Fact]
    public void Saving_a_custom_language_without_recognition_never_calls_the_generator()
    {
        var generator = new ParticleGlossaryServiceTests.FakeGenerator();
        using var service = new ParticleGlossaryService(new ParticleGlossaryServiceTests.FakeStore(), generator);
        var language = new FixedLanguage("English");
        var orchestrator = Create(new NoWordAnalyzer(), language, service);

        Assert.True(language.TrySave("Korean"));
        Assert.Equal(0, generator.CallCount);

        // Only an actual recognition warms the glossary for the newly selected language.
        var plan = orchestrator.PrepareAnalysis(Guid.NewGuid(), [Line("友達は")]);
        Assert.Equal("Korean", Assert.Single(plan.Requests).ExplanationLanguage);
        Assert.Equal(1, generator.CallCount);
    }

    [Fact]
    public void A_frame_with_no_japanese_text_never_starts_a_warmup()
    {
        var generator = new ParticleGlossaryServiceTests.FakeGenerator();
        using var service = new ParticleGlossaryService(new ParticleGlossaryServiceTests.FakeStore(), generator);
        var orchestrator = Create(new NoWordAnalyzer(), new FixedLanguage("French"), service);

        var plan = orchestrator.PrepareAnalysis(Guid.NewGuid(), [Line("123")]);

        Assert.Empty(plan.Requests);
        Assert.Equal(0, generator.CallCount);
    }

    private static async Task WaitForWarmupAsync(ParticleGlossaryService service, string language)
    {
        if (service.PendingWarmup(language) is { } pending)
            await pending.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static PhraseAnalysisOrchestrator Create(
        ILlmPhraseAnalyzer analyzer, IExplanationLanguagePreferences language, ParticleGlossaryService glossary)
        => new(analyzer, new SentenceSegmenter(), Builder(), language, particleGlossary: glossary);

    private static SentenceTokenBuilder Builder()
        => new(
            new SentenceTokenBuilderParticleTests.ScriptedTokenizer(
            [
                ("私", "代名詞"), ("は", "助詞"), ("友達", "名詞"), ("と", "助詞"), ("も", "助詞"),
                ("会っ", "動詞"), ("た", "助動詞"),
            ]),
            new SentenceTokenBuilderParticleTests.PerTokenSpanResolver(mergeFirstTwoTokens: false));

    private static OcrLine Line(string text)
        => new(text.Select((character, index) => new OcrWord(character.ToString(), new ScreenRect(index * 10, 0, 10, 20))).ToArray());

    /// <summary>Emulates a provider that answers with no word meanings at all.</summary>
    private sealed class NoWordAnalyzer : ILlmPhraseAnalyzer
    {
        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
    }

    private sealed class FixedLanguage(string initial) : IExplanationLanguagePreferences
    {
        private string _effective = initial;

        public string? CustomLanguage { get; private set; }

        public string EffectiveLanguage => _effective;

        public event EventHandler? EffectiveLanguageChanged;

        public bool TrySave(string? language)
        {
            CustomLanguage = language;
            _effective = string.IsNullOrWhiteSpace(language) ? "English" : language.Trim();
            EffectiveLanguageChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
    }
}

using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.TextAnalysis;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Core.Workflow;
using KotobaSenpai.TestSupport;

namespace KotobaSenpai.Core.Tests.PhraseAnalysis;

public sealed class LocalDictionaryModeTests
{
    [Fact]
    public void LlmAnalysisPreferences_defaults_to_true_and_publishes_changes()
    {
        var settings = new MemorySettings();
        var prefs = new LlmAnalysisPreferences(settings);
        var events = 0;
        prefs.Changed += (_, _) => events++;

        Assert.True(prefs.Enabled);
        prefs.Enabled = true;
        Assert.Equal(0, events);

        prefs.Enabled = false;
        Assert.False(prefs.Enabled);
        Assert.Equal("false", settings.GetValue(LlmSettingsKeys.Enabled));
        Assert.Equal(1, events);

        var reloaded = new LlmAnalysisPreferences(settings);
        Assert.False(reloaded.Enabled);

        prefs.Enabled = true;
        Assert.True(prefs.Enabled);
        Assert.Equal("true", settings.GetValue(LlmSettingsKeys.Enabled));
        Assert.Equal(2, events);
    }

    [Theory]
    [InlineData("", "key", "model", false)]
    [InlineData("https://api.example.com", " ", "model", false)]
    [InlineData("https://api.example.com", "key", "", false)]
    [InlineData("https://api.example.com", "key", "model", true)]
    public void LlmConfiguration_IsConfigured_requires_endpoint_key_and_model(
        string endpoint, string apiKey, string model, bool expected)
    {
        var config = new LlmConfiguration(LlmProtocolIds.OpenAiResponses, endpoint, apiKey, model);
        Assert.Equal(expected, config.IsConfigured);
    }

    [Fact]
    public void Builder_prioritizes_lookup_key_and_hiragana_reading_deduplicates_and_formats_senses()
    {
        var token = MakeToken("食べる", "食べる", "タベル", pos1: "動詞");
        var wrongEntry = new DictionaryEntry(
            "別語",
            "べつご",
            [new DictionarySense(["n"], ["unrelated"])]);
        var exactEntry = new DictionaryEntry(
            "食べる",
            "たべる",
            [
                new DictionarySense(["v1"], ["to eat", "to eat", "to consume"]),
                new DictionarySense(["v1"], ["to live on", "to make a living"]),
                new DictionarySense(["v1"], ["to live on", "to make a living"]), // duplicate sense line
                new DictionarySense(["v1"], ["sense three"]),
                new DictionarySense(["v1"], ["sense four"]),
                new DictionarySense(["v1"], ["sense five"]),
                new DictionarySense(["v1"], ["sense six should be capped"]),
            ]);
        var span = new LookupSpan([token], "食べる", [wrongEntry, exactEntry]);
        var segment = new AnalyzedSegment(
            new SentenceSegment([0]),
            "食べる",
            [],
            [new AnalyzedSpan(2, span, [0], [new ScreenRect(0, 0, 30, 20)], [])]);

        var word = Assert.Single(LocalDictionaryWordMeaningBuilder.Build([segment]));
        Assert.Equal("食べる", word.Headword);
        Assert.Equal("タベル", word.Reading);
        Assert.Equal("動詞", word.Pos);
        Assert.Equal(string.Empty, word.Grammar);
        Assert.Equal(segment.Segment.SegmentId, word.SegmentId);
        Assert.Equal(2, word.SpanIndex);
        Assert.Equal(
            "1. to eat; to consume\n2. to live on; to make a living\n3. sense three\n4. sense four\n5. sense five",
            word.Meaning);
    }

    [Fact]
    public void Builder_uses_jmdict_pos_fallback_for_wildcard_or_auxiliary_symbol_and_omits_empty_spans()
    {
        var singleSenseToken = MakeToken("猫", "猫", "ネコ", pos1: "*");
        var singleSenseEntry = new DictionaryEntry("猫", "ねこ", [new DictionarySense(["n", "adj-no"], ["cat", "feline"])]);
        var singleSpan = new LookupSpan([singleSenseToken], "猫", [singleSenseEntry]);

        var unknownToken = MakeToken("未知", "未知", "ミチ", pos1: "名詞");
        var unknownSpan = new LookupSpan([unknownToken], "未知", []);

        var auxToken = MakeToken("。", "。", "", pos1: "\u88DC\u52A9\u8A18\u53F7");
        var auxEntry = new DictionaryEntry("。", "", [new DictionarySense(["punct"], ["period"])]);
        var auxSpan = new LookupSpan([auxToken], "。", [auxEntry]);

        var segment = new AnalyzedSegment(
            new SentenceSegment([0]),
            "猫未知。",
            [],
            [
                new AnalyzedSpan(0, singleSpan, [0], [new ScreenRect(0, 0, 10, 10)], []),
                new AnalyzedSpan(1, unknownSpan, [1], [new ScreenRect(10, 0, 10, 10)], []),
                new AnalyzedSpan(2, auxSpan, [2], [new ScreenRect(20, 0, 10, 10)], []),
            ]);

        var words = LocalDictionaryWordMeaningBuilder.Build([segment]);
        Assert.Equal(2, words.Count);
        Assert.Equal("cat; feline", words[0].Meaning);
        Assert.Equal("n, adj-no", words[0].Pos);
        Assert.Equal("punct", words[1].Pos);
    }

    [Fact]
    public void Builder_truncates_meaning_to_max_meaning_length()
    {
        var longGloss = new string('a', ParsedWordMeaning.MaxMeaningLength + 40);
        var token = MakeToken("語", "語", "ゴ", pos1: "名詞");
        var entry = new DictionaryEntry("語", "ご", [new DictionarySense(["n"], [longGloss])]);
        var span = new LookupSpan([token], "語", [entry]);
        var segment = new AnalyzedSegment(
            new SentenceSegment([0]),
            "語",
            [],
            [new AnalyzedSpan(0, span, [0], [new ScreenRect(0, 0, 10, 10)], [])]);

        var word = Assert.Single(LocalDictionaryWordMeaningBuilder.Build([segment]));
        Assert.Equal(ParsedWordMeaning.MaxMeaningLength, word.Meaning.Length);
        Assert.EndsWith("\u2026", word.Meaning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Orchestrator_bypasses_llm_and_glossary_when_disabled_and_emits_unavailable_sentence()
    {
        var settings = new MemorySettings(enabled: false, configured: true);
        var prefs = new LlmAnalysisPreferences(settings);
        var analyzer = new CountingAnalyzer();
        var generator = new ParticleGlossaryServiceTests.FakeGenerator();
        using var glossary = new ParticleGlossaryService(new ParticleGlossaryServiceTests.FakeStore(), generator);
        using var orchestrator = CreateOrchestrator(analyzer, settings, prefs, glossary);

        var plan = orchestrator.PrepareAnalysis(Guid.NewGuid(), [Line("友達は")]);
        Assert.True(plan.IsLocalDictionaryMode);
        Assert.Empty(plan.Requests);
        Assert.Equal(0, generator.CallCount);

        var preview = orchestrator.GetCachedAnalysis(plan);
        var run = await orchestrator.AnalyzeAsync(plan);

        Assert.Equal(0, analyzer.CallCount);
        Assert.Equal(0, generator.CallCount);
        Assert.Equal(PhraseAnalysisOutcome.Success, run.Outcome);
        Assert.Null(run.Warning);
        Assert.Single(run.SuccessfulSegmentIds);
        Assert.Equal(run.Words.Count, preview.Words.Count);
        Assert.Contains(run.Words, word => word.Headword == "友達" && word.Meaning == "friend");
        Assert.Contains(run.Words, word => word.Headword == "は" && word.Meaning == "topic marker");

        var sentence = Assert.Single(run.Sentences);
        Assert.Equal("友達は", sentence.SourceText);
        Assert.False(sentence.Requested);
        Assert.Null(sentence.Translation);
        Assert.Equal(SentenceTranslationState.LlmUnavailable, sentence.State);
    }

    [Fact]
    public async Task Orchestrator_enters_local_mode_when_enabled_but_llm_config_is_incomplete()
    {
        var settings = new MemorySettings(enabled: true, configured: false);
        var prefs = new LlmAnalysisPreferences(settings);
        var analyzer = new CountingAnalyzer();
        using var orchestrator = CreateOrchestrator(analyzer, settings, prefs);

        var plan = orchestrator.PrepareAnalysis(Guid.NewGuid(), [Line("友達は")]);
        var run = await orchestrator.AnalyzeAsync(plan);

        Assert.True(plan.IsLocalDictionaryMode);
        Assert.Equal(0, analyzer.CallCount);
        Assert.Equal(PhraseAnalysisOutcome.Success, run.Outcome);
        Assert.Null(run.Warning);
        Assert.Contains(run.Words, word => word.Headword == "友達" && word.Meaning == "friend");
        Assert.Equal(SentenceTranslationState.LlmUnavailable, Assert.Single(run.Sentences).State);
    }

    [Fact]
    public async Task Toggling_llm_preference_invalidates_workflow_cache_and_switches_mode()
    {
        var settings = new MemorySettings(enabled: true, configured: true);
        var prefs = new LlmAnalysisPreferences(settings);
        var analyzer = new CountingAnalyzer();
        using var orchestrator = CreateOrchestrator(analyzer, settings, prefs);
        var overlay = new RecordingOverlay();
        var recognizer = new FixedRecognizer(Line("友達は"));
        using var service = new WordOverlayApplicationService(
            recognizer,
            new StubGrouping(),
            overlay,
            orchestrator,
            new WordOverlayWorkflowOptions(Settings: settings, LlmPreferences: prefs));
        var target = new WindowTarget(new WindowHandle(1), "Test", new ScreenRect(0, 0, 200, 100));

        // First call runs cloud LLM.
        await service.RecognizeChangedAndShowAsync(target);
        Assert.Equal(1, analyzer.CallCount);

        // Same frame deduplicates while still in cloud mode.
        await service.RecognizeChangedAndShowAsync(target);
        Assert.Equal(1, analyzer.CallCount);

        // Switch to local mode: cache is invalidated and next recognition bypasses LLM.
        prefs.Enabled = false;
        await service.RecognizeChangedAndShowAsync(target);
        Assert.Equal(1, analyzer.CallCount);
        var localSentence = overlay.LastSession?.GetSentenceTranslation(new SentenceSegment([0]).SegmentId);
        Assert.NotNull(localSentence);
        Assert.Equal(SentenceTranslationState.LlmUnavailable, localSentence!.State);

        // Switch back to cloud mode: cache is invalidated and next recognition calls LLM again.
        prefs.Enabled = true;
        await service.RecognizeChangedAndShowAsync(target);
        Assert.Equal(2, analyzer.CallCount);
    }

    private static PhraseAnalysisOrchestrator CreateOrchestrator(
        ILlmPhraseAnalyzer analyzer,
        ISettingsService settings,
        LlmAnalysisPreferences prefs,
        ParticleGlossaryService? glossary = null)
    {
        var tokenizer = new ScriptedTokenizer([("友達", "名詞"), ("は", "助詞")]);
        var resolver = new ScriptedSpanResolver(new Dictionary<string, IReadOnlyList<DictionaryEntry>>(StringComparer.Ordinal)
        {
            ["友達"] = [new DictionaryEntry("友達", "ともだち", [new DictionarySense(["n"], ["friend"])])],
            ["は"] = [new DictionaryEntry("は", "は", [new DictionarySense(["prt"], ["topic marker"])])],
        });
        return new PhraseAnalysisOrchestrator(
            analyzer,
            new SentenceSegmenter(),
            new SentenceTokenBuilder(tokenizer, resolver),
            logger: null,
            sentenceTranslation: null,
            sessionEpoch: null,
            particleGlossary: glossary,
            settings: settings,
            llmPreferences: prefs);
    }

    private static Token MakeToken(string surface, string lemma, string reading, string pos1)
        => new(surface, lemma, lemma, reading, reading, reading, new PartsOfSpeech(pos1, "", "", ""), "", "", "", 0);

    private static OcrLine Line(string text)
        => new(text.Select((ch, i) => new OcrWord(ch.ToString(), new ScreenRect(i * 10, 0, 10, 20))).ToArray());

    private sealed class MemorySettings : SettingsStub
    {
        private readonly Dictionary<string, string?> _values = [];

        public MemorySettings(bool enabled = true, bool configured = true)
        {
            _values[LlmSettingsKeys.Enabled] = enabled ? "true" : "false";
            _values[LlmSettingsKeys.Protocol] = LlmProtocolIds.OpenAiResponses;
            if (configured)
            {
                _values[LlmSettingsKeys.Endpoint] = "https://api.example.com/v1";
                _values[LlmSettingsKeys.ApiKey] = "test-key";
                _values[LlmSettingsKeys.Model] = "test-model";
            }
        }

        public override string? GetValue(string key) => _values.GetValueOrDefault(key);
        public override void SetValue(string key, string? value) => _values[key] = value;
    }

    private sealed class CountingAnalyzer : ILlmPhraseAnalyzer
    {
        public int CallCount { get; private set; }

        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, [])
            {
                Translation = "Friend is",
            });
        }
    }

    private sealed class ScriptedTokenizer((string Surface, string Pos1)[] items) : ITokenizer
    {
        public IReadOnlyList<Token> Tokenize(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return [];
            var result = new List<Token>();
            var offset = 0;
            foreach (var (surface, pos1) in items)
            {
                var idx = text.IndexOf(surface, offset, StringComparison.Ordinal);
                if (idx < 0) continue;
                result.Add(new Token(surface, surface, surface, surface, surface, surface,
                    new PartsOfSpeech(pos1, "", "", ""), "", "", "", idx));
                offset = idx + surface.Length;
            }
            return result;
        }
    }

    private sealed class ScriptedSpanResolver(IReadOnlyDictionary<string, IReadOnlyList<DictionaryEntry>> entriesBySurface)
        : ITokenSpanResolver
    {
        public IReadOnlyList<LookupSpan> Resolve(IReadOnlyList<Token> tokens)
            => tokens.Select(t => new LookupSpan(
                [t],
                t.Lemma,
                entriesBySurface.TryGetValue(t.Surface, out var entries) ? entries : [])).ToArray();
    }

    private sealed class FixedRecognizer(OcrLine line) : IWindowWordRecognizer
    {
        public Task<WordRecognitionResult> RecognizeAsync(
            Guid recognitionId, WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? regionPixels = null)
            => Task.FromResult(new WordRecognitionResult(200, 100, [line]));
    }

    private sealed class StubGrouping : IOcrWordGroupingService
    {
        public IReadOnlyList<GroupedWord> Group(IReadOnlyList<AnalyzedSegment> segments) => [];
        public IReadOnlyList<GroupedWord> Group(IReadOnlyList<OcrLine> lines, IReadOnlyList<SentenceSegment>? segments = null) => [];
    }

    private sealed class RecordingOverlay : IOverlayRenderer
    {
        public WordOverlaySession? LastSession { get; private set; }

        public void Show(WordOverlaySession session, Func<bool>? canRender = null)
        {
            if (canRender is null || canRender())
                LastSession = session;
        }

        public void Hide() { }
        public void Suspend() { }
        public void Dispose() { }
    }
}

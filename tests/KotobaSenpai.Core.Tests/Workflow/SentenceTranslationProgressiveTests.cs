using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.TestSupport;

namespace KotobaSenpai.Core.Tests.Workflow;

public sealed class SentenceTranslationProgressiveTests
{
    [Fact]
    public void Preview_emits_pending_sentence_entries_when_llm_translation_is_enabled()
    {
        var settings = new MemorySettings(translationEnabled: true);
        using var orchestrator = CreateOrchestrator(new TimeoutAnalyzer(), settings, new SentenceTranslationPreferences(settings));
        var plan = orchestrator.PrepareAnalysis(Guid.NewGuid(), [Line("今日は雨です。", y: 0)]);

        var preview = orchestrator.GetCachedAnalysis(plan);
        Assert.Empty(preview.SuccessfulSegmentIds);
        var sentence = Assert.Single(preview.Sentences);
        Assert.Equal("今日は雨です。", sentence.SourceText);
        Assert.True(sentence.Requested);
        Assert.Null(sentence.Translation);
        Assert.Equal(SentenceTranslationState.Pending, sentence.State);
    }

    [Fact]
    public void Preview_emits_ready_unrequested_sentence_entries_when_translation_is_disabled()
    {
        var settings = new MemorySettings(translationEnabled: false);
        using var orchestrator = CreateOrchestrator(new TimeoutAnalyzer(), settings, new SentenceTranslationPreferences(settings));
        var plan = orchestrator.PrepareAnalysis(Guid.NewGuid(), [Line("今日は雨です。", y: 0)]);

        var preview = orchestrator.GetCachedAnalysis(plan);
        Assert.Empty(preview.SuccessfulSegmentIds);
        var sentence = Assert.Single(preview.Sentences);
        Assert.Equal("今日は雨です。", sentence.SourceText);
        Assert.False(sentence.Requested);
        Assert.Null(sentence.Translation);
        Assert.Equal(SentenceTranslationState.Ready, sentence.State);
    }

    [Fact]
    public async Task Progressive_partial_run_keeps_pending_segment_source_text_alongside_completed_translation()
    {
        var settings = new MemorySettings(translationEnabled: true);
        var analyzer = new ControlledAnalyzer();
        using var orchestrator = CreateOrchestrator(analyzer, settings, new SentenceTranslationPreferences(settings));
        var plan = orchestrator.PrepareAnalysis(Guid.NewGuid(),
        [
            Line("今日は雨です。", y: 0),
            Line("明日は晴れです。", y: 120),
        ]);
        Assert.Equal(2, plan.Requests.Count);

        var partialObserved = new TaskCompletionSource<PhraseAnalysisRun>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runTask = orchestrator.AnalyzeAsync(plan, CancellationToken.None, partial =>
        {
            partialObserved.TrySetResult(partial);
        });

        analyzer.Complete("今日は雨です。", new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, [])
        {
            Translation = "It is raining today.",
        });

        var partial = await partialObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(partial.SuccessfulSegmentIds);
        Assert.Equal(2, partial.Sentences.Count);

        var first = Assert.Single(partial.Sentences, s => s.SourceText == "今日は雨です。");
        Assert.Equal(SentenceTranslationState.Ready, first.State);
        Assert.Equal("It is raining today.", first.Translation);
        Assert.Contains(first.SegmentId, partial.SuccessfulSegmentIds);

        var second = Assert.Single(partial.Sentences, s => s.SourceText == "明日は晴れです。");
        Assert.Equal(SentenceTranslationState.Pending, second.State);
        Assert.Null(second.Translation);
        Assert.DoesNotContain(second.SegmentId, partial.SuccessfulSegmentIds);

        analyzer.Complete("明日は晴れです。", new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, [])
        {
            Translation = "It will be sunny tomorrow.",
        });

        var final = await runTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, final.SuccessfulSegmentIds.Count);
        Assert.All(final.Sentences, s => Assert.Equal(SentenceTranslationState.Ready, s.State));
    }

    [Fact]
    public async Task Failed_llm_segment_retains_original_text_without_marking_segment_successful()
    {
        var settings = new MemorySettings(translationEnabled: true);
        using var orchestrator = CreateOrchestrator(new TimeoutAnalyzer(), settings, new SentenceTranslationPreferences(settings));
        var plan = orchestrator.PrepareAnalysis(Guid.NewGuid(), [Line("今日は雨です。", y: 0)]);

        var run = await orchestrator.AnalyzeAsync(plan);
        Assert.Equal(PhraseAnalysisOutcome.Timeout, run.Outcome);
        Assert.Empty(run.SuccessfulSegmentIds);

        var sentence = Assert.Single(run.Sentences);
        Assert.Equal("今日は雨です。", sentence.SourceText);
        Assert.True(sentence.Requested);
        Assert.Null(sentence.Translation);
        Assert.Equal(SentenceTranslationState.Ready, sentence.State);
    }

    private static PhraseAnalysisOrchestrator CreateOrchestrator(
        ILlmPhraseAnalyzer analyzer,
        ISettingsService settings,
        SentenceTranslationPreferences translationPrefs)
    {
        return new PhraseAnalysisOrchestrator(
            analyzer,
            new SentenceSegmenter(),
            new SentenceTokenBuilder(new WholeLineTokenizer(), new EmptySpanResolver()),
            logger: null,
            sentenceTranslation: translationPrefs,
            settings: settings,
            llmPreferences: new LlmAnalysisPreferences(settings));
    }

    private static OcrLine Line(string text, int y)
        => new(text.Select((ch, i) => new OcrWord(ch.ToString(), new ScreenRect(i * 12, y, 12, 20))).ToArray());

    private sealed class MemorySettings : SettingsStub
    {
        private readonly Dictionary<string, string?> _values = [];

        public MemorySettings(bool translationEnabled)
        {
            _values[LlmSettingsKeys.Enabled] = "true";
            _values[LlmSettingsKeys.Protocol] = LlmProtocolIds.OpenAiResponses;
            _values[LlmSettingsKeys.Endpoint] = "https://api.example.com/v1";
            _values[LlmSettingsKeys.ApiKey] = "test-key";
            _values[LlmSettingsKeys.Model] = "test-model";
            _values[SentenceTranslationPreferences.EnabledKey] = translationEnabled ? "true" : "false";
        }

        public override string? GetValue(string key) => _values.GetValueOrDefault(key);
        public override void SetValue(string key, string? value) => _values[key] = value;
    }

    private sealed class TimeoutAnalyzer : ILlmPhraseAnalyzer
    {
        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Timeout, [], "Timed out."));
    }

    private sealed class ControlledAnalyzer : ILlmPhraseAnalyzer
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, TaskCompletionSource<PhraseAnalysisResult>> _pending = new(StringComparer.Ordinal);

        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
            => GetSource(request.SegmentText).Task;

        public void Complete(string segmentText, PhraseAnalysisResult result)
            => GetSource(segmentText).TrySetResult(result);

        private TaskCompletionSource<PhraseAnalysisResult> GetSource(string segmentText)
        {
            lock (_gate)
            {
                if (!_pending.TryGetValue(segmentText, out var tcs))
                {
                    tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    _pending[segmentText] = tcs;
                }
                return tcs;
            }
        }
    }

    private sealed class WholeLineTokenizer : ITokenizer
    {
        public IReadOnlyList<Token> Tokenize(string? text)
            => string.IsNullOrEmpty(text)
                ? []
                : [new Token(text, text, text, text, text, text, new PartsOfSpeech("名詞", "", "", ""), "", "", "", 0)];
    }

    private sealed class EmptySpanResolver : ITokenSpanResolver
    {
        public IReadOnlyList<LookupSpan> Resolve(IReadOnlyList<Token> tokens)
            => tokens.Select(t => new LookupSpan([t], t.Lemma, [])).ToArray();
    }
}

using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.Tests.PhraseAnalysis;

public sealed class PhraseAnalysisProgressivePublishingTests
{
    [Fact]
    public async Task Multi_segment_batches_report_each_finished_segment_before_the_slowest_one()
    {
        var analyzer = new StagedAnalyzer("一。", "二。");
        var orchestrator = Create(analyzer);
        var progress = new List<PhraseAnalysisRun>();
        var signalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnProgress(PhraseAnalysisRun run)
        {
            lock (progress) progress.Add(run);
            signalled.TrySetResult();
        }

        var runTask = orchestrator.AnalyzeAsync(Plan(orchestrator, [Line("一。"), Line("二。", 30)]),
            onProgress: OnProgress);
        var first = await analyzer.WaitForAsync("一。");
        var second = await analyzer.WaitForAsync("二。");
        Assert.Empty(progress);

        first.SetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
        await signalled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        second.SetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
        var run = await runTask.WaitAsync(TimeSpan.FromSeconds(10));

        var partial = Assert.Single(progress);
        Assert.Equal(["一。", "二。"], partial.Sentences.Select(sentence => sentence.SourceText));
        Assert.Equal([SentenceTranslationState.Ready, SentenceTranslationState.Pending],
            partial.Sentences.Select(sentence => sentence.State));
        Assert.Single(partial.SuccessfulSegmentIds);
        Assert.Equal(["一。", "二。"], run.Sentences.Select(sentence => sentence.SourceText));
        Assert.Null(run.Warning);
    }

    [Fact]
    public async Task A_single_uncached_segment_keeps_the_exact_single_refresh_semantics()
    {
        var orchestrator = Create(new StagedAnalyzer());
        var progress = new List<PhraseAnalysisRun>();
        var run = await orchestrator.AnalyzeAsync(Plan(orchestrator, [Line("一。")]), onProgress: progress.Add);

        Assert.Empty(progress);
        Assert.Single(run.Sentences);
    }

    [Fact]
    public async Task Progressive_runs_keep_cached_segments_and_never_report_pending_ones()
    {
        var analyzer = new StagedAnalyzer("二。", "三。");
        var orchestrator = Create(analyzer);
        await orchestrator.AnalyzeAsync(Plan(orchestrator, [Line("一。")]));

        var progress = new List<PhraseAnalysisRun>();
        var signalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runTask = orchestrator.AnalyzeAsync(
            Plan(orchestrator, [Line("一。"), Line("二。", 30), Line("三。", 60)]),
            onProgress: run =>
            {
                lock (progress) progress.Add(run);
                signalled.TrySetResult();
            });
        var second = await analyzer.WaitForAsync("二。");
        var third = await analyzer.WaitForAsync("三。");

        third.SetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
        await signalled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        second.SetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
        var run = await runTask.WaitAsync(TimeSpan.FromSeconds(10));

        var partial = Assert.Single(progress);
        Assert.Equal(["一。", "三。", "二。"], partial.Sentences.Select(sentence => sentence.SourceText));
        Assert.Equal([SentenceTranslationState.Ready, SentenceTranslationState.Ready, SentenceTranslationState.Pending],
            partial.Sentences.Select(sentence => sentence.State));
        Assert.Equal(2, partial.SuccessfulSegmentIds.Count);
        Assert.Equal(["一。", "二。", "三。"], run.Sentences.Select(sentence => sentence.SourceText));
        Assert.Single(analyzer.Requests, request => request.SegmentText == "一。");
    }

    private static PhraseAnalysisPlan Plan(PhraseAnalysisOrchestrator orchestrator, OcrLine[] lines)
        => orchestrator.PrepareAnalysis(Guid.NewGuid(), lines);

    private static PhraseAnalysisOrchestrator Create(ILlmPhraseAnalyzer analyzer)
        => new(analyzer, new SentenceSegmenter(), new SentenceTokenBuilder(new CharTokenizer()));

    private static OcrLine Line(string text, int y = 0)
        => new(text.Select((character, index) => new OcrWord(character.ToString(), new ScreenRect(index * 10, y, 10, 20))).ToArray());

    /// <summary>Completes undeferred segment texts immediately and leaves the staged ones awaiting the test.</summary>
    private sealed class StagedAnalyzer(params string[] deferredTexts) : ILlmPhraseAnalyzer
    {
        private readonly HashSet<string> _deferred = new(deferredTexts, StringComparer.Ordinal);
        private readonly object _gate = new();
        private readonly List<PhraseAnalysisRequest> _requests = [];
        private readonly Dictionary<string, TaskCompletionSource<PhraseAnalysisResult>> _pending = new(StringComparer.Ordinal);

        public List<PhraseAnalysisRequest> Requests
        {
            get { lock (_gate) return [.. _requests]; }
        }

        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                _requests.Add(request);
                if (!_deferred.Contains(request.SegmentText))
                    return Task.FromResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
                var source = new TaskCompletionSource<PhraseAnalysisResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                _pending[request.SegmentText] = source;
                return source.Task;
            }
        }

        public async Task<TaskCompletionSource<PhraseAnalysisResult>> WaitForAsync(string segmentText)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                lock (_gate)
                    if (_pending.TryGetValue(segmentText, out var source))
                        return source;
                await Task.Delay(10);
            }
            throw new TimeoutException($"Segment '{segmentText}' was never requested.");
        }
    }

    private sealed class CharTokenizer : ITokenizer
    {
        public IReadOnlyList<Token> Tokenize(string? text)
            => (text ?? string.Empty)
                .Select((character, index) => new Token(
                    character.ToString(), character.ToString(), character.ToString(), character.ToString(),
                    character.ToString(), character.ToString(),
                    new PartsOfSpeech("", "", "", ""), "", "", "", index))
                .ToArray();
    }
}

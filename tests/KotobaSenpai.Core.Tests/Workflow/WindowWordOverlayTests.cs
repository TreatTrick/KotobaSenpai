using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Tests.WordGrouping;
using KotobaSenpai.Core.Workflow;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Localization;

namespace KotobaSenpai.Core.Tests.Workflow;

public sealed class WindowWordOverlayTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Queued_overlay_publication_is_rejected_after_hide_or_cancellation(bool hide)
    {
        var overlay = new DeferredOverlay();
        var service = new WordOverlayApplicationService(new FakeRecognizer(),
            new WordGroupingService(new StubTokenizer(new TokenSpec("日", 0)), new SentenceSegmenter(),
                new StubSpanResolver(new LookupSpan([Token("日")], "日", []))), overlay,
            KotobaSenpai.TestSupport.PhraseAnalysisStub.Create());
        using var cancellation = new CancellationTokenSource();
        await service.RecognizeAndShowAsync(new WindowTarget(new WindowHandle((nint)42), "Target", new ScreenRect(0, 0, 200, 100)), cancellation.Token);
        if (hide) service.Hide();
        else cancellation.Cancel();
        overlay.Commit();
        Assert.Null(overlay.Session);
    }

    [Fact]
    public void Captured_frame_rejects_short_pixel_buffer()
    {
        var ex = Assert.Throws<InvalidFrameException>(() => new CapturedFrame(2, 2, new byte[3]));
        Assert.Equal(ErrorCodes.FramePixelDataTooShort, ex.ErrorCode);
    }

    [Fact]
    public void Screen_rect_rejects_non_positive_dimensions()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScreenRect(0, 0, 0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScreenRect(0, 0, 10, 0));
    }

    [Fact]
    public void Session_creates_one_line_per_grouped_word()
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "VN", new ScreenRect(0, 0, 800, 600));
        var session = WordOverlaySession.Start(target,
        [
            new GroupedWord(Token("彼"), new ScreenRect(10, 20, 30, 40)),
            new GroupedWord(Token("が"), new ScreenRect(45, 20, 15, 40))
        ]);

        Assert.Equal(2, session.Lines.Count);
        Assert.Equal(10, session.Lines[0].X);
        Assert.Equal(58, session.Lines[0].Y);
        Assert.Equal(30, session.Lines[0].Width);
    }

    [Fact]
    public void Session_handles_empty_word_list_without_throwing()
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "VN", new ScreenRect(0, 0, 800, 600));
        var session = WordOverlaySession.Start(target, Array.Empty<GroupedWord>());

        Assert.Empty(session.Words);
        Assert.Empty(session.Lines);
    }

    [Fact]
    public async Task Application_service_groups_and_maps_words_to_overlay()
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "VN", new ScreenRect(0, 0, 200, 100));
        var overlay = new FakeOverlay();
        var tokenizer = new StubTokenizer(new TokenSpec("日", 0));
        var segmenter = new SentenceSegmenter();
        var spanResolver = new StubSpanResolver(new LookupSpan([Token("日")], "日", []));
        var service = new WordOverlayApplicationService(
            new FakeRecognizer(),
            new WordGroupingService(tokenizer, segmenter, spanResolver),
            overlay,
            new PhraseAnalysisOrchestrator(new RecordingPhraseAnalyzer(), segmenter, new SentenceTokenBuilder(tokenizer, spanResolver)));

        var result = await service.RecognizeAndShowAsync(target);

        Assert.Single(result.Lines);
        Assert.Single(result.Lines[0].Words);
        Assert.NotNull(overlay.Session);
        Assert.Equal("日", overlay.Session!.Words[0].Token.Surface);
        Assert.Equal(new ScreenRect(20, 10, 20, 20), overlay.Session.Words[0].Bounds);
        Assert.Equal([new ScreenRect(20, 10, 20, 20)], overlay.Session.Words[0].GetSourceTokenBounds(0));
    }

    [Fact]
    public async Task Application_service_preserves_precomputed_lookup_while_mapping_bounds()
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "VN", new ScreenRect(0, 0, 200, 100));
        var overlay = new FakeOverlay();
        var entry = new DictionaryEntry("日", "にち", []);
        var tokenizer = new StubTokenizer(new TokenSpec("日", 0));
        var segmenter = new SentenceSegmenter();
        var spanResolver = new StubSpanResolver(new LookupSpan([Token("日")], "日", [entry]));
        var service = new WordOverlayApplicationService(
            new FakeRecognizer(),
            new WordGroupingService(tokenizer, segmenter, spanResolver),
            overlay,
            new PhraseAnalysisOrchestrator(new RecordingPhraseAnalyzer(), segmenter, new SentenceTokenBuilder(tokenizer, spanResolver)));

        await service.RecognizeAndShowAsync(target);

        var word = Assert.Single(overlay.Session!.Words);
        Assert.True(word.HasResolvedLookup);
        Assert.Same(entry, Assert.Single(word.Entries));
        Assert.Equal("日", word.LookupKey);
        Assert.Equal(new ScreenRect(20, 10, 20, 20), word.Bounds);
    }

    [Fact]
    public async Task Application_service_hides_previous_overlay_before_recognition()
    {
        var events = new List<string>();
        var target = new WindowTarget(new WindowHandle((nint)42), "VN", new ScreenRect(0, 0, 200, 100));
        var service = new WordOverlayApplicationService(
            new RecordingRecognizer(events),
            new WordGroupingService(
                new StubTokenizer(new TokenSpec("日", 0)),
                new SentenceSegmenter(),
                new StubSpanResolver(new LookupSpan([Token("日")], "日", []))),
            new RecordingOverlay(events), KotobaSenpai.TestSupport.PhraseAnalysisStub.Create());

        await service.RecognizeAndShowAsync(target);

        Assert.Equal(["hide", "recognize", "show", "show"], events);
    }

    [Fact]
    public async Task Application_service_applies_line_authenticity_filter_before_grouping_and_llm_analysis()
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "VN", new ScreenRect(0, 0, 400, 200));
        var overlay = new FakeOverlay();
        var analyzer = new RecordingPhraseAnalyzer();
        var spanResolver = new PassThroughSpanResolver();
        var orchestrator = new PhraseAnalysisOrchestrator(
            analyzer,
            tokenBuilder: new SentenceTokenBuilder(new MapTokensTokenizer(new Dictionary<string, IReadOnlyList<Token>>
            {
                ["日本語"] = [KnownToken("日本語", "日本語", "名詞", 0)],
                ["䶮爩"] = [UnknownToken("䶮爩", 0)],
            }), spanResolver));

        var recognizer = new MultiLineRecognizer(
        [
            Line("日本語", confidence: 0.90f, y: 120, height: 24),
            Line("䶮爩", confidence: 0.56f, y: 10, height: 10),
        ]);
        var filter = new OcrLineAuthenticityFilter(
            new MapTokensTokenizer(new Dictionary<string, IReadOnlyList<Token>>
            {
                ["日本語"] = [KnownToken("日本語", "日本語", "名詞", 0)],
                ["䶮爩"] = [UnknownToken("䶮爩", 0)],
            }),
            new EmptyBatchDictionaryLookup());

        var grouping = new WordGroupingService(
            new MapTokensTokenizer(new Dictionary<string, IReadOnlyList<Token>>
            {
                ["日本語"] = [KnownToken("日本語", "日本語", "名詞", 0)],
            }),
            new SentenceSegmenter(),
            new PassThroughSpanResolver());

        var service = new WordOverlayApplicationService(
            recognizer,
            grouping,
            overlay,
            orchestrator,
            new WordOverlayWorkflowOptions(LineAuthenticityFilter: filter));

        var result = await service.RecognizeAndShowAsync(target);

        var keptLine = Assert.Single(result.Lines);
        Assert.Equal("日本語", keptLine.Text);
        Assert.Single(overlay.Session!.Words);
        Assert.Equal("日本語", overlay.Session.Words[0].Token.Surface);
        Assert.Equal(["日本語"], analyzer.Requests.Select(r => r.SegmentText));
    }

    [Fact]
    public async Task Application_service_keeps_all_lines_when_authenticity_filter_is_null()
    {
        var target = new WindowTarget(new WindowHandle((nint)42), "VN", new ScreenRect(0, 0, 400, 200));
        var overlay = new FakeOverlay();
        var recognizer = new MultiLineRecognizer(
        [
            Line("日", confidence: 0.56f, y: 10, height: 10),
        ]);
        var tokenizer = new StubTokenizer(new TokenSpec("日", 0));
        var segmenter = new SentenceSegmenter();
        var spanResolver = new StubSpanResolver(new LookupSpan([Token("日")], "日", []));
        var service = new WordOverlayApplicationService(
            recognizer,
            new WordGroupingService(tokenizer, segmenter, spanResolver),
            overlay,
            new PhraseAnalysisOrchestrator(new RecordingPhraseAnalyzer(), segmenter, new SentenceTokenBuilder(tokenizer, spanResolver)),
            new WordOverlayWorkflowOptions(LineAuthenticityFilter: null));

        var result = await service.RecognizeAndShowAsync(target);

        Assert.Single(result.Lines);
        Assert.Single(overlay.Session!.Words);
    }

    private static OcrLine Line(string text, float confidence, int y, int height)
        => new(text.Select((c, i) => new OcrWord(
            c.ToString(),
            new ScreenRect(10 + i * height, y, height, height),
            confidence)).ToArray());

    private static Token KnownToken(string surface, string lemma, string pos1, int offset)
        => new(surface, lemma, lemma, "", "", "", new PartsOfSpeech(pos1, "", "", ""), "", "", "", offset, isUnknown: false);

    private static Token UnknownToken(string surface, int offset)
        => new(surface, surface, surface, "", "", "", new PartsOfSpeech("名詞", "普通名詞", "一般", "*"), "", "", "", offset, isUnknown: true);

    private sealed class MultiLineRecognizer(IReadOnlyList<OcrLine> lines) : IWindowWordRecognizer
    {
        public Task<WordRecognitionResult> RecognizeAsync(Guid recognitionId, WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? region = null)
            => Task.FromResult(new WordRecognitionResult(400, 200, lines));
    }

    private sealed class MapTokensTokenizer(IReadOnlyDictionary<string, IReadOnlyList<Token>> map) : ITokenizer
    {
        public IReadOnlyList<Token> Tokenize(string? text)
            => text is not null && map.TryGetValue(text, out var tokens) ? tokens : [];
    }

    private sealed class EmptyBatchDictionaryLookup : IBatchDictionaryLookup
    {
        public IReadOnlyDictionary<string, IReadOnlyList<DictionaryEntry>> LookupForms(IReadOnlyCollection<string> forms)
            => new Dictionary<string, IReadOnlyList<DictionaryEntry>>();
    }

    private sealed class PassThroughSpanResolver : ITokenSpanResolver
    {
        public IReadOnlyList<LookupSpan> Resolve(IReadOnlyList<Token> tokens)
            => tokens.Select(t => new LookupSpan([t], t.Surface, [])).ToArray();
    }

    private sealed class RecordingPhraseAnalyzer : ILlmPhraseAnalyzer
    {
        public List<PhraseAnalysisRequest> Requests { get; } = [];

        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
        }
    }

    private static Token Token(string surface)
        => new(surface, surface, surface, surface, surface, surface,
            new PartsOfSpeech("", "", "", ""), "", "", "", 0);

    private sealed class FakeRecognizer : IWindowWordRecognizer
    {
        public Task<WordRecognitionResult> RecognizeAsync(Guid recognitionId, WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? region = null) =>
            Task.FromResult(new WordRecognitionResult(100, 50,
                [new OcrLine([new OcrWord("日", new ScreenRect(10, 5, 10, 10))])]));
    }

    private sealed class FakeOverlay : IOverlayRenderer
    {
        public void Suspend() { }
        public WordOverlaySession? Session { get; private set; }
        public void Show(WordOverlaySession session, Func<bool>? canRender = null) => Session = session;
        public void Hide() => Session = null;
    }

    private sealed class DeferredOverlay : IOverlayRenderer
    {
        public void Suspend() { }
        private Action? _pending;
        public WordOverlaySession? Session { get; private set; }
        public void Show(WordOverlaySession session, Func<bool>? canRender = null)
            => _pending = () => { if (canRender?.Invoke() != false) Session = session; };
        public void Hide() => Session = null;
        public void Commit() => _pending?.Invoke();
    }

    private sealed class RecordingRecognizer : IWindowWordRecognizer
    {
        private readonly IList<string> _events;

        public RecordingRecognizer(IList<string> events) => _events = events;

        public Task<WordRecognitionResult> RecognizeAsync(Guid recognitionId, WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? region = null)
        {
            _events.Add("recognize");
            return Task.FromResult(new WordRecognitionResult(100, 50,
                [new OcrLine([new OcrWord("日", new ScreenRect(10, 5, 10, 10))])]));
        }
    }

    private sealed class RecordingOverlay : IOverlayRenderer
    {
        public void Suspend() { }
        private readonly IList<string> _events;

        public RecordingOverlay(IList<string> events) => _events = events;

        public void Show(WordOverlaySession session, Func<bool>? canRender = null) => _events.Add("show");

        public void Hide() => _events.Add("hide");
    }
}

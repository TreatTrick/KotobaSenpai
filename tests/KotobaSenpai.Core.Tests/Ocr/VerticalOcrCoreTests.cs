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

namespace KotobaSenpai.Core.Tests.Ocr;

public sealed class VerticalOcrCoreTests
{
    [Fact]
    public void Defaults_preserve_horizontal_orientation()
    {
        var line = new OcrLine([new OcrWord("あ", new ScreenRect(10, 10, 20, 20))]);
        var token = CreateToken("日本", "ニホン", 0);
        var word = new GroupedWord(token, new ScreenRect(10, 10, 40, 20));
        var overlayLine = new OverlayLine(10, 28, 40);

        Assert.Equal(TextOrientation.Horizontal, line.Orientation);
        Assert.Equal(TextOrientation.Horizontal, word.Orientation);
        Assert.Equal(TextOrientation.Horizontal, overlayLine.Orientation);
        Assert.Equal(40, overlayLine.Length);
        Assert.Equal(OcrOrientationMode.Auto, OcrOrientationSettings.DefaultMode);
        Assert.Equal(OcrOrientationMode.Auto, OcrOrientationSettings.Resolve(null));
        Assert.Equal(OcrOrientationMode.Auto, OcrOrientationSettings.Resolve("invalid"));
        Assert.Equal(OcrOrientationMode.Auto, OcrOrientationSettings.Resolve("auto"));
        Assert.Equal(OcrOrientationMode.Horizontal, OcrOrientationSettings.Resolve("horizontal"));
        Assert.Equal(OcrOrientationMode.Vertical, OcrOrientationSettings.Resolve("vertical"));
        Assert.Equal(OcrOrientationMode.Vertical, OcrOrientationSettings.Resolve("VERTICAL"));
        Assert.Throws<ArgumentOutOfRangeException>(() => OcrOrientationSettings.Save(new InMemorySettings(), (OcrOrientationMode)99));
    }

    [Fact]
    public void TextFlowGeometry_slices_and_measures_along_active_axis_and_handles_degenerate_rects()
    {
        var hPrev = new ScreenRect(10, 10, 100, 20);
        var hNext = new ScreenRect(10, 50, 100, 20);
        Assert.Equal(20, TextFlowGeometry.GetGap(hPrev, hNext, TextOrientation.Horizontal));
        Assert.Equal(20, TextFlowGeometry.GetLineThickness(hPrev, TextOrientation.Horizontal));

        var vPrev = new ScreenRect(200, 10, 20, 120);
        var vNext = new ScreenRect(150, 10, 20, 120);
        Assert.Equal(30, TextFlowGeometry.GetGap(vPrev, vNext, TextOrientation.Vertical));
        Assert.Equal(20, TextFlowGeometry.GetLineThickness(vPrev, TextOrientation.Vertical));

        Assert.Equal(new ScreenRect(50, 0, 50, 20),
            TextFlowGeometry.SliceBounds(new ScreenRect(0, 0, 100, 20), 1, 1, 2, TextOrientation.Horizontal));
        Assert.Equal(new ScreenRect(10, 70, 24, 50),
            TextFlowGeometry.SliceBounds(new ScreenRect(10, 20, 24, 100), 1, 1, 2, TextOrientation.Vertical));

        var baseRect = new ScreenRect(10, 20, 24, 100);
        Assert.Equal(baseRect, TextFlowGeometry.SliceBounds(baseRect, 0, 1, 0, TextOrientation.Vertical));
        Assert.Equal(baseRect, TextFlowGeometry.SliceBounds(baseRect, 0, 0, 2, TextOrientation.Vertical));

        Assert.True(TextFlowGeometry.OverlapsHorizontally(new ScreenRect(10, 0, 20, 10), new ScreenRect(25, 0, 20, 10)));
        Assert.False(TextFlowGeometry.OverlapsHorizontally(new ScreenRect(10, 0, 20, 10), new ScreenRect(30, 0, 20, 10)));
        Assert.Equal(0.5d, TextFlowGeometry.HorizontalOverlapRatio(new ScreenRect(0, 0, 20, 10), new ScreenRect(10, 0, 20, 10)), 3);
        Assert.Equal(0d, TextFlowGeometry.HorizontalOverlapRatio(new ScreenRect(0, 0, 10, 10), new ScreenRect(20, 0, 20, 10)));
    }

    [Fact]
    public void OcrLineOrdering_preserves_horizontal_order_verbatim_and_guards_SortVerticalCharacters()
    {
        var first = new OcrLine([new OcrWord("右", new ScreenRect(200, 10, 20, 20))]);
        var second = new OcrLine([new OcrWord("左", new ScreenRect(20, 10, 20, 20))]);
        IReadOnlyList<OcrLine> lines = [first, second];

        Assert.Same(lines, OcrLineOrdering.OrderForReading(lines));

        var hMulti = new OcrLine([
            new OcrWord("あ", new ScreenRect(10, 40, 20, 20)),
            new OcrWord("い", new ScreenRect(30, 10, 20, 20)),
        ], TextOrientation.Horizontal);
        Assert.Same(hMulti, OcrLineOrdering.SortVerticalCharacters(hMulti));
    }

    [Fact]
    public void OcrLineOrdering_sorts_vertical_columns_right_to_left_without_chaining_adjacent_columns()
    {
        var col1Top = new OcrLine(
            [
                new OcrWord("い", new ScreenRect(200, 50, 24, 24)),
                new OcrWord("あ", new ScreenRect(200, 10, 24, 24)),
            ],
            TextOrientation.Vertical);
        var col1Shifted = new OcrLine(
            [new OcrWord("う", new ScreenRect(188, 120, 24, 24))],
            TextOrientation.Vertical);
        // Slightly overlapping the shifted segment (<35% with col1 anchor) must remain its own distinct column.
        var col2 = new OcrLine(
            [new OcrWord("え", new ScreenRect(172, 10, 24, 24))],
            TextOrientation.Vertical);
        var col3Negative = new OcrLine(
            [new OcrWord("お", new ScreenRect(-200, -100, 24, 24))],
            TextOrientation.Vertical);
        var emptyVertical = new OcrLine([], TextOrientation.Vertical);

        var ordered = OcrLineOrdering.OrderForReading([col3Negative, col2, emptyVertical, col1Shifted, col1Top]);

        Assert.Equal(["あい", "う", "え", "お", ""], ordered.Select(line => line.Text).ToArray());
    }

    [Fact]
    public void OcrLineOrdering_keeps_all_lines_in_mixed_orientation_frames()
    {
        var hLine = new OcrLine([new OcrWord("横", new ScreenRect(10, 10, 20, 20))], TextOrientation.Horizontal);
        var vLeft = new OcrLine([new OcrWord("左", new ScreenRect(40, 100, 20, 40))], TextOrientation.Vertical);
        var vRight = new OcrLine([new OcrWord("右", new ScreenRect(140, 100, 20, 40))], TextOrientation.Vertical);

        var ordered = OcrLineOrdering.OrderForReading([hLine, vLeft, vRight]);

        Assert.Equal(["右", "左", "横"], ordered.Select(line => line.Text).ToArray());
    }

    [Fact]
    public void SentenceSegmenter_handles_same_column_gaps_cross_column_gaps_orientation_changes_and_negative_coords()
    {
        var segmenter = new SentenceSegmenter();
        // Same column: close merge (vertical gap = 10 <= 20 * 1.5), then paragraph break (vertical gap = 50 > 30).
        var sameColTop = new OcrLine([new OcrWord("私", new ScreenRect(-100, -200, 20, 40))], TextOrientation.Vertical);
        var sameColClose = new OcrLine([new OcrWord("は", new ScreenRect(-100, -150, 20, 40))], TextOrientation.Vertical);
        var sameColFar = new OcrLine([new OcrWord("今", new ScreenRect(-100, -60, 20, 40))], TextOrientation.Vertical);
        // Cross column RTL: close (gap = 15 <= 30), then far (gap = 45 > 30), then orientation switch.
        var nextColClose = new OcrLine([new OcrWord("猫", new ScreenRect(-135, -60, 20, 40))], TextOrientation.Vertical);
        var nextColFar = new OcrLine([new OcrWord("だ", new ScreenRect(-200, -60, 20, 40))], TextOrientation.Vertical);
        var horizontal = new OcrLine([new OcrWord("よ", new ScreenRect(10, 100, 20, 20))], TextOrientation.Horizontal);

        var segments = segmenter.Segment([sameColTop, sameColClose, sameColFar, nextColClose, nextColFar, horizontal]);

        Assert.Equal(4, segments.Count);
        Assert.Equal([0, 1], segments[0].LineIndices);
        Assert.Equal([2, 3], segments[1].LineIndices);
        Assert.Equal([4], segments[2].LineIndices);
        Assert.Equal([5], segments[3].LineIndices);
    }

    [Fact]
    public void GroupedWord_WithOrientation_rebuilds_fallback_source_token_lines_vertically_without_WithRects()
    {
        var t1 = CreateToken("日", "ニチ", 0);
        var t2 = CreateToken("本", "ホン", 1);
        var span = new LookupSpan([t1, t2], "日本", []);
        var word = new GroupedWord(span, [new ScreenRect(100, 20, 30, 80)]);

        Assert.Equal(new ScreenRect(100, 20, 15, 80), word.SourceTokenLines[0][0].Bounds);
        Assert.Equal(new ScreenRect(115, 20, 15, 80), word.SourceTokenLines[1][0].Bounds);

        var vertical = word.WithOrientation(TextOrientation.Vertical);
        Assert.Equal(new ScreenRect(100, 20, 30, 40), vertical.SourceTokenLines[0][0].Bounds);
        Assert.Equal(new ScreenRect(100, 60, 30, 40), vertical.SourceTokenLines[1][0].Bounds);

        // Explicit custom source-token line geometry must stay untouched when orientation changes.
        IReadOnlyList<IReadOnlyList<SourceTokenLineGeometry>> custom =
        [
            [new SourceTokenLineGeometry(0, 0, 1, new ScreenRect(10, 10, 5, 5))],
            [new SourceTokenLineGeometry(1, 0, 1, new ScreenRect(20, 20, 5, 5))],
        ];
        var withCustom = new GroupedWord(span, [new ScreenRect(100, 20, 30, 80)], custom)
            .WithOrientation(TextOrientation.Vertical);
        Assert.Equal(new ScreenRect(10, 10, 5, 5), withCustom.SourceTokenLines[0][0].Bounds);
        Assert.Equal(new ScreenRect(20, 20, 5, 5), withCustom.SourceTokenLines[1][0].Bounds);
    }

    [Fact]
    public void LocalSegmentAnalyzer_and_WordGroupingService_preserve_vertical_orientation()
    {
        var tokenizer = new PerCharTokenizer();
        var analyzer = new LocalSegmentAnalyzer(tokenizer);
        var grouping = new WordGroupingService(analyzer, new SentenceSegmenter());

        var jpVertical = new OcrLine([
            new OcrWord("桜", new ScreenRect(200, 10, 24, 24)),
            new OcrWord("咲", new ScreenRect(200, 36, 24, 24)),
        ], TextOrientation.Vertical);
        var latinVertical = new OcrLine([
            new OcrWord("A", new ScreenRect(140, 10, 24, 24)),
        ], TextOrientation.Vertical);

        var analyzedJp = analyzer.Analyze([jpVertical], new SentenceSegment([0]));
        var analyzedLatin = analyzer.Analyze([latinVertical], new SentenceSegment([0]));
        var grouped = grouping.Group([jpVertical]);

        Assert.Equal(TextOrientation.Vertical, analyzedJp.Orientation);
        Assert.Equal(TextOrientation.Vertical, analyzedJp.Tokens[0].Orientation);
        Assert.Equal(TextOrientation.Vertical, analyzedLatin.Orientation);
        Assert.All(grouped, w => Assert.Equal(TextOrientation.Vertical, w.Orientation));
    }

    [Fact]
    public async Task PhraseAnalysisOrchestrator_preserves_vertical_orientation_for_stray_separator_and_filters_vertical_ruby()
    {
        var tokenizer = new PerCharTokenizer();
        var tokenBuilder = new SentenceTokenBuilder(tokenizer);
        var llm = new StubPhraseAnalyzer();
        var orchestrator = new PhraseAnalysisOrchestrator(llm, new SentenceSegmenter(), tokenBuilder);

        var line1 = new OcrLine([
            new OcrWord("私", new ScreenRect(200, 10, 30, 30)),
            new OcrWord("。", new ScreenRect(200, 42, 30, 30)),
        ], TextOrientation.Vertical);
        var line2WithStrayComma = new OcrLine([
            new OcrWord("、", new ScreenRect(160, 10, 30, 30)),
            new OcrWord("桜", new ScreenRect(160, 42, 30, 30)),
            new OcrWord("見", new ScreenRect(160, 74, 30, 30)),
            new OcrWord("た", new ScreenRect(160, 106, 30, 30)),
            new OcrWord("い", new ScreenRect(160, 138, 30, 30)),
            new OcrWord("で", new ScreenRect(160, 170, 30, 30)),
            new OcrWord("す", new ScreenRect(160, 202, 30, 30)),
            new OcrWord("よ", new ScreenRect(160, 234, 30, 30)),
            new OcrWord("。", new ScreenRect(160, 266, 30, 30)),
        ], TextOrientation.Vertical);

        var plan = orchestrator.PrepareAnalysis(Guid.NewGuid(), [line1, line2WithStrayComma]);
        Assert.All(plan.Lines, line => Assert.Equal(TextOrientation.Vertical, line.Orientation));
        Assert.Equal("桜見たいですよ。", plan.Lines[1].Text);

        // Verify non-Japanese vertical segment keeps Vertical orientation in the prepared plan.
        var latinPlan = orchestrator.PrepareAnalysis(Guid.NewGuid(), [
            new OcrLine([new OcrWord("H", new ScreenRect(100, 10, 20, 20))], TextOrientation.Vertical),
        ]);
        Assert.Equal(TextOrientation.Vertical, latinPlan.AnalyzedSegments[0].Orientation);

        // Verify completed vertical sentence boundary is retained even when narrow vertical ruby kana appears alongside it.
        var mainFirst = new OcrLine([
            new OcrWord("今", new ScreenRect(240, 10, 30, 30)),
            new OcrWord("日", new ScreenRect(240, 42, 30, 30)),
            new OcrWord("は", new ScreenRect(240, 74, 30, 30)),
            new OcrWord("い", new ScreenRect(240, 106, 30, 30)),
            new OcrWord("い", new ScreenRect(240, 138, 30, 30)),
            new OcrWord("天", new ScreenRect(240, 170, 30, 30)),
            new OcrWord("気", new ScreenRect(240, 202, 30, 30)),
            new OcrWord("で", new ScreenRect(240, 234, 30, 30)),
            new OcrWord("す", new ScreenRect(240, 266, 30, 30)),
            new OcrWord("ね", new ScreenRect(240, 298, 30, 30)),
            new OcrWord("。", new ScreenRect(240, 330, 30, 30)),
        ], TextOrientation.Vertical);
        var initialPlan = orchestrator.PrepareAnalysis(Guid.NewGuid(), [mainFirst]);
        await orchestrator.AnalyzeAsync(initialPlan);

        // Next OCR pass inserts narrow vertical ruby line (width 10 vs median 30, full height 30).
        var rubyVerticalLine = new OcrLine([
            new OcrWord("き", new ScreenRect(272, 10, 10, 30)),
            new OcrWord("ょ", new ScreenRect(272, 42, 10, 30)),
            new OcrWord("う", new ScreenRect(272, 74, 10, 30)),
        ], TextOrientation.Vertical);
        var retainedPlan = orchestrator.PrepareAnalysis(Guid.NewGuid(), [mainFirst, rubyVerticalLine]);
        Assert.Contains(retainedPlan.Requests, r => r.SegmentText.Contains("今日はいい天気ですね。", StringComparison.Ordinal));
    }

    [Fact]
    public void WordOverlaySession_emits_left_edge_vertical_lines_and_filters_degenerate_rects()
    {
        var target = new WindowTarget(new WindowHandle(new nint(1)), "Test", new ScreenRect(0, 0, 400, 400));
        var verticalWord = new GroupedWord(CreateToken("桜", "サクラ", 0), [new ScreenRect(200, 50, 24, 96)])
            .WithOrientation(TextOrientation.Vertical);
        var horizontalWord = new GroupedWord(CreateToken("猫", "ネコ", 2), new ScreenRect(20, 300, 60, 24));

        var session = WordOverlaySession.Start(target, [verticalWord, horizontalWord]);

        Assert.Equal(2, session.Words.Count);
        Assert.Equal(2, session.Lines.Count);
        Assert.Equal(new OverlayLine(200, 50, 96, 2, TextOrientation.Vertical), session.Lines[0]);
        Assert.Equal(new OverlayLine(20, 322, 60, 2, TextOrientation.Horizontal), session.Lines[1]);
    }

    [Fact]
    public async Task OcrOrientationPreferences_and_WordOverlayApplicationService_invalidate_cache_on_switch()
    {
        var settings = new InMemorySettings();
        var preferences = new OcrOrientationPreferences(settings);
        var changedCount = 0;
        preferences.Changed += (_, _) => changedCount++;

        Assert.Equal(OcrOrientationMode.Auto, preferences.Current);
        preferences.Current = OcrOrientationMode.Auto;
        Assert.Equal(0, changedCount);

        preferences.Current = OcrOrientationMode.Vertical;
        Assert.Equal(1, changedCount);
        Assert.Equal(OcrOrientationMode.Vertical, OcrOrientationSettings.Load(settings));

        var target = new WindowTarget(new WindowHandle(new nint(1)), "VN", new ScreenRect(0, 0, 400, 400));
        var recognizer = new StaticRecognizer("同じ文。");
        var tokenizer = new PerCharTokenizer();
        var orchestrator = new PhraseAnalysisOrchestrator(new StubPhraseAnalyzer(), new SentenceSegmenter(), new SentenceTokenBuilder(tokenizer));
        var overlay = new RecordingOverlay();
        using var service = new WordOverlayApplicationService(
            recognizer,
            new WordGroupingService(new LocalSegmentAnalyzer(tokenizer), new SentenceSegmenter()),
            overlay,
            orchestrator,
            new WordOverlayWorkflowOptions(OcrOrientation: preferences));

        // Same text with same orientation mode skips republishing on second call.
        await service.RecognizeChangedAndShowAsync(target);
        var firstShows = overlay.ShowCount;
        await service.RecognizeChangedAndShowAsync(target);
        Assert.Equal(firstShows, overlay.ShowCount);

        // Switching orientation mode invalidates completed frame key even when OCR text matches.
        preferences.Current = OcrOrientationMode.Horizontal;
        await service.RecognizeChangedAndShowAsync(target);
        Assert.True(overlay.ShowCount > firstShows);
    }

    [Fact]
    public void OcrOrientationDecider_evaluates_horizontal_vertical_mixed_ambiguous_degenerate_and_empty_boxes()
    {
        Assert.Throws<ArgumentNullException>(() => OcrOrientationDecider.Evaluate(null!));

        // Empty or degenerate-only boxes fall back to Vertical as a recall net.
        var emptyDecision = OcrOrientationDecider.Evaluate([]);
        Assert.Equal(TextOrientation.Vertical, emptyDecision.Orientation);
        Assert.Equal(0, emptyDecision.HorizontalBoxCount);
        Assert.Equal(0, emptyDecision.VerticalBoxCount);

        var degenerate = OcrOrientationDecider.Evaluate([default(ScreenRect)]);
        Assert.Equal(TextOrientation.Vertical, degenerate.Orientation);

        // Horizontal-only (including square boxes: width == height) stays Horizontal.
        var horizontal = OcrOrientationDecider.Evaluate([
            new ScreenRect(0, 0, 200, 40),
            new ScreenRect(0, 50, 40, 40),
        ]);
        Assert.Equal(TextOrientation.Horizontal, horizontal.Orientation);
        Assert.Equal(2, horizontal.HorizontalBoxCount);
        Assert.Equal(9600, horizontal.HorizontalArea);
        Assert.Equal(0, horizontal.VerticalBoxCount);

        // Ambiguous boxes (1.0 < height / width <= 1.25) are ignored; if all boxes are ambiguous, recall net picks Vertical.
        var ambiguousOnly = OcrOrientationDecider.Evaluate([
            new ScreenRect(0, 0, 100, 125),
            new ScreenRect(120, 0, 40, 45),
        ]);
        Assert.Equal(TextOrientation.Vertical, ambiguousOnly.Orientation);
        Assert.Equal(0, ambiguousOnly.HorizontalBoxCount);
        Assert.Equal(0, ambiguousOnly.VerticalBoxCount);

        // Mixed frames tie-break in favor of Horizontal (verticalArea > horizontalArea is required to switch).
        var equalArea = OcrOrientationDecider.Evaluate([
            new ScreenRect(0, 0, 200, 50),  // 10,000 horizontal
            new ScreenRect(250, 0, 50, 200), // 10,000 vertical
        ]);
        Assert.Equal(TextOrientation.Horizontal, equalArea.Orientation);
        Assert.Equal(10_000, equalArea.HorizontalArea);
        Assert.Equal(10_000, equalArea.VerticalArea);

        // Dominant vertical area switches to Vertical.
        var verticalDominant = OcrOrientationDecider.Evaluate([
            new ScreenRect(0, 0, 100, 40),   // 4,000 horizontal
            new ScreenRect(200, 0, 50, 200), // 10,000 vertical
        ]);
        Assert.Equal(TextOrientation.Vertical, verticalDominant.Orientation);
        Assert.Equal(TextOrientation.Vertical, OcrOrientationDecider.Decide([
            new ScreenRect(0, 0, 100, 40),
            new ScreenRect(200, 0, 50, 200),
        ]));

        // Ambiguous box alongside a horizontal box does not flip the decision to Vertical.
        var horizontalWithAmbiguous = OcrOrientationDecider.Evaluate([
            new ScreenRect(0, 0, 100, 40),
            new ScreenRect(150, 0, 100, 125),
        ]);
        Assert.Equal(TextOrientation.Horizontal, horizontalWithAmbiguous.Orientation);
        Assert.Equal(1, horizontalWithAmbiguous.HorizontalBoxCount);
        Assert.Equal(0, horizontalWithAmbiguous.VerticalBoxCount);
    }

    private static Token CreateToken(string surface, string reading, int startOffset)
        => new(surface, surface, surface, reading, reading, reading, new PartsOfSpeech("名詞", "*", "*", "*"), "", "", "", startOffset);

    private sealed class PerCharTokenizer : ITokenizer
    {
        public IReadOnlyList<Token> Tokenize(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return [];
            var tokens = new List<Token>(text.Length);
            var offset = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                var surface = rune.ToString();
                tokens.Add(CreateToken(surface, surface, offset));
                offset += surface.Length;
            }
            return tokens;
        }
    }

    private sealed class StubPhraseAnalyzer : ILlmPhraseAnalyzer
    {
        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, [], null));
    }

    private sealed class StaticRecognizer(string text) : IWindowWordRecognizer
    {
        public Task<WordRecognitionResult> RecognizeAsync(Guid recognitionId, WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? region = null)
            => Task.FromResult(new WordRecognitionResult(
                target.Bounds.Width,
                target.Bounds.Height,
                [new OcrLine([new OcrWord(text, new ScreenRect(10, 10, 80, 24))])]));
    }

    private sealed class RecordingOverlay : IOverlayRenderer
    {
        public int ShowCount { get; private set; }
        public void Show(WordOverlaySession session, Func<bool>? canRender = null) => ShowCount++;
        public void Hide() { }
        public void Suspend() { }
    }

    private sealed class InMemorySettings : ISettingsService
    {
        private readonly Dictionary<string, string?> _values = new(StringComparer.Ordinal);
        public string? GetValue(string key) => _values.TryGetValue(key, out var value) ? value : null;
        public void SetValue(string key, string? value)
        {
            if (value is null) _values.Remove(key);
            else _values[key] = value;
        }
        public IReadOnlyDictionary<string, string?> GetSnapshot(IEnumerable<string> keys)
            => keys.Distinct(StringComparer.Ordinal).ToDictionary(key => key, GetValue, StringComparer.Ordinal);
        public bool TryUpdate(IReadOnlyDictionary<string, string?> expected, IReadOnlyDictionary<string, string?> changes)
        {
            foreach (var (key, value) in expected)
                if (GetValue(key) != value) return false;
            foreach (var (key, value) in changes)
                SetValue(key, value);
            return true;
        }
    }
}

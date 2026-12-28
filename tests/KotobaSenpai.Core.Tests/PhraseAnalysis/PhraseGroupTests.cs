using KotobaSenpai.Core.Tests.WordGrouping;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Overlay;

namespace KotobaSenpai.Core.Tests.PhraseAnalysis;

public sealed class PhraseSegmentationTests
{
    [Theory]
    [InlineData("時間も惜しいし、手早くいくわよ」", "「それは助かる。やっぱり時間は大切だ」")]
    [InlineData("時間も惜しいし、手早くいくわよ」、", "「それは助かる。やっぱり時間は大切だ」")]
    [InlineData("確認』", "『返答』")]
    public void A_new_dialogue_after_a_closing_quote_starts_a_separate_segment(string previous, string next)
    {
        var segments = new SentenceSegmenter().Segment([Line(previous), Line(next, 40)]);
        Assert.Equal(2, segments.Count);
        Assert.Equal([0], segments[0].LineIndices);
        Assert.Equal([1], segments[1].LineIndices);
    }

    [Theory]
    [InlineData("静希君で頼む。君は蒼崎でいいんだよな?」")]
    [InlineData("確認!』")]
    [InlineData("確認。』」")]
    [InlineData("確認？」  ")]
    public void Final_punctuation_before_closing_quotes_keeps_the_next_dialogue_separate(string first)
    {
        var firstLine = new OcrLine([new OcrWord(first, new ScreenRect(0, 0, first.Length * 10, 20))]);
        var segments = new SentenceSegmenter().Segment([firstLine, Line("「ええ、よろしく」", 40)]);
        Assert.Equal(2, segments.Count);
        Assert.Equal([0], segments[0].LineIndices);
        Assert.Equal([1], segments[1].LineIndices);
    }

    [Fact]
    public void A_closing_quote_without_final_punctuation_can_continue_on_the_next_line()
    {
        var segments = new SentenceSegmenter().Segment([Line("彼は「行く」"), Line("と言った。", 30)]);
        Assert.Single(segments);
    }

    private static OcrLine Line(string text, int y = 0, int xStart = 0)
        => new(text.Select((c, i) => new OcrWord(c.ToString(), new ScreenRect(xStart + 10 * i, y, 10, 20))).ToArray());

    [Fact]
    public void Joins_adjacent_lines_without_boundary()
    {
        var segments = new SentenceSegmenter().Segment([Line("こんにちは", 0), Line("世界", 0)]);
        Assert.Single(segments);
        Assert.Equal([0, 1], segments[0].LineIndices);
    }

    [Fact]
    public void Breaks_on_sentence_final_punctuation()
    {
        var segments = new SentenceSegmenter().Segment([Line("こんにちは。", 0), Line("世界", 0)]);
        Assert.Equal(2, segments.Count);
        Assert.Equal([0], segments[0].LineIndices);
        Assert.Equal([1], segments[1].LineIndices);
    }

    [Fact]
    public void Breaks_on_large_vertical_gap()
    {
        var segments = new SentenceSegmenter().Segment([Line("上", 0), Line("下", 100)]);
        Assert.Equal(2, segments.Count);
    }

    [Fact]
    public void Reading_order_reversal_does_not_break_a_wrapped_sentence()
    {
        // A wrapped line may start further left; without a gap or punctuation it is still the same sentence, so it merges.
        var segments = new SentenceSegmenter().Segment([Line("右", 0, xStart: 50), Line("左", 0, xStart: 0)]);
        Assert.Single(segments);
        Assert.Equal([0, 1], segments[0].LineIndices);
    }

    [Fact]
    public void Embedded_closing_quote_does_not_break_a_sentence()
    {
        // 」 alone is not sentence-final; only 。！？… break.
        var segments = new SentenceSegmenter().Segment([Line("「彼は「行こう」と", 0), Line("言ったよ。」", 0)]);
        Assert.Single(segments);
    }
}

public sealed class SentenceTokenBuilderTests
{
    private static OcrLine Line(string text, int y = 0)
        => new(text.Select((c, i) => new OcrWord(c.ToString(), new ScreenRect(i * 10, y, 10, 20))).ToArray());

    [Fact]
    public void Builds_cross_line_references_with_sentence_index_order()
    {
        var builder = new SentenceTokenBuilder(new CharTokenizer());
        var built = builder.Build([Line("あ"), Line("い")], new SentenceSegment([0, 1]));

        Assert.Equal(2, built.References.Count);
        Assert.Equal("l0:t0", built.References[0].Id.ToString());
        Assert.Equal(0, built.References[0].SentenceIndex);
        // Merged-block tokenization: the second token's line id is its first line (1), token index is sequential (1).
        Assert.Equal("l1:t1", built.References[1].Id.ToString());
        Assert.Equal(1, built.References[1].SentenceIndex);
    }

    [Fact]
    public void Skips_token_without_member_characters()
    {
        var builder = new SentenceTokenBuilder(new StubTokenizer(
            new TokenSpec("あ", 0), new TokenSpec("X", 5)));
        var built = builder.Build([Line("あ")], new SentenceSegment([0]));
        Assert.Single(built.References);
    }

    [Fact]
    public void Builds_local_span_summaries_from_resolver()
    {
        var builder = new SentenceTokenBuilder(
            new StubTokenizer(new TokenSpec("で", 0, "1"), new TokenSpec("も", 1, "0")),
            new StubSpanResolver(new LookupSpan([Token("で", 0, "1"), Token("も", 1, "0")], "でも", [])));
        var built = builder.Build([Line("でも")], new SentenceSegment([0]));

        var span = Assert.Single(built.LocalSpans);
        Assert.Equal("でも", span.Surface);
        Assert.Equal([SentenceTokenId.Parse("l0:t0"), SentenceTokenId.Parse("l0:t1")], span.TokenIds);
        Assert.Equal([1, 0], span.PitchAccents.Select(pitch => pitch.AccentPosition));
        Assert.Equal([0, 1], span.PitchAccents.Select(pitch => pitch.SurfaceOffset));
    }

    [Fact]
    public void Keeps_pitch_for_a_span_referencing_tokens_on_multiple_lines()
    {
        var builder = new SentenceTokenBuilder(
            new StubTokenizer(new TokenSpec("東", 0, "1"), new TokenSpec("京", 1, "0")),
            new StubSpanResolver(new LookupSpan([Token("東", 0, "1"), Token("京", 1, "0")], "東京", [])));
        var built = builder.Build([Line("東"), Line("京")], new SentenceSegment([0, 1]));

        var span = Assert.Single(built.LocalSpans);
        Assert.Equal([SentenceTokenId.Parse("l0:t0"), SentenceTokenId.Parse("l1:t1")], span.TokenIds);
        Assert.Equal([1, 0], span.PitchAccents.Select(pitch => pitch.AccentPosition));
        Assert.Equal([0, 1], span.PitchAccents.Select(pitch => pitch.SurfaceOffset));
    }

    [Fact]
    public void Populates_candidate_readings_only_for_exact_kanji_spans_with_multiple_dictionary_readings()
    {
        var omote = Token("表", 0, "0");
        var ni = Token("に", 1, "*");
        var kekka = Token("結果", 2, "0");
        var matome = new Token("まとめ", "纏める", "纏める", "マトメ", "マトメル", "マトメ",
            new PartsOfSpeech("動詞", "一般", "", ""), "", "", "0", 4);
        var ta = new Token("た", "た", "た", "タ", "タ", "タ",
            new PartsOfSpeech("助動詞", "*", "", ""), "", "", "*", 7);
        var builder = new SentenceTokenBuilder(
            new FixedTokenListTokenizer([omote, ni, kekka, matome, ta]),
            new StubSpanResolver(
                new LookupSpan([omote], "表", [new DictionaryEntry("表", "おもて", []), new DictionaryEntry("表", "ひょう", [])]),
                new LookupSpan([ni], "に", [new DictionaryEntry("に", "に", []), new DictionaryEntry("に", "に", [])]),
                new LookupSpan([kekka], "結果", [new DictionaryEntry("結果", "けっか", [])]),
                new LookupSpan([matome, ta], "纏める", [new DictionaryEntry("纏める", "まとめる", []), new DictionaryEntry("纏める", "まるめる", [])])));
        var built = builder.Build([Line("表に結果まとめた")], new SentenceSegment([0]));

        Assert.Equal(["おもて", "ひょう"], built.LocalSpans[0].CandidateReadings);
        Assert.Empty(built.LocalSpans[1].CandidateReadings);
        Assert.Empty(built.LocalSpans[2].CandidateReadings);
        Assert.Empty(built.LocalSpans[3].CandidateReadings);
    }

    [Fact]
    public void Populates_candidate_readings_from_single_entry_with_multiple_readings_and_deduplicates_katakana()
    {
        var ashita = Token("明日", 0, "3");
        var kinou = Token("昨日", 2, "2");
        var nihon = Token("日本", 4, "2");
        var nani = Token("何", 6, "1");
        var builder = new SentenceTokenBuilder(
            new FixedTokenListTokenizer([ashita, kinou, nihon, nani]),
            new StubSpanResolver(
                new LookupSpan([ashita], "明日", [new DictionaryEntry("明日", "あした", [], ["あした", "あす", "みょうにち"])]),
                new LookupSpan([kinou], "昨日", [new DictionaryEntry("昨日", "きのう", [], ["きのう", "さくじつ"])]),
                new LookupSpan([nihon], "日本", [new DictionaryEntry("日本", "にほん", [], ["にほん", "にっぽん"])]),
                new LookupSpan([nani], "何", [new DictionaryEntry("何", "なに", [], ["なに", "ナニ"])])));
        var built = builder.Build([Line("明日昨日日本何")], new SentenceSegment([0]));

        Assert.Equal(["あした", "あす", "みょうにち"], built.LocalSpans[0].CandidateReadings);
        Assert.Equal(["きのう", "さくじつ"], built.LocalSpans[1].CandidateReadings);
        Assert.Equal(["にほん", "にっぽん"], built.LocalSpans[2].CandidateReadings);
        Assert.Empty(built.LocalSpans[3].CandidateReadings);
    }

    private sealed class FixedTokenListTokenizer(IReadOnlyList<Token> tokens) : ITokenizer
    {
        public IReadOnlyList<Token> Tokenize(string? text) => tokens;
    }

    private static Token Token(string surface, int start, string aType = "")
        => new(surface, surface, surface, surface, surface, surface,
            new PartsOfSpeech("", "", "", ""), "", "", aType, start);
}

public sealed class PhraseGeometryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Maps_a_wrapped_token_to_its_actual_line_fragments(bool includeFollowingToken)
    {
        const string firstLine = "完璧主義者である彼女にとって、それは痛くはないけど気";
        const string secondLine = "がかりなトゲのようなもので、";
        OcrLine Line(string text, int x, int y) => new(text.Select((c, i) =>
            new OcrWord(c.ToString(), new ScreenRect(x + i * 10, y, 10, 20))).ToArray());
        var builder = new SentenceTokenBuilder(new StubTokenizer(
            new TokenSpec("気がかり", firstLine.Length - 1),
            new TokenSpec("な", firstLine.Length + 3)));
        var built = builder.Build([Line(firstLine, 100, 40), Line(secondLine, 60, 70)], new SentenceSegment([0, 1]));
        var part = new PhraseGroupPart(built.References.Take(includeFollowingToken ? 2 : 1).ToArray());
        var group = PhraseGeometryMapper.MapGroup(new PhraseGroup("wrapped", "word", [part],
            part.Surface, "Concerning", "Modifier", Guid.NewGuid()));

        var firstFragment = new ScreenRect(100 + (firstLine.Length - 1) * 10, 40, 10, 20);
        var secondFragment = new ScreenRect(60, 70, includeFollowingToken ? 40 : 30, 20);
        Assert.Equal([firstFragment, secondFragment], Assert.Single(group.Parts).Rects);
        Assert.Equal(0, PhraseHoverResolver.Resolve([group], firstFragment.X + 5, 50));
        Assert.Equal(0, PhraseHoverResolver.Resolve([group], 65, 80));
        Assert.Equal(-1, PhraseHoverResolver.Resolve([group], 150, 50));
        Assert.Equal(-1, PhraseHoverResolver.Resolve([group], 150, 80));
        Assert.Equal(-1, PhraseHoverResolver.Resolve([group], 150, 65));
    }

    [Fact]
    public void Maps_same_line_part_to_single_union_rect()
    {
        var part = Part(
            Ref("l0:t0", 0, 0, new ScreenRect(0, 0, 10, 20)),
            Ref("l0:t1", 1, 0, new ScreenRect(10, 0, 10, 20)));
        var rects = PhraseGeometryMapper.MapPart(part).Rects;
        Assert.Single(rects);
        var rect = rects[0];
        Assert.Equal(new ScreenRect(0, 0, 20, 20), rect);
    }

    [Fact]
    public void Maps_cross_line_part_to_per_line_rects()
    {
        var part = Part(
            Ref("l0:t0", 0, 0, new ScreenRect(0, 0, 10, 20)),
            Ref("l1:t0", 1, 1, new ScreenRect(0, 100, 10, 20)));
        var rects = PhraseGeometryMapper.MapPart(part).Rects;
        Assert.Equal(2, rects.Count);
        Assert.Equal(new ScreenRect(0, 0, 10, 20), rects[0]);
        Assert.Equal(new ScreenRect(0, 100, 10, 20), rects[1]);
    }

    [Fact]
    public void Maps_separated_parts_to_two_rects()
    {
        var group = new PhraseGroup("g1", "grammar",
        [
            Part(Ref("l0:t0", 0, 0, new ScreenRect(0, 0, 10, 20))),
            Part(Ref("l0:t2", 2, 0, new ScreenRect(20, 0, 10, 20))),
        ], "label", "意思", "语法", Guid.NewGuid());
        var view = PhraseGeometryMapper.MapGroup(group);
        Assert.Equal(2, view.Parts.Count);
        Assert.Single(view.Parts[0].Rects);
        Assert.Single(view.Parts[1].Rects);
    }

    private static PhraseGroupPart Part(params SentenceTokenReference[] tokens) => new(tokens);

    private static SentenceTokenReference Ref(string id, int sentenceIndex, int line, ScreenRect box)
        => new(sentenceIndex, line, id[^1] - '0', 0, Token(), [box]);

    private static Token Token()
        => new("あ", "あ", "あ", "あ", "あ", "あ",
            new PartsOfSpeech("", "", "", ""), "", "", "", 0);
}

public sealed class PhraseGroupValidatorTests
{
    private static readonly SentenceTokenReference[] Refs =
    [
        Ref("l0:t0", 0),
        Ref("l0:t1", 1),
        Ref("l0:t2", 2),
        Ref("l0:t3", 3),
    ];

    private static IReadOnlyDictionary<SentenceTokenId, SentenceTokenReference> Map()
        => Refs.ToDictionary(r => r.Id);

    [Fact]
    public void Accepts_valid_multi_part_group()
    {
        var result = PhraseGroupValidator.ValidateAndBuild(
            [Group("g1", [["l0:t0"], ["l0:t2"]])], Map());
        var group = Assert.Single(result.ValidGroups);
        Assert.Equal("g1", group.ModelGroupId);
        Assert.Equal(2, group.Parts.Count);
        Assert.Equal(0, result.DroppedCount);
    }

    [Fact]
    public void Drops_group_with_unknown_token()
    {
        var result = PhraseGroupValidator.ValidateAndBuild(
            [Group("g1", [["l0:t0"], ["l9:t9"]])], Map());
        Assert.Empty(result.ValidGroups);
        Assert.Equal(1, result.DroppedCount);
    }

    [Fact]
    public void Drops_group_with_non_contiguous_part()
    {
        var result = PhraseGroupValidator.ValidateAndBuild(
            [Group("g1", [["l0:t0", "l0:t2"]])], Map());
        Assert.Empty(result.ValidGroups);
    }

    [Fact]
    public void Drops_group_that_repeats_a_token()
    {
        var result = PhraseGroupValidator.ValidateAndBuild(
            [Group("g1", [["l0:t0"], ["l0:t0"]])], Map());
        Assert.Empty(result.ValidGroups);
    }

    [Fact]
    public void Retains_valid_group_alongside_malformed_one()
    {
        var result = PhraseGroupValidator.ValidateAndBuild(
            [Group("g1", [["l9:t9"]]), Group("g2", [["l0:t0"]])], Map());
        var group = Assert.Single(result.ValidGroups);
        Assert.Equal("g2", group.ModelGroupId);
        Assert.Equal(1, result.DroppedCount);
    }

    [Fact]
    public void Caps_at_eight_groups_in_provider_order()
    {
        var groups = Enumerable.Range(0, 10)
            .Select(i => Group($"g{i}", [[$"l0:t{i % 2}"]]))
            .ToArray();
        var result = PhraseGroupValidator.ValidateAndBuild(groups, Map());
        Assert.Equal(8, result.ValidGroups.Count);
        Assert.Equal(2, result.DroppedCount);
    }

    [Fact]
    public void Drops_oversized_label()
    {
        var result = PhraseGroupValidator.ValidateAndBuild(
            [Group("g1", [["l0:t0"]], label: new string('x', PhraseGroup.MaxLabelLength + 1))], Map());
        Assert.Empty(result.ValidGroups);
    }

    private static ParsedPhraseGroup Group(string id, IReadOnlyList<IReadOnlyList<string>> parts, string? label = null)
        => new(id, "grammar",
            parts.Select(part => (IReadOnlyList<SentenceTokenId>)part.Select(SentenceTokenId.Parse).ToArray()).ToArray(),
            label ?? "标签", "中文意思", "中文语法解释");

    private static SentenceTokenReference Ref(string id, int sentenceIndex)
    {
        var (line, token) = (id[1] - '0', id[4] - '0');
        return new SentenceTokenReference(sentenceIndex, line, token, token, Token(), [new ScreenRect(0, 0, 10, 20)]);
    }

    private static Token Token()
        => new("あ", "あ", "あ", "あ", "あ", "あ",
            new PartsOfSpeech("", "", "", ""), "", "", "", 0);
}

/// <summary>Tokenizes the input text character by character so sentence-building tests can control each token precisely.</summary>
internal sealed class CharTokenizer : ITokenizer
{
    public IReadOnlyList<Token> Tokenize(string? text)
        => (text ?? string.Empty).Select((c, i) => new Token(
            c.ToString(), c.ToString(), c.ToString(), c.ToString(), c.ToString(), c.ToString(),
            new PartsOfSpeech("", "", "", ""), "", "", "", i)).ToArray();
}

public sealed class NonJapaneseSegmentFilterTests
{
    [Fact]
    public async Task Mixed_recognition_skips_non_japanese_segments_before_calling_provider()
    {
        var analyzer = new RecordingAnalyzer();
        var orchestrator = new PhraseAnalysisOrchestrator(analyzer, tokenBuilder: new SentenceTokenBuilder(new CharTokenizer()));

        var result = await orchestrator.AnalyzeAsync(Guid.NewGuid(),
        [
            Line("今日はいい天気だ。", y: 0),
            Line("CLn8Cl181286charactesMPlaintext", y: 50),
        ]);

        Assert.Equal(PhraseAnalysisOutcome.Success, result.Outcome);
        var sent = Assert.Single(analyzer.Requests);
        Assert.Equal("今日はいい天気だ。", sent.SegmentText);
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("UTF-8")]
    [InlineData("「」")]
    public async Task Pure_non_japanese_recognition_makes_zero_provider_calls_and_succeeds(string text)
    {
        var analyzer = new RecordingAnalyzer();
        var orchestrator = new PhraseAnalysisOrchestrator(analyzer, tokenBuilder: new SentenceTokenBuilder(new CharTokenizer()));

        var result = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line(text)]);

        Assert.Equal(PhraseAnalysisOutcome.Success, result.Outcome);
        Assert.Empty(analyzer.Requests);
    }

    [Theory]
    [InlineData("HPが100回復した。")]
    [InlineData("ｶﾀｶﾅ")]
    public async Task Segments_containing_japanese_or_halfwidth_kana_are_sent_to_provider(string text)
    {
        var analyzer = new RecordingAnalyzer();
        var orchestrator = new PhraseAnalysisOrchestrator(analyzer, tokenBuilder: new SentenceTokenBuilder(new CharTokenizer()));

        var result = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line(text)]);

        Assert.Equal(PhraseAnalysisOutcome.Success, result.Outcome);
        var sent = Assert.Single(analyzer.Requests);
        Assert.Equal(text, sent.SegmentText);
    }

    private static OcrLine Line(string text, int y = 0)
        => new(text.Select((c, i) => new OcrWord(c.ToString(), new ScreenRect(i * 10, y, 10, 20))).ToArray());

    private sealed class RecordingAnalyzer : ILlmPhraseAnalyzer
    {
        public List<PhraseAnalysisRequest> Requests { get; } = [];

        public Task<PhraseAnalysisResult> AnalyzeAsync(
            PhraseAnalysisRequest request,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
        }
    }
}

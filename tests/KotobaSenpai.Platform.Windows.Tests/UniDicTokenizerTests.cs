using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Platform.Windows;
using KotobaSenpai.Platform.Windows.Japanese;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.WordGrouping;

namespace KotobaSenpai.Platform.Windows.Tests;

/// <summary>
/// UniDic tokenizer tests. The missing-dictionary / invalid-version tests always run (no real dictionary needed);
/// the golden-corpus tests require a local UniDic dictionary (env var <c>KOTOBA_UNIDIC_DIR</c> or the machine's DokiDokiDict directory),
/// otherwise they are explicitly skipped with <c>Category=RequiresAssets</c>.
/// The dictionary-parsing and tokenizer <see cref="UniDicDictionaryMissing"/>/<see cref="UniDicDictionaryInvalid"/> branches are always covered.
/// </summary>
public sealed class UniDicTokenizerTests
{
    [RequiresAssetsTheory(TestAssetRequirement.UniDic)]
    [Trait("Category", "RequiresAssets")]
    [InlineData("頭を垂れる", "こうべ", new[] { 0, 3 })]
    [InlineData("踵を返す", "きびす", new[] { 0 })]
    public void Finds_pitch_for_a_reading_outside_the_best_tokenization(string text, string reading, int[] expected)
    {
        var dict = ResolveRequiredDictionary();
        using var tokenizer = new UniDicTokenizer(Logger, dict);
        var token = tokenizer.Tokenize(text)[0];

        Assert.NotEqual(reading, Kana.ToHiragana(token.Reading));
        Assert.Equal(expected, tokenizer.FindWordPitch(token, reading));
        Assert.Empty(tokenizer.FindWordPitch(token, "ほげ"));
    }

    [RequiresAssetsTheory(TestAssetRequirement.UniDic)]
    [Trait("Category", "RequiresAssets")]
    [InlineData("行った", "おこなっ", "五段-ワア行")]
    [InlineData("通った", "とおっ", "五段-ラ行")]
    public void Finds_cross_conjugation_type_verb_candidates_with_morphological_metadata(
        string text, string reading, string expectedConjugationType)
    {
        var dict = ResolveRequiredDictionary();
        using var tokenizer = new UniDicTokenizer(Logger, dict);
        var token = tokenizer.Tokenize(text)[0];

        Assert.NotEqual(reading, Kana.ToHiragana(token.Reading));
        var candidates = tokenizer.FindWordPitchCandidates(token, reading);
        Assert.NotEmpty(candidates);
        Assert.Contains(candidates, candidate =>
            candidate.HasMorphologicalMetadata
            && candidate.ConjugationType == expectedConjugationType
            && candidate.ConjugationForm == token.ConjugationForm);

        var wrongPos = new Token(token.Surface, token.Lemma, token.OrthBase, token.Reading, token.BaseReading,
            token.Pronunciation, new PartsOfSpeech("名詞", "普通名詞", "", ""), token.ConjugationType,
            token.ConjugationForm, token.AType, token.StartOffset, token.AConType, token.AModType);
        Assert.Empty(tokenizer.FindWordPitchCandidates(wrongPos, reading));

        var wrongCForm = new Token(token.Surface, token.Lemma, token.OrthBase, token.Reading, token.BaseReading,
            token.Pronunciation, token.PartsOfSpeech, token.ConjugationType, "未然形-一般",
            token.AType, token.StartOffset, token.AConType, token.AModType);
        Assert.Empty(tokenizer.FindWordPitchCandidates(wrongCForm, reading));
    }

    [RequiresAssetsTheory(TestAssetRequirement.UniDic)]
    [Trait("Category", "RequiresAssets")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Completed_block_plan_keeps_real_UniDic_grouping_and_provider_requests_aligned_after_reflow(bool sameLine)
    {
        var dict = ResolveRequiredDictionary();
        using var tokenizer = new UniDicTokenizer(Logger, dict);
        var resolver = new TokenBoundarySpanResolver(new EmptyDictionary());
        var analyzer = new ReplayAnalyzer();
        var orchestrator = new PhraseAnalysisOrchestrator(analyzer, tokenBuilder: new SentenceTokenBuilder(tokenizer, resolver));
        var grouping = new WordGroupingService(tokenizer, new SentenceSegmenter(), resolver);
        const string completed = "「時間も惜しいし、手早くいくわよ」";
        const string added = "青子の直球は、またも効果なくスルーされた。";
        static OcrLine Line(string text, int y = 0) => new(text.Select((c, i) =>
            new OcrWord(c.ToString(), new ScreenRect(i * 10, y, 10, 20))).ToArray());
        var originalPlan = orchestrator.PrepareAnalysis(Guid.NewGuid(), [Line(completed)]);
        var originalWords = grouping.Group(originalPlan.Lines, originalPlan.Segments);
        var original = await orchestrator.AnalyzeAsync(originalPlan);
        var currentText = completed[1..] + "、";
        IReadOnlyList<OcrLine> current = sameLine ? [Line(currentText + added)] : [Line(currentText), Line(added, 30)];
        var plan = orchestrator.PrepareAnalysis(Guid.NewGuid(), current);
        var preview = orchestrator.GetCachedAnalysis(plan);
        var words = grouping.Group(plan.Lines, plan.Segments);
        var session = WordOverlaySession.Start(new WindowTarget(new WindowHandle((nint)42), "Target", new ScreenRect(0, 0, 1000, 500)),
            words, preview.Groups, underlineSegmentIds: preview.SuccessfulSegmentIds);

        Assert.Equal(original.Groups.Select(group => group.SessionGroupId), preview.Groups.Select(group => group.SessionGroupId));
        Assert.Equal(originalWords.Select(word => (word.Surface, word.Reading)),
            words.Where(word => word.SegmentId == "s0-0").Select(word => (word.Surface, word.Reading)));
        Assert.Equal(originalWords.Count, session.Lines.Count);
        Assert.All(words.Where(word => word.SegmentId == "s0-0"), word => Assert.True(session.ShouldUnderline(word)));
        Assert.All(words.Where(word => word.SegmentId == "s1-1"), word => Assert.False(session.ShouldUnderline(word)));
        Assert.Equal(0, Assert.Single(Assert.Single(preview.Groups[0].Parts).Rects).X);
        var result = await orchestrator.AnalyzeAsync(plan);
        Assert.Equal([completed, added], analyzer.Texts);
        Assert.Equal(2, result.SuccessfulSegmentIds.Count);
        Assert.Null(result.Warning);
    }

    private sealed class EmptyDictionary : IBatchDictionaryLookup
    {
        public IReadOnlyDictionary<string, IReadOnlyList<DictionaryEntry>> LookupForms(IReadOnlyCollection<string> forms)
            => new Dictionary<string, IReadOnlyList<DictionaryEntry>>();
    }

    [RequiresAssetsFact(TestAssetRequirement.UniDic)]
    [Trait("Category", "RequiresAssets")]
    public async Task Recorded_four_sentence_sequence_reuses_real_UniDic_results_despite_trailing_quote_punctuation()
    {
        var dict = ResolveRequiredDictionary();
        using var tokenizer = new UniDicTokenizer(Logger, dict);
        var analyzer = new ReplayAnalyzer();
        var orchestrator = new PhraseAnalysisOrchestrator(analyzer, tokenBuilder: new SentenceTokenBuilder(tokenizer));
        const string first = "悪いけど、優しくしてあげる気はないから。";
        const string second = "時間も惜しいし、手早くいくわよ」";
        const string third = "「それは助かる。やっぱり時間は大切だ」";
        const string fourth = "青子の直球は、またも効果なくスルーされた。";
        static OcrLine Line(string text, int y) => new(text.Select((c, i) =>
            new OcrWord(c.ToString(), new ScreenRect(i * 10, y, 10, 20))).ToArray());
        IReadOnlyList<OcrLine>[] snapshots = [
            [Line("「" + first, 0)],
            [Line(first, 0), Line(second, 40)],
            [Line(first, 0), Line(second, 40), Line(third, 80)],
            [Line(first, 0), Line(second + "、", 40), Line(third, 80), Line("いやみ", 180), Line(fourth, 200)],
        ];
        PhraseAnalysisRun? previous = null;
        for (int i = 0; i < snapshots.Length; i++)
        {
            var preview = orchestrator.GetCachedAnalysis(Guid.NewGuid(), snapshots[i]);
            Assert.Equal(i, preview.SuccessfulSegmentIds.Count);
            if (previous is not null)
                Assert.Equal(previous.Groups.Select(group => group.SessionGroupId), preview.Groups.Select(group => group.SessionGroupId));
            previous = await orchestrator.AnalyzeAsync(Guid.NewGuid(), snapshots[i]);
            Assert.Equal(i + 1, previous.SuccessfulSegmentIds.Count);
            Assert.Equal(i + 1, analyzer.Texts.Count);
            Assert.Null(previous.Warning);
        }
        Assert.Equal(["「" + first, second, third, "いやみ" + fourth], analyzer.Texts);
    }

    [RequiresAssetsFact(TestAssetRequirement.UniDic)]
    [Trait("Category", "RequiresAssets")]
    public async Task Recorded_dialogue_reuses_two_cached_sentences_with_real_UniDic_after_a_third_sentence_appears()
    {
        var dict = ResolveRequiredDictionary();
        using var tokenizer = new UniDicTokenizer(Logger, dict);
        var analyzer = new ReplayAnalyzer();
        var orchestrator = new PhraseAnalysisOrchestrator(analyzer, tokenBuilder: new SentenceTokenBuilder(tokenizer));
        const string first = "いや、いいんだ、ごく一般的なんだろう。";
        const string second = "静希君で頼む。君は蒼崎でいいんだよな?」";
        const string third = "「ええ、よろしく」";
        static OcrLine Line(string text, int y) => new(text.Select((c, i) =>
            new OcrWord(c.ToString(), new ScreenRect(i * 10, y, 10, 20))).ToArray());
        var previous = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line(first, 0), Line(second, 40)]);
        var lines = new[] { Line("「" + first, 0), Line(second, 40), Line(third, 80) };

        var preview = orchestrator.GetCachedAnalysis(Guid.NewGuid(), lines);
        Assert.Contains("s0-0", preview.SuccessfulSegmentIds);
        Assert.Contains("s1-1", preview.SuccessfulSegmentIds);
        Assert.Equal(previous.Groups.Select(group => group.SessionGroupId), preview.Groups.Select(group => group.SessionGroupId));
        var completed = await orchestrator.AnalyzeAsync(Guid.NewGuid(), lines);

        Assert.Equal([first, second, third], analyzer.Texts);
        Assert.Equal(3, completed.SuccessfulSegmentIds.Count);
        Assert.Equal("いや", Assert.Single(preview.Groups[0].Parts).Surface);
        Assert.Equal(10, Assert.Single(Assert.Single(preview.Groups[0].Parts).Rects).X);
        Assert.Null(completed.Warning);
    }

    [RequiresAssetsFact(TestAssetRequirement.UniDic)]
    [Trait("Category", "RequiresAssets")]
    public async Task Recorded_dialogue_with_misread_quotes_only_sends_the_new_wrapped_sentence()
    {
        var dict = ResolveRequiredDictionary();
        using var tokenizer = new UniDicTokenizer(Logger, dict);
        var analyzer = new ReplayAnalyzer();
        var orchestrator = new PhraseAnalysisOrchestrator(analyzer, tokenBuilder: new SentenceTokenBuilder(tokenizer));
        const string first = "「……なんだ、人のことは言えないか。";
        const string second = "「うちもあんがい、時代錯誤な家だった。";
        const string current = "いうちもあんがい、時代錯誤な家だった」";
        const string third = "「なんとなく愉快な気持ちになって、青子はお茶にする事に";
        static OcrLine Line(string text, int y) => new(text.Select((c, i) =>
            new OcrWord(c.ToString(), new ScreenRect(i * 10, y, 10, 20))).ToArray());

        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line(first, 0), Line(second, 40)]);
        var plan = orchestrator.PrepareAnalysis(Guid.NewGuid(),
            [Line(first, 0), Line(current, 40), Line(third, 80), Line("した。", 120)]);
        var preview = orchestrator.GetCachedAnalysis(plan);
        var run = await orchestrator.AnalyzeAsync(plan);

        Assert.Equal([first, second, third + "した。"], analyzer.Texts);
        Assert.Equal([first, current, third + "した。"], preview.Sentences.Select(sentence => sentence.SourceText));
        Assert.Equal([SentenceTranslationState.Ready, SentenceTranslationState.Ready, SentenceTranslationState.Pending],
            preview.Sentences.Select(sentence => sentence.State));
        Assert.Equal(2, preview.SuccessfulSegmentIds.Count);
        Assert.Equal(3, run.SuccessfulSegmentIds.Count);
        Assert.Null(run.Warning);
    }

    private sealed class ReplayAnalyzer : ILlmPhraseAnalyzer
    {
        public List<string> Texts { get; } = [];
        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
        {
            Texts.Add(request.SegmentText);
            var token = request.Tokens.First(reference => !reference.Token.Surface.All(c => "「」『』".Contains(c)));
            return Task.FromResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success,
                [new ParsedPhraseGroup("content", "grammar", [[token.Id]], "label", "meaning", "grammar")]));
        }
    }

    private static readonly ILogger Logger = new NullLogger();

    [Fact]
    public void Constructor_throws_unicdic_dictionary_missing_for_missing_runtime_files()
    {
        var emptyDir = Path.Combine(Path.GetTempPath(), "unicdic-missing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(emptyDir);
        try
        {
            var ex = Assert.Throws<WindowsPlatformException>(() => new UniDicTokenizer(Logger, emptyDir));
            Assert.Equal(ErrorCodes.UniDicDictionaryMissing, ex.ErrorCode);
        }
        finally
        {
            Directory.Delete(emptyDir, recursive: true);
        }
    }

    [Fact]
    public void Constructor_throws_unicdic_dictionary_invalid_for_invalid_format()
    {
        var dir = Path.Combine(Path.GetTempPath(), "unicdic-invalid-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // All four runtime files present, but dicrc does not use the unidic22 format → Invalid (not Missing).
            foreach (var f in UniDicAssets.RequiredRuntimeFiles)
                File.WriteAllText(Path.Combine(dir, f), "x");
            File.WriteAllText(Path.Combine(dir, UniDicAssets.DicrcFileName), "output-format-type = mecab-ipadic");

            var ex = Assert.Throws<WindowsPlatformException>(() => new UniDicTokenizer(Logger, dir));
            Assert.Equal(ErrorCodes.UniDicDictionaryInvalid, ex.ErrorCode);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Constructor_requires_dictionary_even_for_empty_input()
    {
        var ex = Assert.Throws<WindowsPlatformException>(() => new UniDicTokenizer(Logger, Path.GetTempPath()));
        Assert.Equal(ErrorCodes.UniDicDictionaryMissing, ex.ErrorCode);
    }

    [RequiresAssetsFact(TestAssetRequirement.UniDic)]
    [Trait("Category", "RequiresAssets")]
    public void Golden_sentence_returns_expected_fields_and_offsets()
    {
        var dict = ResolveRequiredDictionary();

        var tokenizer = new UniDicTokenizer(Logger, dict);
        var tokens = tokenizer.Tokenize("日本語の解析テストです。");

        Assert.Equal(["日本", "語", "の", "解析", "テスト", "です", "。"],
            tokens.Select(t => t.Surface));

        // Verified golden values: surface / offset / lemma / reading / part of speech.
        Assert.Equal("日本", tokens[0].Surface);
        Assert.Equal(0, tokens[0].StartOffset);
        Assert.Equal("ニッポン", tokens[0].Reading);
        Assert.Equal("解析", tokens[3].Surface);
        Assert.Equal(4, tokens[3].StartOffset);
        Assert.Equal(new PartsOfSpeech("名詞", "普通名詞", "サ変可能", "*"), tokens[3].PartsOfSpeech);

        // Each token's source-text slice must match its surface (offsets are UTF-16 code-unit starts).
        const string input = "日本語の解析テストです。";
        foreach (var t in tokens)
            Assert.Equal(t.Surface, input.Substring(t.StartOffset, t.Surface.Length));
    }

    [RequiresAssetsFact(TestAssetRequirement.UniDic)]
    [Trait("Category", "RequiresAssets")]
    public void Conjugated_verb_reports_lemma_separate_reading_fields()
    {
        var dict = ResolveRequiredDictionary();

        var tokenizer = new UniDicTokenizer(Logger, dict);
        var tokens = tokenizer.Tokenize("買った");
        var buy = tokens.Single(t => t.Surface == "買っ");

        Assert.Equal("買う", buy.Lemma);            // 語彙素 = dictionary form
        Assert.Equal("買う", buy.OrthBase);          // 書字形基本形
        Assert.Equal("カッ", buy.Reading);           // 仮名形出現形
        Assert.Equal("カウ", buy.BaseReading);       // 仮名形基本形
        Assert.Equal("カッ", buy.Pronunciation);     // 発音形出現形
        Assert.Equal("動詞", buy.PartsOfSpeech.Pos1);
        Assert.Equal("五段-ワア行", buy.ConjugationType);
        Assert.Equal("連用形-促音便", buy.ConjugationForm);
    }

    [RequiresAssetsFact(TestAssetRequirement.UniDic)]
    [Trait("Category", "RequiresAssets")]
    public void UniDic310_segmentation_splits_aluminum_foil()
    {
        var dict = ResolveRequiredDictionary();

        var tokenizer = new UniDicTokenizer(Logger, dict);
        var tokens = tokenizer.Tokenize("アルミホイルを買った");
        // UniDic 3.1.0 (a 2.3.0 revision) splits foreign-language abbreviations into two short units.
        Assert.Contains(tokens, t => t.Surface == "アルミ");
        Assert.Contains(tokens, t => t.Surface == "ホイル");
    }

    [RequiresAssetsFact(TestAssetRequirement.UniDic)]
    [Trait("Category", "RequiresAssets")]
    public void Multi_value_accent_field_is_preserved_as_raw()
    {
        var dict = ResolveRequiredDictionary();

        var tokenizer = new UniDicTokenizer(Logger, dict);
        var tokens = tokenizer.Tokenize("覆うふりをした。");
        var cover = tokens.Single(t => t.Surface == "覆う");

        // The strongly-typed property decodes the aType multi-value field (with quotes/commas), keeping it as the original string.
        Assert.Equal("0,2", cover.AType);
        Assert.Equal(0, cover.PitchAccentPosition);
    }

    [RequiresAssetsFact(TestAssetRequirement.UniDic)]
    [Trait("Category", "RequiresAssets")]
    public void Exposes_UniDic_accent_connection_and_modification_types_and_resolves_conjugations()
    {
        var dict = ResolveRequiredDictionary();

        using var tokenizer = new UniDicTokenizer(Logger, dict);
        var tabeteTokens = tokenizer.Tokenize("食べて");
        Assert.Equal("C1", tabeteTokens[0].AConType);
        Assert.Equal("M4@1", tabeteTokens[0].AModType);
        Assert.Contains("動詞%F1", tabeteTokens[1].AConType);

        var tabeyou = Assert.Single(tokenizer.Tokenize("食べよう"));
        Assert.Equal("M1@1", tabeyou.AModType);

        var resolver = new SpanPitchResolver(new EmptyAccentDictionary());
        var cases = new (string Input, int Expected)[]
        {
            ("食べて", 1),
            ("食べなかった", 2),
            ("行かなかった", 3),
            ("食べませんでした", 4),
            ("食べさせられた", 5),
            ("行きます", 3),
            ("行った", 0),
            ("高かった", 2),
            ("赤かった", 2),
            ("つけて", 2),
            ("助けて", 3),
            ("食べよう", 3),
            ("行こう", 2),
            ("論理的", 0),
            ("物理学", 3),
            ("食べやすい", 4),
            ("食べすぎる", 4),
        };
        foreach (var (input, expected) in cases)
        {
            var tokens = tokenizer.Tokenize(input);
            var span = new LookupSpan(tokens, tokens[0].Lemma, []);
            var word = new GroupedWord(span, new ScreenRect(0, 0, 40, 20));
            var pitch = Assert.Single(resolver.Resolve([word]));
            Assert.NotNull(pitch);
            Assert.Equal(SpanPitchSource.MorphologicalRule, pitch.Source);
            Assert.Equal([expected], pitch.Positions);
        }
    }

    private sealed class EmptyAccentDictionary : IPitchAccentDictionary
    {
        public IReadOnlyDictionary<(string Surface, string Reading), IReadOnlyList<int>> FindByKeys(
            IReadOnlyCollection<(string Surface, string Reading)> keys)
            => new Dictionary<(string Surface, string Reading), IReadOnlyList<int>>();
    }

    [RequiresAssetsFact(TestAssetRequirement.UniDic)]
    [Trait("Category", "RequiresAssets")]
    public void Whitespace_offsets_are_utf16_code_units()
    {
        var dict = ResolveRequiredDictionary();

        var tokenizer = new UniDicTokenizer(Logger, dict);
        var tokens = tokenizer.Tokenize("  日本\n語").ToArray();

        Assert.Equal("日本", tokens[0].Surface);
        Assert.Equal(2, tokens[0].StartOffset);   // two leading spaces
        Assert.Equal("語", tokens[1].Surface);
        Assert.Equal(5, tokens[1].StartOffset);   // 2 + 2 + 1(\n)
    }

    [Fact]
    public void Manual_token_defaults_IsUnknown_to_false_and_preserves_explicit_true()
    {
        var defaultToken = new Token("日", "日", "日", "ニチ", "ニチ", "ニチ",
            new PartsOfSpeech("名詞", "", "", ""), "", "", "", 0);
        var unknownToken = new Token("䶮", "䶮", "䶮", "", "", "",
            new PartsOfSpeech("名詞", "", "", ""), "", "", "", 0, isUnknown: true);

        Assert.False(defaultToken.IsUnknown);
        Assert.True(unknownToken.IsUnknown);
    }

    [RequiresAssetsFact(TestAssetRequirement.UniDic)]
    [Trait("Category", "RequiresAssets")]
    public void Exposes_IsUnknown_for_known_and_out_of_vocabulary_tokens()
    {
        var dict = ResolveRequiredDictionary();

        using var tokenizer = new UniDicTokenizer(Logger, dict);
        var tokens = tokenizer.Tokenize("日本語䶮爩");

        Assert.Equal(["日本", "語", "䶮爩"], tokens.Select(t => t.Surface));
        Assert.False(tokens[0].IsUnknown);
        Assert.False(tokens[1].IsUnknown);
        Assert.True(tokens[2].IsUnknown);
    }

    [RequiresAssetsFact(TestAssetRequirement.UniDic)]
    [Trait("Category", "RequiresAssets")]
    public void Concurrent_tokenization_is_deterministic()
    {
        var dict = ResolveRequiredDictionary();

        var tokenizer = new UniDicTokenizer(Logger, dict);
        var sentence = "日本語の解析テストです。";
        var expected = tokenizer.Tokenize(sentence).ToArray();

        // Concurrent use of the same single instance: results match isolated calls, no exceptions, no field cross-talk.
        Parallel.For(0, 64, _ =>
        {
            var actual = tokenizer.Tokenize(sentence).ToArray();
            Assert.Equal(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.Equal(expected[i].Surface, actual[i].Surface);
                Assert.Equal(expected[i].Lemma, actual[i].Lemma);
                Assert.Equal(expected[i].Reading, actual[i].Reading);
                Assert.Equal(expected[i].StartOffset, actual[i].StartOffset);
            }
        });
    }

    private static string ResolveRequiredDictionary()
    {
        var dict = TestAssetLocator.TryResolveUniDic();
        Assert.True(dict is not null,
            "Expected UniDic dictionary directory. Run scripts/Prepare-UniDic.ps1 and set KOTOBA_UNIDIC_DIR.");
        return dict!;
    }

    private sealed class NullLogger : ILogger
    {
        public void Log(LogLevel level, Exception? exception, string message, params object[] args) { }
    }
}

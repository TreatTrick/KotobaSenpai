using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Core.Workflow;

namespace KotobaSenpai.Core.Tests.Workflow;

/// <summary>
/// Verifies two-stage contextual reading disambiguation and pitch recalculation across 14 Japanese
/// polysemous/homograph words (28 contrasting contexts plus same-sentence dual occurrences).
/// </summary>
public sealed class ContextualHomographReadingTests
{
    public static TheoryData<string, string, string, string, int, string, int, bool, string> HomographCases() => new()
    {
        // 1. 一時: いちじ (time of day) vs いっとき (temporary)
        { "一時", "もうすぐ一時になる。", "一時", "いちじ", 2, "いちじ", 2, false, "one o'clock" },
        { "一時", "一時の気の迷いだ。", "一時", "いちじ", 2, "いっとき", 4, true, "temporary moment" },
        // 2. 額: がく (amount) vs ひたい (forehead)
        { "額", "支払う額は大きい。", "額", "がく", 0, "がく", 0, false, "monetary amount" },
        { "額", "額に汗をかく。", "額", "がく", 0, "ひたい", 0, true, "forehead" },
        // 3. 開く: ひらく (open a book) vs あく (door opens)
        { "開く", "本を開く。", "開く", "ひらく", 2, "ひらく", 2, false, "to open a book" },
        { "開く", "ドアが開く。", "開く", "ひらく", 2, "あく", 0, true, "to open (intransitive door)" },
        // 4. 辛い: つらい (painful) vs からい (spicy)
        { "辛い", "別れは辛い。", "辛い", "つらい", 0, "つらい", 0, false, "heartbreaking" },
        { "辛い", "このカレーは辛い。", "辛い", "つらい", 0, "からい", 2, true, "spicy hot" },
        // 5. 今日: きょう (today) vs こんにち (nowadays)
        { "今日", "今日はいい天気だ。", "今日", "きょう", 1, "きょう", 1, false, "today" },
        { "今日", "今日の社会問題。", "今日", "きょう", 1, "こんにち", 1, true, "present day" },
        // 6. 明日: あす (tomorrow formal) vs あした (tomorrow everyday)
        { "明日", "明日に向かって歩く。", "明日", "あす", 2, "あす", 2, false, "tomorrow (literary)" },
        { "明日", "明日また会おう。", "明日", "あす", 2, "あした", 3, true, "tomorrow (colloquial)" },
        // 7. 人気: にんき (popularity) vs ひとけ (sign of people)
        { "人気", "人気が高い店だ。", "人気", "にんき", 0, "にんき", 0, false, "popularity" },
        { "人気", "人気のない廊下。", "人気", "にんき", 0, "ひとけ", 0, true, "presence of people" },
        // 8. 生物: せいぶつ (living creature) vs なまもの (raw food)
        { "生物", "海の生物を調べる。", "生物", "せいぶつ", 1, "せいぶつ", 1, false, "living organism" },
        { "生物", "夏は生物に気をつける。", "生物", "せいぶつ", 1, "なまもの", 2, true, "perishable raw food" },
        // 9. 下手: へた (unskilled) vs したて (humble position)
        { "下手", "絵が下手だ。", "下手", "へた", 2, "へた", 2, false, "unskilled" },
        { "下手", "下手から声をかける。", "下手", "へた", 2, "したて", 0, true, "humble deference" },
        // 10. 角: かど (corner) vs つの (horn)
        { "角", "次の角を曲がる。", "角", "かど", 1, "かど", 1, false, "street corner" },
        { "角", "牛の角を触る。", "角", "かど", 1, "つの", 2, true, "animal horn" },
        // 11. 大家: おおや (landlord) vs たいか (master/authority)
        { "大家", "大家に家賃を払う。", "大家", "おおや", 1, "おおや", 1, false, "landlord" },
        { "大家", "音楽の大家に学ぶ。", "大家", "おおや", 1, "たいか", 1, true, "grand master" },
        // 12. 工夫: くふう (devising) vs こうふ (laborer)
        { "工夫", "少し工夫が必要だ。", "工夫", "くふう", 0, "くふう", 0, false, "ingenuity" },
        { "工夫", "工事現場の工夫が働く。", "工夫", "くふう", 0, "こうふ", 1, true, "construction worker" },
        // 13. 心中: しんじゅう (double suicide) vs しんちゅう (inner feelings)
        { "心中", "心中を図る。", "心中", "しんじゅう", 0, "しんじゅう", 0, false, "double suicide" },
        { "心中", "心中を察する。", "心中", "しんじゅう", 0, "しんちゅう", 1, true, "one's innermost thoughts" },
        // 14. 表: おもて (exterior/outside) vs ひょう (table/chart)
        { "表", "表に出ろ。", "表", "ひょう", 0, "おもて", 3, true, "outside" },
        { "表", "結果をまとめた表。", "表", "おもて", 3, "ひょう", 0, true, "summary table" },
    };

    [Theory]
    [MemberData(nameof(HomographCases))]
    public async Task Disambiguates_homograph_reading_and_updates_pitch_for_context(
        string headword,
        string sentence,
        string expectedSurface,
        string localReading,
        int expectedLocalPitch,
        string expectedContextualReading,
        int expectedContextualPitch,
        bool expectOverridden,
        string contextualMeaning)
    {
        var overlay = new RecordingOverlay();
        var analyzer = new StubHomographAnalyzer(words =>
        [
            new ParsedWordMeaning(headword, "名詞", contextualMeaning, "Contextual reading",
                expectOverridden ? expectedContextualReading : string.Empty),
        ]);
        using var service = CreateService(sentence, overlay, analyzer);

        await service.RecognizeAndShowAsync(Target());

        Assert.Equal(2, overlay.Sessions.Count);
        var previewWord = overlay.Sessions[0].Words.Single(word => word.Surface == expectedSurface);
        Assert.Equal(localReading, Kana.ToHiragana(previewWord.Reading));
        Assert.False(previewWord.HasOverriddenReading);
        Assert.NotNull(previewWord.SpanPitch);
        Assert.Equal(expectedLocalPitch, previewWord.SpanPitch.Positions[0]);

        var finalSession = overlay.Sessions[1];
        var finalWord = finalSession.Words.Single(word => word.Surface == expectedSurface);
        Assert.Equal(expectedContextualReading, Kana.ToHiragana(finalWord.Reading));
        Assert.Equal(expectOverridden, finalWord.HasOverriddenReading);
        Assert.NotNull(finalWord.SpanPitch);
        Assert.Equal(expectedContextualPitch, finalWord.SpanPitch.Positions[0]);

        var meaning = finalSession.TryGetMeaning(finalWord);
        Assert.NotNull(meaning);
        Assert.Equal(contextualMeaning, meaning.Meaning);
        Assert.Equal(expectedContextualReading, Kana.ToHiragana(meaning.Reading));
        Assert.Equal(expectOverridden, meaning.HasOverriddenReading);
        Assert.NotNull(meaning.LexicalPitch);
        Assert.Equal(expectedContextualPitch, meaning.LexicalPitch.Entries[0].Positions[0]);
    }

    [Fact]
    public async Task Same_sentence_repeated_homographs_and_third_ichiji_reading_bind_independently()
    {
        const string sentence = "もうすぐ一時になるが、一時の気の迷いで、額に汗をかくが支払う額は大きい。";
        var overlay = new RecordingOverlay();
        var analyzer = new StubHomographAnalyzer(_ =>
        [
            new ParsedWordMeaning("一時", "名詞", "one o'clock", "time", ""),
            new ParsedWordMeaning("一時", "名詞", "moment", "temporary", "ひととき"),
            new ParsedWordMeaning("額", "名詞", "forehead", "body part", "ひたい"),
            new ParsedWordMeaning("額", "名詞", "sum of money", "amount", ""),
        ]);
        using var service = CreateService(sentence, overlay, analyzer);

        await service.RecognizeAndShowAsync(Target());

        var session = overlay.Sessions[^1];
        var ichijiWords = session.Words.Where(word => word.Surface == "一時").ToArray();
        Assert.Equal(2, ichijiWords.Length);
        Assert.Equal("いちじ", Kana.ToHiragana(ichijiWords[0].Reading));
        Assert.False(ichijiWords[0].HasOverriddenReading);
        Assert.Equal(2, ichijiWords[0].SpanPitch!.Positions[0]);
        Assert.Equal("one o'clock", session.TryGetMeaning(ichijiWords[0])!.Meaning);

        Assert.Equal("ひととき", Kana.ToHiragana(ichijiWords[1].Reading));
        Assert.True(ichijiWords[1].HasOverriddenReading);
        Assert.Equal(2, ichijiWords[1].SpanPitch!.Positions[0]);
        Assert.Equal("moment", session.TryGetMeaning(ichijiWords[1])!.Meaning);

        var gakuWords = session.Words.Where(word => word.Surface == "額").ToArray();
        Assert.Equal(2, gakuWords.Length);
        Assert.Equal("ひたい", Kana.ToHiragana(gakuWords[0].Reading));
        Assert.True(gakuWords[0].HasOverriddenReading);
        Assert.Equal(0, gakuWords[0].SpanPitch!.Positions[0]);
        Assert.Equal("forehead", session.TryGetMeaning(gakuWords[0])!.Meaning);

        Assert.Equal("がく", Kana.ToHiragana(gakuWords[1].Reading));
        Assert.False(gakuWords[1].HasOverriddenReading);
        Assert.Equal(0, gakuWords[1].SpanPitch!.Positions[0]);
        Assert.Equal("sum of money", session.TryGetMeaning(gakuWords[1])!.Meaning);
    }

    [Fact]
    public async Task Overridden_inflected_homograph_recalculates_whole_span_morphological_pitch()
    {
        var tokenizer = new HomographTestTokenizer();
        var spanResolver = new TokenBoundarySpanResolver(new HomographDictionaryLookup());
        var segmenter = new SentenceSegmenter();
        var lookup = new InflectedCandidateLookup([
            new WordPitchCandidate([2], "2", "C1", "M4@1", "下一段-カ行", "連用形-一般"),
        ]);
        var pitchResolver = new WordPitchResolver(new HomographPitchDictionary(), lookup);
        var overlay = new RecordingOverlay();
        var analyzer = new StubHomographAnalyzer(_ =>
        [
            new ParsedWordMeaning("避けて", "動詞", "avoid/dodge", "contextual override", "よけて"),
        ]);
        var orchestrator = new PhraseAnalysisOrchestrator(
            analyzer,
            segmenter,
            new SentenceTokenBuilder(tokenizer, spanResolver));

        using var service = new WordOverlayApplicationService(
            new SingleSentenceRecognizer("避けて"),
            new WordGroupingService(tokenizer, segmenter, spanResolver),
            overlay,
            orchestrator,
            new WordOverlayWorkflowOptions(PitchResolver: pitchResolver));

        await service.RecognizeAndShowAsync(Target());

        Assert.Equal(2, overlay.Sessions.Count);
        var finalSession = overlay.Sessions[1];
        var finalWord = Assert.Single(finalSession.Words);
        Assert.Equal("避けて", finalWord.Surface);
        Assert.Equal("よけて", Kana.ToHiragana(finalWord.Reading));
        Assert.True(finalWord.HasOverriddenReading);
        Assert.NotNull(finalWord.SpanPitch);
        Assert.Equal(SpanPitchSource.MorphologicalRule, finalWord.SpanPitch.Source);
        Assert.Equal([1], finalWord.SpanPitch.Positions);
        Assert.Null(finalWord.WordPitch);
        Assert.Empty(finalWord.CorrectedPitchAccents);

        var meaning = finalSession.TryGetMeaning(finalWord);
        Assert.NotNull(meaning);
        Assert.NotNull(meaning.LexicalPitch);
        Assert.Equal([1], meaning.LexicalPitch.Entries[0].Positions);
        Assert.False(meaning.LexicalPitch.ShowComponentsWhenDistinct);
    }

    [Fact]
    public async Task ApplyReadingOverrides_refreshes_accentual_phrase_pitch_on_host_and_adjacent_particle()
    {
        var tokenizer = new HomographTestTokenizer();
        var spanResolver = new TokenBoundarySpanResolver(new HomographDictionaryLookup());
        var segmenter = new SentenceSegmenter();
        var pitchResolver = new WordPitchResolver(new HomographPitchDictionary(), new EmptyWordPitchLookup());
        var overlay = new RecordingOverlay();
        var analyzer = new StubHomographAnalyzer(_ =>
        [
            new ParsedWordMeaning("額", "名詞", "forehead", "contextual reading", "ひたい"),
            new ParsedWordMeaning("に", "助詞", "on", "particle", ""),
        ]);
        var orchestrator = new PhraseAnalysisOrchestrator(
            analyzer,
            segmenter,
            new SentenceTokenBuilder(tokenizer, spanResolver));

        using var service = new WordOverlayApplicationService(
            new SingleSentenceRecognizer("額に"),
            new WordGroupingService(tokenizer, segmenter, spanResolver),
            overlay,
            orchestrator,
            new WordOverlayWorkflowOptions(PitchResolver: pitchResolver));

        await service.RecognizeAndShowAsync(Target());

        Assert.Equal(2, overlay.Sessions.Count);
        var previewWords = overlay.Sessions[0].Words;
        var finalWords = overlay.Sessions[1].Words;
        Assert.Equal(previewWords.Select(w => (w.Surface, w.SegmentSpanIndex)),
            finalWords.Select(w => (w.Surface, w.SegmentSpanIndex)));

        // Preview: 額(がく)[0,2] -> [0] + に(F1) -> [0] (LHH)
        Assert.Equal([false, true], previewWords[0].PhrasePitch!.HighMorae);
        Assert.Equal([true], previewWords[1].PhrasePitch!.HighMorae);
        Assert.True(previewWords[1].PhrasePitch!.EndsHeibanPhrase);

        // Final: 額(ひたい)[0] + に(F1) -> [0] (LHHH)
        Assert.Equal("ひたい", Kana.ToHiragana(finalWords[0].Reading));
        Assert.Equal([false, true, true], finalWords[0].PhrasePitch!.HighMorae);
        Assert.False(finalWords[0].PhrasePitch!.EndsHeibanPhrase);
        Assert.Equal([true], finalWords[1].PhrasePitch!.HighMorae);
        Assert.True(finalWords[1].PhrasePitch!.EndsHeibanPhrase);
        Assert.Null(finalWords[1].SpanPitch);
    }

    [Fact]
    public async Task Contiguous_llm_phrase_group_populates_covered_span_indices_and_updates_pitch_without_reading_overrides()
    {
        var tokenizer = new StubSequenceTokenizer([
            new Token("青", "青", "青", "アオ", "アオ", "アオ", new("名詞", "普通名詞", "一般", ""), "*", "*", "1", 0, "C1", "*"),
            new Token("子", "子", "子", "コ", "コ", "コ", new("名詞", "普通名詞", "一般", ""), "*", "*", "0", 1, "C4", "*"),
            new Token("は", "は", "は", "ワ", "ハ", "ワ", new("助詞", "係助詞", "", ""), "*", "*", "*", 2, "動詞%F2@0,名詞%F1,形容詞%F2@-1", "*"),
        ]);
        var spanResolver = new TokenBoundarySpanResolver(new EmptyDictionaryLookup());
        var segmenter = new SentenceSegmenter();
        var pitchResolver = new WordPitchResolver(new EmptyPitchDictionary(), new EmptyWordPitchLookup(), new StubGroupNeuralPredictor(1, 0.52f));
        var analyzer = new StubGroupAnalyzer(req =>
        {
            var aoId = req.LocalSpans.Single(s => s.Surface == "青").TokenIds[0];
            var koId = req.LocalSpans.Single(s => s.Surface == "子").TokenIds[0];
            return [new ParsedPhraseGroup("g0", "compound_noun", [[aoId], [koId]], "青子", "Aoko", "proper name")];
        });
        var orchestrator = new PhraseAnalysisOrchestrator(analyzer, segmenter, new SentenceTokenBuilder(tokenizer, spanResolver));
        var overlay = new RecordingOverlay();
        using var service = new WordOverlayApplicationService(
            new SingleSentenceRecognizer("青子は"),
            new WordGroupingService(tokenizer, segmenter, spanResolver),
            overlay,
            orchestrator,
            new WordOverlayWorkflowOptions(PitchResolver: pitchResolver));

        await service.RecognizeAndShowAsync(Target());

        Assert.Equal(2, overlay.Sessions.Count);
        var previewWords = overlay.Sessions[0].Words;
        Assert.Null(previewWords[0].PhrasePitch);
        Assert.Equal(0, previewWords[1].PhrasePitch!.PhraseAccentPosition);

        var finalSession = overlay.Sessions[1];
        Assert.Equal([0, 1], finalSession.PhraseGroups.Single().CoveredSpanIndices);
        Assert.All(finalSession.Words, w =>
        {
            Assert.NotNull(w.PhrasePitch);
            Assert.Equal(1, w.PhrasePitch!.PhraseAccentPosition);
            Assert.Equal(4, w.PhrasePitch.PhraseMoraCount);
            Assert.False(w.PhrasePitch.EndsHeibanPhrase);
        });
        Assert.Equal([true, false], finalSession.Words[0].PhrasePitch!.HighMorae);
        Assert.Equal([false], finalSession.Words[1].PhrasePitch!.HighMorae);
        Assert.Equal([false], finalSession.Words[2].PhrasePitch!.HighMorae);
    }

    private sealed class StubSequenceTokenizer(IReadOnlyList<Token> tokens) : ITokenizer
    {
        public IReadOnlyList<Token> Tokenize(string? text) => tokens;
    }

    private sealed class EmptyDictionaryLookup : IBatchDictionaryLookup
    {
        public IReadOnlyDictionary<string, IReadOnlyList<DictionaryEntry>> LookupForms(IReadOnlyCollection<string> forms)
            => new Dictionary<string, IReadOnlyList<DictionaryEntry>>(StringComparer.Ordinal);
    }

    private sealed class EmptyPitchDictionary : IPitchAccentDictionary
    {
        public IReadOnlyDictionary<(string Surface, string Reading), IReadOnlyList<int>> FindByKeys(
            IReadOnlyCollection<(string Surface, string Reading)> keys)
            => new Dictionary<(string Surface, string Reading), IReadOnlyList<int>>();
    }

    private sealed class StubGroupNeuralPredictor(int accentPosition, float confidence) : INeuralPitchPredictor
    {
        public bool IsAvailable => true;
        public float PhraseConfidenceThreshold => 0.96f;
        public float CompoundConfidenceThreshold => 0.85f;
        public float GroupCompoundConfidenceThreshold => 0.50f;
        public NeuralSentencePrediction? PredictSentence(IReadOnlyList<Token> tokens) => null;
        public NeuralCompoundPrediction? PredictCompound(IReadOnlyList<Token> tokens) => new(accentPosition, confidence);
    }

    private sealed class StubGroupAnalyzer(Func<PhraseAnalysisRequest, IReadOnlyList<ParsedPhraseGroup>> buildGroups) : ILlmPhraseAnalyzer
    {
        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, buildGroups(request))
            {
                Words = [],
                Translation = "Test translation",
            });
    }

    private static WordOverlayApplicationService CreateService(
        string sentence,
        RecordingOverlay overlay,
        ILlmPhraseAnalyzer analyzer)
    {
        var tokenizer = new HomographTestTokenizer();
        var spanResolver = new TokenBoundarySpanResolver(new HomographDictionaryLookup());
        var segmenter = new SentenceSegmenter();
        var pitchResolver = new WordPitchResolver(new HomographPitchDictionary(), new EmptyWordPitchLookup());
        var orchestrator = new PhraseAnalysisOrchestrator(
            analyzer,
            segmenter,
            new SentenceTokenBuilder(tokenizer, spanResolver));

        return new WordOverlayApplicationService(
            new SingleSentenceRecognizer(sentence),
            new WordGroupingService(tokenizer, segmenter, spanResolver),
            overlay,
            orchestrator,
            new WordOverlayWorkflowOptions(PitchResolver: pitchResolver));
    }

    private static WindowTarget Target() => new(new WindowHandle((nint)42), "VN", new ScreenRect(0, 0, 1000, 500));

    private sealed class SingleSentenceRecognizer(string sentence) : IWindowWordRecognizer
    {
        public Task<WordRecognitionResult> RecognizeAsync(
            Guid recognitionId,
            WindowTarget target,
            CancellationToken cancellationToken = default,
            ScreenRect? region = null)
        {
            var words = sentence.Select((ch, i) =>
                new OcrWord(ch.ToString(), new ScreenRect(i * 20, 0, 20, 30))).ToArray();
            return Task.FromResult(new WordRecognitionResult(1000, 500, [new OcrLine(words)]));
        }
    }

    private sealed class RecordingOverlay : IOverlayRenderer
    {
        public List<WordOverlaySession> Sessions { get; } = [];
        public void Show(WordOverlaySession session, Func<bool>? canRender = null) => Sessions.Add(session);
        public void Hide() { }
        public void Suspend() { }
    }

    private sealed class StubHomographAnalyzer(Func<IReadOnlyList<LocalSpanSummary>, IReadOnlyList<ParsedWordMeaning>> buildWords)
        : ILlmPhraseAnalyzer
    {
        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, [])
            {
                Words = buildWords(request.LocalSpans),
                Translation = "Test translation",
            });
    }

    private sealed class EmptyWordPitchLookup : IWordPitchLookup
    {
        public IReadOnlyList<int> FindWordPitch(Token source, string reading) => [];
    }

    private sealed class InflectedCandidateLookup(IReadOnlyList<WordPitchCandidate> candidates) : IWordPitchLookup
    {
        public IReadOnlyList<int> FindWordPitch(Token source, string reading)
            => candidates.SelectMany(candidate => candidate.Positions).Distinct().ToArray();

        public IReadOnlyList<WordPitchCandidate> FindWordPitchCandidates(Token source, string reading)
            => candidates;
    }

    private sealed class HomographDictionaryLookup : IBatchDictionaryLookup
    {
        private static readonly Dictionary<string, IReadOnlyList<DictionaryEntry>> Entries = new(StringComparer.Ordinal)
        {
            ["一時"] = [new DictionaryEntry("一時", "いちじ", []), new DictionaryEntry("ひと時", "ひととき", [])],
            ["一時に"] = [new DictionaryEntry("一時に", "いちどきに", [])],
            ["今日"] = [new DictionaryEntry("今日", "きょう", [])],
            ["今日は"] = [new DictionaryEntry("今日は", "こんにちは", [])],
            ["額"] = [new DictionaryEntry("額", "がく", []), new DictionaryEntry("額", "ひたい", [])],
            ["開く"] = [new DictionaryEntry("開く", "ひらく", []), new DictionaryEntry("開く", "あく", [])],
            ["辛い"] = [new DictionaryEntry("辛い", "つらい", []), new DictionaryEntry("辛い", "からい", [])],
            ["明日"] = [new DictionaryEntry("明日", "あす", []), new DictionaryEntry("明日", "あした", [])],
            ["人気"] = [new DictionaryEntry("人気", "にんき", []), new DictionaryEntry("人気", "ひとけ", [])],
            ["生物"] = [new DictionaryEntry("生物", "せいぶつ", []), new DictionaryEntry("生物", "なまもの", [])],
            ["下手"] = [new DictionaryEntry("下手", "へた", []), new DictionaryEntry("下手", "したて", [])],
            ["角"] = [new DictionaryEntry("角", "かど", []), new DictionaryEntry("角", "つの", [])],
            ["大家"] = [new DictionaryEntry("大家", "おおや", []), new DictionaryEntry("大家", "たいか", [])],
            ["工夫"] = [new DictionaryEntry("工夫", "くふう", []), new DictionaryEntry("工夫", "こうふ", [])],
            ["心中"] = [new DictionaryEntry("心中", "しんじゅう", []), new DictionaryEntry("心中", "しんちゅう", [])],
            ["表"] = [new DictionaryEntry("表", "おもて", []), new DictionaryEntry("表", "ひょう", [])],
            ["避ける"] = [new DictionaryEntry("避ける", "さける", []), new DictionaryEntry("避ける", "よける", [])],
        };

        public IReadOnlyDictionary<string, IReadOnlyList<DictionaryEntry>> LookupForms(IReadOnlyCollection<string> forms)
            => forms.Where(Entries.ContainsKey)
                .Distinct(StringComparer.Ordinal)
                .ToDictionary(form => form, form => Entries[form], StringComparer.Ordinal);
    }

    private sealed class HomographPitchDictionary : IPitchAccentDictionary
    {
        private static readonly Dictionary<(string Surface, string Reading), IReadOnlyList<int>> Entries = new()
        {
            [("一時", "いちじ")] = [2],
            [("一時", "いっとき")] = [4, 0],
            [("一時", "ひととき")] = [2],
            [("額", "がく")] = [0, 2],
            [("額", "ひたい")] = [0],
            [("開く", "ひらく")] = [2],
            [("開く", "あく")] = [0],
            [("辛い", "つらい")] = [0, 2],
            [("辛い", "からい")] = [2],
            [("今日", "きょう")] = [1],
            [("今日", "こんにち")] = [1],
            [("明日", "あす")] = [2],
            [("明日", "あした")] = [3],
            [("人気", "にんき")] = [0],
            [("人気", "ひとけ")] = [0],
            [("生物", "せいぶつ")] = [1, 0],
            [("生物", "なまもの")] = [2],
            [("下手", "へた")] = [2],
            [("下手", "したて")] = [0],
            [("角", "かど")] = [1],
            [("角", "つの")] = [2],
            [("大家", "おおや")] = [1],
            [("大家", "たいか")] = [1],
            [("工夫", "くふう")] = [0],
            [("工夫", "こうふ")] = [1],
            [("心中", "しんじゅう")] = [0],
            [("心中", "しんちゅう")] = [1, 0],
            [("表", "おもて")] = [3],
            [("表", "ひょう")] = [0],
        };

        public IReadOnlyDictionary<(string Surface, string Reading), IReadOnlyList<int>> FindByKeys(
            IReadOnlyCollection<(string Surface, string Reading)> keys)
            => keys.Where(Entries.ContainsKey)
                .Distinct()
                .ToDictionary(key => key, key => Entries[key]);
    }

    private sealed class HomographTestTokenizer : ITokenizer
    {
        private static readonly (string Surface, string Reading, string Pos1, string Pos2, string AType)[] Vocabulary =
        [
            ("一時", "イチジ", "名詞", "普通名詞", "2"),
            ("額", "ガク", "名詞", "普通名詞", "0"),
            ("開く", "ヒラク", "動詞", "一般", "2"),
            ("辛い", "ツライ", "形容詞", "一般", "0"),
            ("今日", "キョウ", "名詞", "普通名詞", "1"),
            ("明日", "アス", "名詞", "普通名詞", "2"),
            ("人気", "ニンキ", "名詞", "普通名詞", "0"),
            ("生物", "セイブツ", "名詞", "普通名詞", "1"),
            ("下手", "ヘタ", "名詞", "普通名詞", "2"),
            ("角", "カド", "名詞", "普通名詞", "1"),
            ("大家", "オオヤ", "名詞", "普通名詞", "1"),
            ("工夫", "クフウ", "名詞", "普通名詞", "0"),
            ("心中", "シンジュウ", "名詞", "普通名詞", "0"),
            ("に", "ニ", "助詞", "格助詞", "名詞%F1,動詞%F1"),
            ("は", "ハ", "助詞", "係助詞", "名詞%F1,動詞%F1"),
            ("が", "ガ", "助詞", "格助詞", "名詞%F1,動詞%F1"),
            ("を", "ヲ", "助詞", "格助詞", "名詞%F1,動詞%F1"),
            ("の", "ノ", "助詞", "格助詞", "名詞%F1,動詞%F1"),
            ("。", "", "補助記号", "句点", "*"),
            ("、", "", "補助記号", "読点", "*"),
        ];

        public IReadOnlyList<Token> Tokenize(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return [];

            var tokens = new List<Token>();
            var index = 0;
            while (index < text.Length)
            {
                if (TryMatch(text, index, "表に出ろ。", "表", "ヒョウ", "名詞", "普通名詞", "0") is { } omoteToken)
                {
                    tokens.Add(omoteToken);
                    index += omoteToken.Surface.Length;
                    continue;
                }
                if (text[index] == '表')
                {
                    tokens.Add(MakeToken("表", "オモテ", "名詞", "普通名詞", "3", index));
                    index += 1;
                    continue;
                }

                if (text.AsSpan(index).StartsWith("避け", StringComparison.Ordinal))
                {
                    tokens.Add(new Token("避け", "避ける", "避ける", "サケ", "サケル", "サケ",
                        new PartsOfSpeech("動詞", "一般", "", ""), "下一段-カ行", "連用形-一般", "2", index, "C1", "M4@1"));
                    index += 2;
                    continue;
                }
                if (text.AsSpan(index).StartsWith("て", StringComparison.Ordinal))
                {
                    tokens.Add(new Token("て", "て", "て", "テ", "テ", "テ",
                        new PartsOfSpeech("助詞", "接続助詞", "", ""), "*", "*", "*", index, "動詞%F1,形容詞%F2@-1", "*"));
                    index += 1;
                    continue;
                }

                var matched = false;
                foreach (var entry in Vocabulary)
                {
                    if (!text.AsSpan(index).StartsWith(entry.Surface, StringComparison.Ordinal))
                        continue;
                    tokens.Add(entry.Pos1 == "助詞"
                        ? new Token(entry.Surface, entry.Surface, entry.Surface, entry.Reading, entry.Reading, entry.Reading,
                            new PartsOfSpeech(entry.Pos1, entry.Pos2, "", ""), "*", "*", "*", index, entry.AType, "*")
                        : MakeToken(entry.Surface, entry.Reading, entry.Pos1, entry.Pos2, entry.AType, index));
                    index += entry.Surface.Length;
                    matched = true;
                    break;
                }
                if (matched)
                    continue;

                var ch = text[index].ToString();
                tokens.Add(MakeToken(ch, ch, "名詞", "普通名詞", "*", index));
                index++;
            }
            return tokens;
        }

        private static Token? TryMatch(
            string text, int index, string prefix,
            string surface, string reading, string pos1, string pos2, string aType)
            => text.AsSpan(index).StartsWith(prefix, StringComparison.Ordinal)
                ? MakeToken(surface, reading, pos1, pos2, aType, index)
                : null;

        private static Token MakeToken(string surface, string reading, string pos1, string pos2, string aType, int start)
            => new(surface, surface, surface, reading, reading, reading,
                new PartsOfSpeech(pos1, pos2, "", ""), "", "", aType, start);
    }
}

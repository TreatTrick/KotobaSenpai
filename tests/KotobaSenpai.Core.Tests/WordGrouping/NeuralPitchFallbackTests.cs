using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;

namespace KotobaSenpai.Core.Tests.WordGrouping;

public sealed class NeuralPitchFallbackTests
{
    [Fact]
    public void Deterministic_layers_and_phrases_are_never_overridden_by_neural_predictions()
    {
        var manualWord = Word(
            [new Token("猫", "猫", "猫", "ネコ", "ネコ", "ネコ", new("名詞", "普通名詞", "", ""), "*", "*", "1", 0, "C3", "*")],
            0);
        var dictWord = Word(
            [new Token("花", "花", "花", "ハナ", "ハナ", "ハナ", new("名詞", "普通名詞", "", ""), "*", "*", "2", 1, "C3", "*")],
            1);
        var particle = Word(
            [new Token("が", "が", "が", "ガ", "ガ", "ガ", new("助詞", "格助詞", "", ""), "*", "*", "*", 2, "名詞%F1", "*")],
            2);

        var spanResolver = new SpanPitchResolver(
            new StubPitchDictionary(new() { [("花", "はな")] = [2] }),
            new Dictionary<(string Surface, string Reading), IReadOnlyList<int>> { [("猫", "ねこ")] = [1] });
        var predictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.90f,
            compoundThreshold: 0.80f,
            sentenceHandler: tokens => new NeuralSentencePrediction(
                Enumerable.Range(0, tokens.Count).SelectMany(i => Enumerable.Repeat(i, 1)).ToArray(),
                [new NeuralAccentPhrase(0, 1, 0, 1.0f)]),
            compoundHandler: _ => new NeuralCompoundPrediction(0, 1.0f));
        var resolver = new WordPitchResolver(spanResolver, new EmptyWordPitchLookup(), predictor);

        var resolved = resolver.Resolve([manualWord, dictWord, particle]);

        Assert.Equal(SpanPitchSource.ManualOverride, resolved[0].SpanPitch!.Source);
        Assert.Equal([1], resolved[0].SpanPitch!.Positions);
        Assert.Equal(SpanPitchSource.Dictionary, resolved[1].SpanPitch!.Source);
        Assert.Equal([2], resolved[1].SpanPitch!.Positions);
        Assert.Equal([false, true], resolved[1].PhrasePitch!.HighMorae);
        Assert.Equal([false], resolved[2].PhrasePitch!.HighMorae);
        // Zero-overhead fast path: every word is already covered by Layers 1-4.
        Assert.Equal(0, predictor.SentenceCallCount);
    }

    [Fact]
    public void Accepted_compound_fallback_sets_neural_source_and_feeds_particle_attachment()
    {
        var part1 = new Token("ビニール", "ビニール", "ビニール", "ビニール", "ビニール", "ビニール",
            new("名詞", "普通名詞", "", ""), "*", "*", "*", 0, "C1", "*");
        var part2 = new Token("テープ", "テープ", "テープ", "テープ", "テープ", "テープ",
            new("名詞", "普通名詞", "", ""), "*", "*", "1", 4, "C1", "*");
        var ni = new Token("に", "に", "に", "ニ", "ニ", "ニ",
            new("助詞", "格助詞", "", ""), "*", "*", "*", 7, "名詞%F1", "*");

        var compound = Word([part1, part2], 0);
        var particle = Word([ni], 1);
        var predictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.96f,
            compoundThreshold: 0.85f,
            compoundHandler: _ => new NeuralCompoundPrediction(5, 0.92f));
        var resolver = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), predictor);

        var resolved = resolver.Resolve([compound, particle]);

        Assert.Equal(1, predictor.CompoundCallCount);
        Assert.NotNull(resolved[0].SpanPitch);
        Assert.Equal(SpanPitchSource.NeuralFallback, resolved[0].SpanPitch!.Source);
        Assert.Equal("びにーるてーぷ", resolved[0].SpanPitch!.Reading);
        Assert.Equal([5], resolved[0].SpanPitch!.Positions);
        Assert.Equal([5], resolved[0].GetLexicalPitch().Entries[0].Positions);
        // Deterministic AccentualPhrasePitchResolver attaches に onto the Layer 5a compound host.
        Assert.NotNull(resolved[1].PhrasePitch);
        Assert.Equal(5, resolved[1].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal([false], resolved[1].PhrasePitch!.HighMorae);
        // Because particle is now resolved deterministically, sentence neural fallback is skipped.
        Assert.Equal(0, predictor.SentenceCallCount);
    }

    [Fact]
    public void Compound_fallback_rejects_low_confidence_excluded_collocations_overridden_and_out_of_range()
    {
        var adjNoun = Word(
        [
            new Token("いい", "いい", "いい", "イイ", "イイ", "イイ", new("形容詞", "非自立可能", "", ""), "*", "*", "1", 0),
            new Token("天気", "天気", "天気", "テンキ", "テンキ", "テンキ", new("名詞", "普通名詞", "", ""), "*", "*", "1", 2),
        ], 0);
        var boundOnly = Word(
        [
            new Token("て", "て", "て", "テ", "テ", "テ", new("助詞", "接続助詞", "", ""), "*", "*", "*", 0),
            new Token("は", "は", "は", "ハ", "ハ", "ワ", new("助詞", "係助詞", "", ""), "*", "*", "*", 1),
        ], 1);
        var lowConfCompound = Word(
        [
            new Token("テスト", "テスト", "テスト", "テスト", "テスト", "テスト", new("名詞", "普通名詞", "", ""), "*", "*", "1", 0),
            new Token("語", "語", "語", "ゴ", "ゴ", "ゴ", new("名詞", "普通名詞", "", ""), "*", "*", "*", 3),
        ], 2);
        var overriddenCompound = Word(
        [
            new Token("秘密", "秘密", "秘密", "ヒミツ", "ヒミツ", "ヒミツ", new("名詞", "普通名詞", "", ""), "*", "*", "0", 0),
            new Token("室", "室", "室", "シツ", "シツ", "シツ", new("名詞", "普通名詞", "", ""), "*", "*", "*", 2),
        ], 3).WithOverriddenReading("ひみつしつ");
        var outOfRangeCompound = Word(
        [
            new Token("短", "短", "短", "タン", "タン", "タン", new("名詞", "普通名詞", "", ""), "*", "*", "*", 0),
            new Token("語", "語", "語", "ゴ", "ゴ", "ゴ", new("名詞", "普通名詞", "", ""), "*", "*", "*", 1),
        ], 4);

        var predictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.96f,
            compoundThreshold: 0.85f,
            compoundHandler: tokens => tokens[0].Surface switch
            {
                "テスト" => new NeuralCompoundPrediction(2, 0.84f),
                "短" => new NeuralCompoundPrediction(99, 0.99f),
                _ => new NeuralCompoundPrediction(1, 0.99f),
            });
        var resolver = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), predictor);

        var resolved = resolver.Resolve([adjNoun, boundOnly, lowConfCompound, overriddenCompound, outOfRangeCompound]);

        Assert.All(resolved, w => Assert.Null(w.SpanPitch));
        // Only lowConfCompound and outOfRangeCompound should even have queried PredictCompound.
        Assert.Equal(2, predictor.CompoundCallCount);
    }

    [Fact]
    public void Sentence_fallback_resolves_unknown_kana_word_and_particle_without_polluting_lexical_pitch()
    {
        var unknownName = Word(
            [new Token("セツミ", "セツミ", "セツミ", "", "", "", new("名詞", "固有名詞", "", ""), "*", "*", "*", 0, isUnknown: true)],
            0);
        var particle = Word(
            [new Token("に", "に", "に", "ニ", "ニ", "ニ", new("助詞", "格助詞", "", ""), "*", "*", "*", 3, "", "")],
            1);

        var predictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.96f,
            compoundThreshold: 0.85f,
            sentenceHandler: _ => new NeuralSentencePrediction(
                [0, 0, 0, 1],
                [new NeuralAccentPhrase(0, 4, 1, 0.97f)]));
        var resolver = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), predictor);

        var resolved = resolver.Resolve([unknownName, particle]);

        Assert.Equal(1, predictor.SentenceCallCount);
        Assert.NotNull(resolved[0].PhrasePitch);
        Assert.Equal("せつみ", resolved[0].PhrasePitch!.Reading);
        Assert.Equal([true, false, false], resolved[0].PhrasePitch!.HighMorae);
        Assert.Equal([false], resolved[1].PhrasePitch!.HighMorae);
        // Sentence-level fallback must NOT populate lexical SpanPitch.
        Assert.Null(resolved[0].SpanPitch);
        Assert.True(resolved[0].GetLexicalPitch().IsEmpty);
    }

    [Fact]
    public void Sentence_fallback_rejects_host_contradicting_drop_and_below_threshold_phrases()
    {
        // Deterministic accented host (あめ[1] = H L) + unresolved particle lacking aConType.
        var host = Word(
            [new Token("雨", "雨", "雨", "アメ", "アメ", "アメ", new("名詞", "普通名詞", "", ""), "*", "*", "1", 0, "C3", "*")],
            0);
        var particle = Word(
            [new Token("の", "の", "の", "ノ", "ノ", "ノ", new("助詞", "格助詞", "", ""), "*", "*", "*", 1, "", "")],
            1);

        var contradictPredictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.96f,
            compoundThreshold: 0.85f,
            sentenceHandler: _ => new NeuralSentencePrediction(
                [0, 0, 1],
                [new NeuralAccentPhrase(0, 3, 2, 0.99f)])); // contradicts host accent [1]
        var resolver = new WordPitchResolver(
            new StubPitchDictionary(new() { [("雨", "あめ")] = [1] }),
            new EmptyWordPitchLookup(),
            contradictPredictor);
        var rejected = resolver.Resolve([host, particle]);
        Assert.Null(rejected[0].PhrasePitch);
        Assert.Null(rejected[1].PhrasePitch);

        // Deterministic heiban host (はな[0] = L H) rejects drop strictly inside host (pos 1 < hostMoraCount 2).
        var heibanHost = Word(
            [new Token("鼻", "鼻", "鼻", "ハナ", "ハナ", "ハナ", new("名詞", "普通名詞", "", ""), "*", "*", "0", 0, "C3", "*")],
            0);
        var heibanParticle = Word(
            [new Token("に", "に", "に", "ニ", "ニ", "ニ", new("助詞", "格助詞", "", ""), "*", "*", "*", 1, "", "")],
            1);
        var heibanContradict = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.96f,
            compoundThreshold: 0.85f,
            sentenceHandler: _ => new NeuralSentencePrediction(
                [0, 0, 1],
                [new NeuralAccentPhrase(0, 3, 1, 0.99f)]));
        var heibanResolver = new WordPitchResolver(
            new StubPitchDictionary(new() { [("鼻", "はな")] = [0] }),
            new EmptyWordPitchLookup(),
            heibanContradict);
        var heibanRejected = heibanResolver.Resolve([heibanHost, heibanParticle]);
        Assert.Null(heibanRejected[0].PhrasePitch);
        Assert.Null(heibanRejected[1].PhrasePitch);

        // Low-confidence phrase (< 0.96) is rejected even when consistent.
        var lowConfPredictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.96f,
            compoundThreshold: 0.85f,
            sentenceHandler: _ => new NeuralSentencePrediction(
                [0, 0, 1],
                [new NeuralAccentPhrase(0, 3, 1, 0.95f)]));
        var lowConfResolver = new WordPitchResolver(
            new StubPitchDictionary(new() { [("雨", "あめ")] = [1] }),
            new EmptyWordPitchLookup(),
            lowConfPredictor);
        var lowConfResult = lowConfResolver.Resolve([host, particle]);
        Assert.Null(lowConfResult[0].PhrasePitch);
        Assert.Null(lowConfResult[1].PhrasePitch);
    }

    [Fact]
    public void Disabled_predictor_and_reading_override_refresh_behave_cleanly()
    {
        var unknown = Word(
            [new Token("セツミ", "セツミ", "セツミ", "", "", "", new("名詞", "固有名詞", "", ""), "*", "*", "*", 0, isUnknown: true)],
            0);
        var disabled = new StubNeuralPredictor(isAvailable: false, 0.96f, 0.85f);
        var disabledResolver = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), disabled);
        Assert.Null(disabledResolver.Resolve([unknown])[0].PhrasePitch);

        var active = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.96f,
            compoundThreshold: 0.85f,
            sentenceHandler: _ => new NeuralSentencePrediction(
                [0, 0, 0],
                [new NeuralAccentPhrase(0, 3, 1, 0.98f)]));
        var activeResolver = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), active);
        var initial = activeResolver.Resolve([unknown]);
        Assert.NotNull(initial[0].PhrasePitch);

        // Overriding reading suppresses UniDic-based neural phrase fallback without mutating initial list.
        var overridden = activeResolver.ResolveWithReadingOverrides(
            initial,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>
            {
                [("s0-0", 0)] = ("セツミ", "せつみん"),
            });
        Assert.NotNull(initial[0].PhrasePitch);
        Assert.Null(overridden[0].PhrasePitch);
        Assert.Equal("せつみん", overridden[0].Reading);
    }

    [Fact]
    public void Sentence_fallback_never_merges_unresolved_word_into_following_deterministic_content_word()
    {
        var unknownName = Word(
            [new Token("セツミ", "セツミ", "セツミ", "", "", "", new("名詞", "固有名詞", "", ""), "*", "*", "*", 0, isUnknown: true)],
            0);
        var deterministicNoun = Word(
            [new Token("風邪", "風邪", "風邪", "カゼ", "カゼ", "カゼ", new("名詞", "普通名詞", "", ""), "*", "*", "0", 3, "C3", "*")],
            1);
        var predictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.96f,
            compoundThreshold: 0.85f,
            sentenceHandler: _ => new NeuralSentencePrediction(
                [0, 0, 0, 1, 1],
                [new NeuralAccentPhrase(0, 5, 2, 0.99f)]));
        var resolver = new WordPitchResolver(
            new StubPitchDictionary(new() { [("風邪", "かぜ")] = [0] }),
            new EmptyWordPitchLookup(),
            predictor);

        var resolved = resolver.Resolve([unknownName, deterministicNoun]);

        Assert.Equal(1, predictor.SentenceCallCount);
        Assert.Null(resolved[0].PhrasePitch);
        Assert.Null(resolved[1].PhrasePitch);
        Assert.NotNull(resolved[1].SpanPitch);
        Assert.Equal(SpanPitchSource.Dictionary, resolved[1].SpanPitch!.Source);
        Assert.Equal([0], resolved[1].SpanPitch!.Positions);
    }

    [Fact]
    public void Llm_phrase_group_resolver_uses_predictor_group_compound_confidence_threshold()
    {
        var part1 = new Token("テスト", "テスト", "テスト", "テスト", "テスト", "テスト",
            new("名詞", "固有名詞", "", ""), "*", "*", "*", 0, "C1", "*");
        var part2 = new Token("子", "子", "子", "コ", "コ", "コ",
            new("名詞", "固有名詞", "", ""), "*", "*", "*", 3, "C4", "*");
        var words = new[] { Word([part1], 0), Word([part2], 1) };
        var hint = new ProsodyPhraseGroupHint("s0-0", 0, 1);

        var belowThreshold = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.94f,
            compoundThreshold: 0.90f,
            groupCompoundThreshold: 0.70f,
            compoundHandler: _ => new NeuralCompoundPrediction(1, 0.50f));
        var rejectedResolver = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), belowThreshold);
        var rejected = rejectedResolver.ResolveWithReadingOverrides(
            words,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [hint]);
        Assert.Null(rejected[0].PhrasePitch);
        Assert.Null(rejected[1].PhrasePitch);

        var aboveThreshold = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.94f,
            compoundThreshold: 0.90f,
            groupCompoundThreshold: 0.70f,
            compoundHandler: _ => new NeuralCompoundPrediction(1, 0.72f));
        var acceptedResolver = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), aboveThreshold);
        var accepted = acceptedResolver.ResolveWithReadingOverrides(
            words,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [hint]);
        Assert.NotNull(accepted[0].PhrasePitch);
        Assert.Equal(1, accepted[0].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(1, accepted[1].PhrasePitch!.PhraseAccentPosition);
    }

    private static GroupedWord Word(IReadOnlyList<Token> tokens, int spanIndex, string segmentId = "s0-0")
        => new GroupedWord(
            new LookupSpan(tokens, string.Concat(tokens.Select(t => t.Surface)), []),
            new ScreenRect(spanIndex * 40, 0, 40, 20)).WithSegment(segmentId, spanIndex);

    private sealed class StubNeuralPredictor(
        bool isAvailable,
        float phraseThreshold,
        float compoundThreshold,
        Func<IReadOnlyList<Token>, NeuralSentencePrediction?>? sentenceHandler = null,
        Func<IReadOnlyList<Token>, NeuralCompoundPrediction?>? compoundHandler = null,
        float? groupCompoundThreshold = null) : INeuralPitchPredictor
    {
        public bool IsAvailable => isAvailable;
        public float PhraseConfidenceThreshold => phraseThreshold;
        public float CompoundConfidenceThreshold => compoundThreshold;
        public float GroupCompoundConfidenceThreshold => groupCompoundThreshold ?? compoundThreshold;
        public int SentenceCallCount { get; private set; }
        public int CompoundCallCount { get; private set; }

        public NeuralSentencePrediction? PredictSentence(IReadOnlyList<Token> tokens)
        {
            SentenceCallCount++;
            return sentenceHandler?.Invoke(tokens);
        }

        public NeuralCompoundPrediction? PredictCompound(IReadOnlyList<Token> tokens)
        {
            CompoundCallCount++;
            return compoundHandler?.Invoke(tokens);
        }
    }

    private sealed class StubPitchDictionary(Dictionary<(string Surface, string Reading), int[]> entries) : IPitchAccentDictionary
    {
        public IReadOnlyDictionary<(string Surface, string Reading), IReadOnlyList<int>> FindByKeys(
            IReadOnlyCollection<(string Surface, string Reading)> keys)
            => keys
                .Where(entries.ContainsKey)
                .ToDictionary(key => key, key => (IReadOnlyList<int>)entries[key]);
    }

    private sealed class EmptyWordPitchLookup : IWordPitchLookup
    {
        public IReadOnlyList<int> FindWordPitch(Token source, string reading) => [];
    }
}
